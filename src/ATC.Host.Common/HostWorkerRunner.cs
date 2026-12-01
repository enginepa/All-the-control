using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATC.Sdk.Adapters;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

namespace ATC.Host.Common;

[SupportedOSPlatform("windows")]
public sealed class HostWorkerRunner
{
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string newDirectory);

    private readonly Func<string, string, IDeviceAdapter> _adapterFactory;

    public HostWorkerRunner(Func<string, IDeviceAdapter> adapterFactory)
    {
        _adapterFactory = (pluginId, _) => adapterFactory(pluginId);
    }

    public HostWorkerRunner(Func<string, string, IDeviceAdapter> adapterFactory)
    {
        _adapterFactory = adapterFactory;
    }

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var opts = ParseArgs(args);
        if (!opts.TryGetValue("instance-id", out var instanceId) ||
            !opts.TryGetValue("plugin-id", out var pluginId) ||
            !opts.TryGetValue("plugin-dir", out var pluginDir) ||
            !opts.TryGetValue("logical-device-id", out var logicalDeviceId) ||
            !opts.TryGetValue("pipe-name", out var pipeName))
        {
            Console.Error.WriteLine("Missing required CLI arguments.");
            return 2;
        }

        ConfigureNativeDllDirectories(pluginDir);

        Mutex? lockMutex = null;
        if (opts.TryGetValue("lock-key", out var lockKey) && !string.IsNullOrWhiteSpace(lockKey))
        {
            lockMutex = AcquireLockMutex(lockKey);
            if (lockMutex is null)
            {
                Console.Error.WriteLine($"Failed to acquire Windows Mutex for lock-key '{lockKey}'.");
                return 3;
            }
        }

        var transport = TransportExtensions.ParseTransport(opts.GetValueOrDefault("transport"));
        var hwParams = DecodeB64Json(opts.GetValueOrDefault("hardware-params-b64"));
        var config = DecodeB64Json(opts.GetValueOrDefault("config-b64"));
        var shmName = opts.GetValueOrDefault("shm-name");
        var shmSize = int.TryParse(opts.GetValueOrDefault("shm-size"), out var ss) ? ss : 0;
        var fpsLimit = int.TryParse(opts.GetValueOrDefault("fps-limit"), out var fps) ? Math.Clamp(fps, 1, 240) : 60;
        var profileId = opts.GetValueOrDefault("profile-id");

        var profiles = ProfileResolver.LoadPluginDeviceProfiles(pluginDir);
        var activeProfile = ProfileResolver.ResolveDeviceProfile(profiles, profileId: profileId);

        await using var adapter = _adapterFactory(pluginId, pluginDir);
        var context = new AdapterContext
        {
            InstanceId = instanceId,
            LogicalDeviceId = logicalDeviceId,
            PluginId = pluginId,
            PluginDir = Path.GetFullPath(pluginDir),
            NativeDir = Directory.Exists(Path.Combine(pluginDir, "native")) ? Path.GetFullPath(Path.Combine(pluginDir, "native")) : null,
            DevicesDir = Directory.Exists(Path.Combine(pluginDir, "devices")) ? Path.GetFullPath(Path.Combine(pluginDir, "devices")) : null,
            LocalesDir = Directory.Exists(Path.Combine(pluginDir, "locales")) ? Path.GetFullPath(Path.Combine(pluginDir, "locales")) : null,
            DeviceProfileId = activeProfile?.Id ?? profileId,
            DeviceProfile = activeProfile,
            Transport = transport,
            HardwareParams = hwParams,
            ResourceLockKey = lockKey,
            Config = config,
            ShmName = shmName,
            ShmSize = shmSize,
        };

        using var pipeClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipeClient.ConnectAsync(10000, ct).ConfigureAwait(false);

        var shutdownTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shmNotify = new SemaphoreSlim(0, int.MaxValue);
        var currentStatus = DeviceStatus.Online;

        await using var rpc = new NamedPipeRpcChannel(pipeClient);
        rpc.Disconnected += _ => shutdownTcs.TrySetResult(true);
        rpc.OnNotificationAsync = req =>
        {
            if (req.Method == RpcMethods.DeviceRenderNotify)
            {
                if (shmNotify.CurrentCount == 0)
                {
                    shmNotify.Release();
                }
            }
            return Task.CompletedTask;
        };
        rpc.OnRequestAsync = async req =>
        {
            switch (req.Method)
            {
                case RpcMethods.DeviceRefresh:
                {
                    var snap = await adapter.RefreshAsync(ct).ConfigureAwait(false);
                    currentStatus = snap.Status;
                    return snap;
                }
                case RpcMethods.DeviceRequestTelemetry:
                {
                    List<string>? keys = null;
                    if (req.Params.TryGetProperty("metricKeys", out var mkEl) && mkEl.ValueKind == JsonValueKind.Array)
                    {
                        keys = mkEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToList();
                    }
                    return await adapter.RequestTelemetryAsync(keys, ct).ConfigureAwait(false);
                }
                case RpcMethods.DeviceSetControl:
                {
                    var cmd = JsonSerializer.Deserialize<ControlCommand>(req.Params.GetRawText(), JsonRpcCodec.Options)
                        ?? throw new AtcRpcException(AtcErrorCodes.InvalidParams, "Invalid ControlCommand payload.");
                    return await adapter.SetControlAsync(cmd, ct).ConfigureAwait(false);
                }
                case RpcMethods.DevicePollStatus:
                {
                    var rep = await adapter.PollStatusAsync(ct).ConfigureAwait(false);
                    currentStatus = rep.Status;
                    return rep;
                }
                case RpcMethods.DeviceAttach:
                {
                    var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? logicalDeviceId;
                    var tr = TransportExtensions.ParseTransport(req.Params.TryGetProperty("transport", out var trEl) ? trEl.GetString() : null);
                    var hp = req.Params.TryGetProperty("hardwareParams", out var hpEl)
                        ? JsonSerializer.Deserialize<Dictionary<string, object?>>(hpEl.GetRawText(), JsonRpcCodec.Options) ?? new()
                        : new();
                    var cfg = req.Params.TryGetProperty("config", out var cfgEl)
                        ? JsonSerializer.Deserialize<Dictionary<string, object?>>(cfgEl.GetRawText(), JsonRpcCodec.Options)
                        : null;
                    return await adapter.AttachEndpointAsync(lid, tr, hp, cfg, ct).ConfigureAwait(false);
                }
                case RpcMethods.DeviceDetach:
                {
                    var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? logicalDeviceId;
                    return await adapter.DetachEndpointAsync(lid, ct).ConfigureAwait(false);
                }
                case RpcMethods.DeviceRenderNotify:
                {
                    if (shmNotify.CurrentCount == 0) shmNotify.Release();
                    return new { notified = true };
                }
                case RpcMethods.InstancePing:
                    return new
                    {
                        pong = true,
                        instanceId,
                        pid = Environment.ProcessId,
                        arch = Environment.Is64BitProcess ? "x64" : "x86",
                        status = currentStatus.ToString(),
                    };
                case RpcMethods.InstanceShutdown:
                    shutdownTcs.TrySetResult(true);
                    return new { ack = true };
                default:
                    throw new AtcRpcException(AtcErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'.");
            }
        };

        rpc.Start();
        var initResult = await adapter.InitAsync(context, ct).ConfigureAwait(false);
        var initReport = await adapter.PollStatusAsync(ct).ConfigureAwait(false);
        currentStatus = initReport.Status;

        await rpc.SendRequestAsync(RpcMethods.InstanceRegister, new
        {
            instanceId,
            pluginId,
            logicalDeviceId,
            pid = Environment.ProcessId,
            arch = Environment.Is64BitProcess ? "x64" : "x86",
            status = currentStatus.ToString(),
            activeDeviceProfileId = initResult.ActiveDeviceProfileId ?? initReport.ActiveDeviceProfileId ?? context.DeviceProfileId,
            canonicalHardwareUid = initResult.CanonicalHardwareUid ?? initReport.CanonicalHardwareUid,
            initialTelemetry = initResult.InitialTelemetry ?? initReport.Telemetry,
        }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);

        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var hbTask = Task.Run(async () =>
        {
            while (!loopCts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2500, loopCts.Token).ConfigureAwait(false);
                    var report = await adapter.PollStatusAsync(loopCts.Token).ConfigureAwait(false);
                    if (report.Status != currentStatus)
                    {
                        var old = currentStatus;
                        currentStatus = report.Status;
                        await rpc.SendNotificationAsync(RpcMethods.InstanceStatusChanged, new
                        {
                            instanceId,
                            oldStatus = old.ToString(),
                            newStatus = currentStatus.ToString(),
                        }, loopCts.Token).ConfigureAwait(false);
                    }
                    await rpc.SendNotificationAsync(RpcMethods.InstanceHeartbeat, new
                    {
                        instanceId,
                        pid = Environment.ProcessId,
                        status = currentStatus.ToString(),
                        telemetry = report.Telemetry,
                    }, loopCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    try
                    {
                        await rpc.SendNotificationAsync(RpcMethods.InstanceError, new
                        {
                            instanceId,
                            error = ex.Message,
                        }, loopCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore pipe errors during shutdown.
                    }
                }
            }
        });

        Task? shmTask = null;
        if (!string.IsNullOrWhiteSpace(shmName) && shmSize > 0)
        {
            shmTask = Task.Run(async () =>
            {
                using var shm = SeqlockFrameBuffer.Attach(shmName, shmSize);
                var frameIntervalMs = Math.Max(4, 1000 / fpsLimit);
                long lastSeq = 0;
                var scratch = new byte[Math.Min(shmSize, 65536)];

                while (!loopCts.IsCancellationRequested)
                {
                    try
                    {
                        if (currentStatus != DeviceStatus.Online)
                        {
                            await Task.Delay(100, loopCts.Token).ConfigureAwait(false);
                            continue;
                        }

                        await shmNotify.WaitAsync(frameIntervalMs, loopCts.Token).ConfigureAwait(false);
                        if (currentStatus != DeviceStatus.Online)
                        {
                            continue;
                        }

                        if (shm.TryReadUpdatedFrame(lastSeq, ref scratch, out var hdr, out var len) && hdr is not null)
                        {
                            lastSeq = hdr.Sequence;
                            await adapter.RenderFrameAsync(scratch.AsMemory(0, len), hdr, loopCts.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            await rpc.SendNotificationAsync(RpcMethods.InstanceError, new
                            {
                                instanceId,
                                error = $"render_frame: {ex.Message}",
                            }, loopCts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore errors during disconnect.
                        }
                    }
                }
            });
        }

        try
        {
            using var reg = ct.Register(() => shutdownTcs.TrySetResult(true));
            await shutdownTcs.Task.ConfigureAwait(false);
        }
        finally
        {
            loopCts.Cancel();
            try { await hbTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            if (shmTask is not null)
            {
                try { await shmTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            }
            if (lockMutex is not null)
            {
                try { lockMutex.ReleaseMutex(); } catch { }
                lockMutex.Dispose();
            }
        }
        return 0;
    }

    private static void ConfigureNativeDllDirectories(string pluginDir)
    {
        try
        {
            SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs);
            var archSub = Environment.Is64BitProcess ? "x64" : "x86";
            var archDir = Path.GetFullPath(Path.Combine(pluginDir, "native", archSub));
            var rootNative = Path.GetFullPath(Path.Combine(pluginDir, "native"));
            if (Directory.Exists(archDir)) AddDllDirectory(archDir);
            if (Directory.Exists(rootNative)) AddDllDirectory(rootNative);
        }
        catch
        {
            // Ignore on platforms where AddDllDirectory is restricted.
        }
    }

    private static Mutex? AcquireLockMutex(string lockKey)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockKey)))[..24];
        var globalName = $"Global\\HwControlBase_{hash}";
        var localName = $"Local\\HwControlBase_{hash}";

        Mutex m;
        try
        {
            m = new Mutex(false, globalName);
        }
        catch (UnauthorizedAccessException)
        {
            m = new Mutex(false, localName);
        }

        try
        {
            if (m.WaitOne(TimeSpan.FromSeconds(10), false))
            {
                return m;
            }
        }
        catch (AbandonedMutexException)
        {
            return m;
        }

        m.Dispose();
        return null;
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                dict[args[i][2..]] = args[i + 1];
                i++;
            }
        }
        return dict;
    }

    private static Dictionary<string, object?> DecodeB64Json(string? b64)
    {
        if (string.IsNullOrWhiteSpace(b64))
        {
            return new();
        }
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(json) ?? new();
        }
        catch
        {
            return new();
        }
    }
}
