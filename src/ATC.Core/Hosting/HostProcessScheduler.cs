using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ATC.Core.Discovery;
using ATC.Core.Paths;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

namespace ATC.Core.Hosting;

public sealed class HostInstanceSummary
{
    public string InstanceId { get; init; } = string.Empty;
    public string PluginId { get; init; } = string.Empty;
    public ArchKind Arch { get; init; }
    public RunMode RunMode { get; init; }
    public string State { get; init; } = "stopped";
    public DeviceStatus DeviceStatus { get; init; } = DeviceStatus.Offline;
    public int? Pid { get; init; }
    public string PipeName { get; set; } = string.Empty;
    public string? ShmName { get; init; }
    public string? ResourceLockKey { get; init; }
    public int RestartCount { get; init; }
    public double UptimeSec { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset? LastHeartbeatUtc { get; init; }
    public List<string> Devices { get; init; } = [];
}

public sealed class ManagedHostInstance
{
    public string InstanceId { get; init; } = string.Empty;
    public PluginManifest Plugin { get; init; } = null!;
    public ArchKind Arch { get; init; }
    public RunMode RunMode { get; init; }
    public string? ResourceLockKey { get; init; }
    public string PipeName { get; set; } = string.Empty;

    public ConcurrentDictionary<string, LogicalDevice> Devices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public SemaphoreSlim LifecycleLock { get; } = new(1, 1);

    public string State { get; set; } = "stopped"; // stopped | starting | running | stopping | backoff | failed
    public DeviceStatus DeviceStatus { get; set; } = DeviceStatus.Online;
    public Process? Process { get; set; }
    public int? Pid { get; set; }
    public NamedPipeServerStream? PipeStream { get; set; }
    public NamedPipeRpcChannel? RpcChannel { get; set; }
    public SeqlockFrameBuffer? ShmBuffer { get; set; }
    public string? ShmName { get; set; }
    public TaskCompletionSource<bool> ReadyTcs { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int RestartCount { get; set; }
    public DateTimeOffset? NextRestartAtUtc { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset LastActivityUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastHeartbeatUtc { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Manages out-of-process 64-bit / 32-bit plugin host processes via Named Pipes &amp; Seqlock SHM,
/// including active per-device / global telemetry refresh deduplication.
/// </summary>
public sealed class HostProcessScheduler : IAsyncDisposable
{
    private readonly PortablePaths _paths;
    private readonly DeviceBroker _broker;
    private readonly ConcurrentDictionary<string, ManagedHostInstance> _instances = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _deviceToInstance = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<RefreshResult>> _inflightRefreshes = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _watchdogCts;
    private Task? _watchdogTask;

    public event Action<HostInstanceSummary>? InstanceChanged;
    public event Action<string, TelemetrySnapshot>? TelemetryReceived;
    public event Action<string, DeviceStatus, DeviceStatus>? DeviceStatusChanged;

    public HostProcessScheduler(PortablePaths paths, DeviceBroker broker)
    {
        _paths = paths;
        _broker = broker;
        _broker.IsHostActiveChecker = IsDeviceActive;
    }

    public bool IsDeviceActive(string logicalDeviceId)
    {
        if (string.IsNullOrWhiteSpace(logicalDeviceId) ||
            !_deviceToInstance.TryGetValue(logicalDeviceId, out var iid) ||
            !_instances.TryGetValue(iid, out var inst) ||
            !inst.Devices.ContainsKey(logicalDeviceId))
        {
            return false;
        }

        if (inst.State == "starting")
        {
            return inst.Process is null || !inst.Process.HasExited;
        }

        return inst.State == "running" &&
               inst.Process is { HasExited: false } &&
               inst.DeviceStatus is DeviceStatus.Online or DeviceStatus.Standby;
    }

    public void Start()
    {
        if (_watchdogTask is not null)
        {
            return;
        }
        _watchdogCts = new CancellationTokenSource();
        _watchdogTask = Task.Run(() => WatchdogLoopAsync(_watchdogCts.Token));
    }

    public List<HostInstanceSummary> ListInstances() =>
        _instances.Values.Select(BuildSummary).OrderBy(s => s.InstanceId, StringComparer.OrdinalIgnoreCase).ToList();

    public static string ComputeInstanceId(string pluginId, string logicalDeviceId, string? resourceLockKey)
    {
        var safePlugin = Regex.Replace(pluginId, @"[^a-zA-Z0-9_-]", "_");
        if (safePlugin.Length > 24) safePlugin = safePlugin[..24];
        var seed = string.IsNullOrWhiteSpace(resourceLockKey)
            ? $"{pluginId}::dev::{logicalDeviceId}"
            : $"{pluginId}::lock::{resourceLockKey}";
        var digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(seed)))[..12].ToLowerInvariant();
        return $"{safePlugin}-{digest}";
    }

    public async Task HandleDeviceActiveAsync(LogicalDevice device, PluginManifest plugin, CancellationToken ct = default)
    {
        var instId = ComputeInstanceId(plugin.Id, device.LogicalDeviceId, device.ResourceLockKey);
        var isNew = false;
        var inst = _instances.GetOrAdd(instId, _ =>
        {
            isNew = true;
            return new ManagedHostInstance
            {
                InstanceId = instId,
                Plugin = plugin,
                Arch = plugin.GetArchKind(),
                RunMode = plugin.GetRunMode(),
                ResourceLockKey = device.ResourceLockKey,
                PipeName = $"ATC_IPC_{Environment.ProcessId}_{instId}",
            };
        });

        inst.Devices[device.LogicalDeviceId] = device;
        _deviceToInstance[device.LogicalDeviceId] = instId;

        if (!isNew && inst.State == "running" && inst.RpcChannel is not null)
        {
            var ep = device.Endpoints.FirstOrDefault(e => e.EndpointKey == device.ActiveEndpointKey);
            try
            {
                await inst.RpcChannel.SendRequestAsync(RpcMethods.DeviceAttach, new
                {
                    logicalDeviceId = device.LogicalDeviceId,
                    transport = device.ActiveTransport.ToProtocolString(),
                    hardwareParams = ep?.RawInfo ?? new(),
                    config = device.Config,
                }, ct: ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                inst.LastError = $"Attach failed: {ex.Message}";
            }
            InstanceChanged?.Invoke(BuildSummary(inst));
            return;
        }

        if (inst.RunMode == RunMode.Persistent)
        {
            try
            {
                await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                inst.LastError = ex.Message;
                InstanceChanged?.Invoke(BuildSummary(inst));
            }
        }
        else
        {
            InstanceChanged?.Invoke(BuildSummary(inst));
        }
    }

    public async Task HandleTransportSwitchedAsync(LogicalDevice device, string? oldEndpointKey, string? newEndpointKey, CancellationToken ct = default)
    {
        if (!_deviceToInstance.TryGetValue(device.LogicalDeviceId, out var instId) ||
            !_instances.TryGetValue(instId, out var inst) ||
            inst.State != "running" ||
            inst.RpcChannel is null)
        {
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(oldEndpointKey))
            {
                await inst.RpcChannel.SendRequestAsync(RpcMethods.DeviceDetach, new
                {
                    logicalDeviceId = device.LogicalDeviceId,
                }, ct: ct).ConfigureAwait(false);
            }

            var newEp = device.Endpoints.FirstOrDefault(e => e.EndpointKey == newEndpointKey);
            await inst.RpcChannel.SendRequestAsync(RpcMethods.DeviceAttach, new
            {
                logicalDeviceId = device.LogicalDeviceId,
                transport = device.ActiveTransport.ToProtocolString(),
                hardwareParams = newEp?.RawInfo ?? new(),
                config = device.Config,
            }, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            inst.LastError = $"Transport switch failed: {ex.Message}";
            InstanceChanged?.Invoke(BuildSummary(inst));
        }
    }

    public async Task HandleDeviceStopAsync(string logicalDeviceId, CancellationToken ct = default)
    {
        if (!_deviceToInstance.TryRemove(logicalDeviceId, out var instId) ||
            !_instances.TryGetValue(instId, out var inst))
        {
            return;
        }

        inst.Devices.TryRemove(logicalDeviceId, out _);
        if (!inst.Devices.IsEmpty)
        {
            if (inst.State == "running" && inst.RpcChannel is not null)
            {
                try
                {
                    await inst.RpcChannel.SendRequestAsync(RpcMethods.DeviceDetach, new
                    {
                        logicalDeviceId,
                    }, ct: ct).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore detach errors when device already unplugged.
                }
            }
            InstanceChanged?.Invoke(BuildSummary(inst));
            return;
        }

        await StopInstanceAsync(instId, "device_stopped", ct).ConfigureAwait(false);
        _instances.TryRemove(instId, out _);
    }

    public Task<RefreshResult> RefreshDeviceAsync(string logicalDeviceId, CancellationToken ct = default)
    {
        return _inflightRefreshes.GetOrAdd(logicalDeviceId, id => ExecuteRefreshCoreAsync(id, ct));
    }

    private async Task<RefreshResult> ExecuteRefreshCoreAsync(string logicalDeviceId, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var dev = _broker.GetDevice(logicalDeviceId);
            if (dev is null)
            {
                return new RefreshResult
                {
                    LogicalDeviceId = logicalDeviceId,
                    Success = false,
                    Status = DeviceStatus.Offline,
                    Error = "Device not found.",
                };
            }
            if (dev.IsManuallyDisconnected)
            {
                return new RefreshResult
                {
                    LogicalDeviceId = logicalDeviceId,
                    Success = false,
                    Status = DeviceStatus.Disconnected,
                    Error = "Device is manually disconnected.",
                };
            }

            if (!_deviceToInstance.TryGetValue(logicalDeviceId, out var instId) ||
                !_instances.TryGetValue(instId, out var inst))
            {
                return new RefreshResult
                {
                    LogicalDeviceId = logicalDeviceId,
                    Success = false,
                    Status = dev.Status,
                    Error = "Device has no active host instance.",
                };
            }

            dev.IsRefreshing = true;
            await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
            if (inst.RpcChannel is null)
            {
                throw new InvalidOperationException("Instance RPC channel is unavailable.");
            }

            inst.LastActivityUtc = DateTimeOffset.UtcNow;
            var resp = await inst.RpcChannel.SendRequestAsync(
                RpcMethods.DeviceRefresh,
                new { logicalDeviceId },
                TimeSpan.FromSeconds(10),
                ct).ConfigureAwait(false);

            TelemetrySnapshot? snap = null;
            if (resp.Result.HasValue)
            {
                snap = JsonSerializer.Deserialize<TelemetrySnapshot>(resp.Result.Value.GetRawText(), JsonRpcCodec.Options);
            }
            snap ??= new TelemetrySnapshot { LogicalDeviceId = logicalDeviceId, Status = inst.DeviceStatus };
            snap.LogicalDeviceId = logicalDeviceId;

            _broker.UpdateDeviceProfileAndStatus(logicalDeviceId, snap.Status, telemetry: snap, markRefreshed: true);
            TelemetryReceived?.Invoke(logicalDeviceId, snap);

            return new RefreshResult
            {
                LogicalDeviceId = logicalDeviceId,
                Success = true,
                Telemetry = snap,
                Status = snap.Status,
                RefreshedAtUtc = DateTimeOffset.UtcNow,
                DurationMs = sw.ElapsedMilliseconds,
            };
        }
        catch (Exception ex)
        {
            return new RefreshResult
            {
                LogicalDeviceId = logicalDeviceId,
                Success = false,
                Status = _broker.GetDevice(logicalDeviceId)?.Status ?? DeviceStatus.Offline,
                RefreshedAtUtc = DateTimeOffset.UtcNow,
                DurationMs = sw.ElapsedMilliseconds,
                Error = ex.Message,
            };
        }
        finally
        {
            if (_broker.GetDevice(logicalDeviceId) is { } d)
            {
                d.IsRefreshing = false;
            }
            _inflightRefreshes.TryRemove(logicalDeviceId, out _);
        }
    }

    public async Task<List<RefreshResult>> RefreshAllDevicesAsync(CancellationToken ct = default)
    {
        var targets = _broker.GetAllDevices()
            .Where(d => d.IsOnline && !d.IsManuallyDisconnected)
            .Select(d => RefreshDeviceAsync(d.LogicalDeviceId, ct))
            .ToList();

        var results = await Task.WhenAll(targets).ConfigureAwait(false);
        return [.. results];
    }

    public async Task<Dictionary<string, object?>> SendControlAsync(
        string logicalDeviceId,
        ControlCommand command,
        CancellationToken ct = default)
    {
        var dev = _broker.GetDevice(logicalDeviceId)
            ?? throw new KeyNotFoundException($"Device '{logicalDeviceId}' not found.");
        if (dev.IsManuallyDisconnected)
        {
            throw new AtcRpcException(AtcErrorCodes.DeviceDisconnected, "Device is manually disconnected.");
        }
        if (!_deviceToInstance.TryGetValue(logicalDeviceId, out var instId) ||
            !_instances.TryGetValue(instId, out var inst))
        {
            throw new AtcRpcException(AtcErrorCodes.DeviceOffline, "Device has no active host instance.");
        }

        await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
        inst.LastActivityUtc = DateTimeOffset.UtcNow;

        command.TargetDeviceId ??= logicalDeviceId;
        var resp = await inst.RpcChannel!.SendRequestAsync(
            RpcMethods.DeviceSetControl,
            command,
            TimeSpan.FromSeconds(10),
            ct).ConfigureAwait(false);

        inst.LastActivityUtc = DateTimeOffset.UtcNow;
        if (resp.Result.HasValue)
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(resp.Result.Value.GetRawText(), JsonRpcCodec.Options)
                   ?? new() { ["ok"] = true };
        }
        return new() { ["ok"] = true };
    }

    public async Task<long> PushFrameAsync(
        string logicalDeviceId,
        ReadOnlyMemory<byte> frameBytes,
        int width,
        int height,
        ColorFormat colorFormat,
        CancellationToken ct = default)
    {
        var dev = _broker.GetDevice(logicalDeviceId)
            ?? throw new KeyNotFoundException($"Device '{logicalDeviceId}' not found.");
        if (dev.Status != DeviceStatus.Online)
        {
            throw new AtcRpcException(
                dev.Status == DeviceStatus.Standby ? AtcErrorCodes.DeviceStandby : AtcErrorCodes.DeviceOffline,
                $"Device '{logicalDeviceId}' is {dev.Status}; high-frequency frame push rejected.");
        }

        if (!_deviceToInstance.TryGetValue(logicalDeviceId, out var instId) ||
            !_instances.TryGetValue(instId, out var inst))
        {
            throw new AtcRpcException(AtcErrorCodes.DeviceOffline, "Device has no host instance.");
        }

        await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
        if (inst.ShmBuffer is null)
        {
            throw new AtcRpcException(AtcErrorCodes.InvalidParams, "Plugin SHM is disabled.");
        }

        var seq = inst.ShmBuffer.WriteFrame(frameBytes.Span, width, height, colorFormat);
        inst.LastActivityUtc = DateTimeOffset.UtcNow;
        if (inst.RpcChannel is not null)
        {
            await inst.RpcChannel.SendNotificationAsync(RpcMethods.DeviceRenderNotify, new { seq }, ct).ConfigureAwait(false);
        }
        return seq;
    }

    public async Task EnsureInstanceRunningAsync(ManagedHostInstance inst, CancellationToken ct = default)
    {
        await inst.LifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (inst.State == "running" && inst.Process is { HasExited: false } && inst.RpcChannel is not null)
            {
                return;
            }
            await SpawnInstanceLockedAsync(inst, ct).ConfigureAwait(false);
        }
        finally
        {
            inst.LifecycleLock.Release();
        }
    }

    public async Task<HostInstanceSummary> StartInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        if (!_instances.TryGetValue(instanceId, out var inst))
        {
            throw new KeyNotFoundException($"Instance '{instanceId}' not found.");
        }
        inst.RestartCount = 0;
        inst.NextRestartAtUtc = null;
        await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
        return BuildSummary(inst);
    }

    public async Task<HostInstanceSummary?> StopInstanceAsync(string instanceId, string reason = "manual", CancellationToken ct = default)
    {
        if (!_instances.TryGetValue(instanceId, out var inst))
        {
            return null;
        }
        await inst.LifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            inst.State = "stopping";
            inst.NextRestartAtUtc = null;
            await TerminateProcessLockedAsync(inst).ConfigureAwait(false);
            inst.State = "stopped";
            inst.StartedAtUtc = null;
        }
        finally
        {
            inst.LifecycleLock.Release();
        }
        InstanceChanged?.Invoke(BuildSummary(inst));
        return BuildSummary(inst);
    }

    public async Task<HostInstanceSummary> RestartInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        await StopInstanceAsync(instanceId, "restart", ct).ConfigureAwait(false);
        return await StartInstanceAsync(instanceId, ct).ConfigureAwait(false);
    }

    private async Task SpawnInstanceLockedAsync(ManagedHostInstance inst, CancellationToken ct)
    {
        var primaryDev = inst.Devices.Values.FirstOrDefault()
            ?? throw new InvalidOperationException($"Instance '{inst.InstanceId}' has no bound devices.");
        var primaryEp = primaryDev.Endpoints.FirstOrDefault(e => e.EndpointKey == primaryDev.ActiveEndpointKey)
                        ?? primaryDev.Endpoints.FirstOrDefault();

        var hostExe = _paths.ResolveHostExecutable(inst.Arch == ArchKind.X86);
        if (!File.Exists(hostExe))
        {
            throw new FileNotFoundException($"Host executable not found for {inst.Arch}: {hostExe}");
        }

        inst.ReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        inst.State = "starting";
        inst.LastError = null;
        inst.PipeName = $"ATC_IPC_{Environment.ProcessId}_{inst.InstanceId}_{Guid.NewGuid():N}"[..Math.Min(80, $"ATC_IPC_{Environment.ProcessId}_{inst.InstanceId}_".Length + 6)];

        var effShm = inst.Plugin.GetEffectiveShm(primaryDev.DeviceProfileId);
        try
        {
            if (effShm.Enabled)
            {
                inst.ShmBuffer?.Dispose();
                var safeShm = Regex.Replace(inst.InstanceId, @"[^a-zA-Z0-9_]", "_");
                inst.ShmName = $"ATC_SHM_{Environment.ProcessId}_{safeShm}";
                inst.ShmBuffer = SeqlockFrameBuffer.Create(inst.ShmName, effShm.BufferBytes);
            }

            var pipeServer = new NamedPipeServerStream(
                inst.PipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            var rpcChannel = new NamedPipeRpcChannel(pipeServer);
            rpcChannel.OnRequestAsync = req => HandleWorkerRequestAsync(inst, req);
            rpcChannel.OnNotificationAsync = req => HandleWorkerNotificationAsync(inst, req);

            inst.PipeStream = pipeServer;
            inst.RpcChannel = rpcChannel;

            var hwB64 = EncodeB64Json(primaryEp?.RawInfo ?? new());
            var cfgB64 = EncodeB64Json(primaryDev.Config);

            var psi = BuildHostProcessStartInfo(hostExe, inst.Arch == ArchKind.X86);
            psi.ArgumentList.Add("--instance-id"); psi.ArgumentList.Add(inst.InstanceId);
            psi.ArgumentList.Add("--plugin-id"); psi.ArgumentList.Add(inst.Plugin.Id);
            psi.ArgumentList.Add("--plugin-dir"); psi.ArgumentList.Add(inst.Plugin.PluginDir);
            psi.ArgumentList.Add("--logical-device-id"); psi.ArgumentList.Add(primaryDev.LogicalDeviceId);
            psi.ArgumentList.Add("--pipe-name"); psi.ArgumentList.Add(inst.PipeName);
            psi.ArgumentList.Add("--transport"); psi.ArgumentList.Add(primaryDev.ActiveTransport.ToProtocolString());
            psi.ArgumentList.Add("--hardware-params-b64"); psi.ArgumentList.Add(hwB64);
            psi.ArgumentList.Add("--config-b64"); psi.ArgumentList.Add(cfgB64);
            psi.ArgumentList.Add("--fps-limit"); psi.ArgumentList.Add(effShm.FpsLimit.ToString());
            if (!string.IsNullOrWhiteSpace(inst.ResourceLockKey))
            {
                psi.ArgumentList.Add("--lock-key"); psi.ArgumentList.Add(inst.ResourceLockKey);
            }
            if (!string.IsNullOrWhiteSpace(inst.ShmName))
            {
                psi.ArgumentList.Add("--shm-name"); psi.ArgumentList.Add(inst.ShmName);
                psi.ArgumentList.Add("--shm-size"); psi.ArgumentList.Add(effShm.BufferBytes.ToString());
            }
            if (!string.IsNullOrWhiteSpace(primaryDev.DeviceProfileId))
            {
                psi.ArgumentList.Add("--profile-id"); psi.ArgumentList.Add(primaryDev.DeviceProfileId);
            }

            var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to launch {hostExe}");
            inst.Process = proc;
            inst.Pid = proc.Id;

            var outputTail = new ConcurrentQueue<string>();
            _ = DrainReaderAsync(proc.StandardOutput, outputTail, "out");
            _ = DrainReaderAsync(proc.StandardError, outputTail, "err");

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(15));

            var exitTask = proc.WaitForExitAsync(connectCts.Token);
            var connectTask = pipeServer.WaitForConnectionAsync(connectCts.Token);
            var first = await Task.WhenAny(connectTask, exitTask).ConfigureAwait(false);
            if (first == exitTask || proc.HasExited)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                var tail = string.Join(" | ", outputTail);
                throw new InvalidOperationException(
                    $"Host exited before pipe connect ({psi.FileName}, code={proc.ExitCode}): {tail}");
            }
            await connectTask.ConfigureAwait(false);
            rpcChannel.Start();

            var regOrExit = await Task.WhenAny(inst.ReadyTcs.Task, exitTask).ConfigureAwait(false);
            if (regOrExit == exitTask && !inst.ReadyTcs.Task.IsCompleted)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                var tail = string.Join(" | ", outputTail);
                throw new InvalidOperationException(
                    $"Host exited before instance.register ({psi.FileName}, code={proc.ExitCode}): {tail}");
            }
            await inst.ReadyTcs.Task.WaitAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            inst.LastError = ex.Message;
            await TerminateProcessLockedAsync(inst).ConfigureAwait(false);
            inst.State = "stopped";
            throw;
        }

        // Attach any secondary logical devices sharing the same resource_lock_key
        var attachedChannel = inst.RpcChannel;
        foreach (var extra in inst.Devices.Values.Skip(1))
        {
            if (attachedChannel is null) break;
            var ep = extra.Endpoints.FirstOrDefault(e => e.EndpointKey == extra.ActiveEndpointKey);
            try
            {
                await attachedChannel.SendRequestAsync(RpcMethods.DeviceAttach, new
                {
                    logicalDeviceId = extra.LogicalDeviceId,
                    transport = extra.ActiveTransport.ToProtocolString(),
                    hardwareParams = ep?.RawInfo ?? new(),
                    config = extra.Config,
                }, ct: ct).ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal; recorded on next heartbeat.
            }
        }
    }

    private async Task<object?> HandleWorkerRequestAsync(ManagedHostInstance inst, JsonRpcRequest req)
    {
        if (req.Method == RpcMethods.InstanceRegister)
        {
            if (req.Params.TryGetProperty("pid", out var pidEl) && pidEl.TryGetInt32(out var pid))
            {
                inst.Pid = pid;
            }
            if (req.Params.TryGetProperty("status", out var stEl) &&
                Enum.TryParse<DeviceStatus>(stEl.GetString(), true, out var parsedSt))
            {
                inst.DeviceStatus = parsedSt;
            }

            string? activeProfileId = req.Params.TryGetProperty("activeDeviceProfileId", out var profEl)
                ? profEl.GetString()
                : null;
            string? canonicalUid = req.Params.TryGetProperty("canonicalHardwareUid", out var uidEl)
                ? uidEl.GetString()
                : null;
            string? logicalDevId = req.Params.TryGetProperty("logicalDeviceId", out var lidEl)
                ? lidEl.GetString()
                : null;

            TelemetrySnapshot? initTel = null;
            if (req.Params.TryGetProperty("initialTelemetry", out var telEl) &&
                telEl.ValueKind == JsonValueKind.Object)
            {
                initTel = JsonSerializer.Deserialize<TelemetrySnapshot>(telEl.GetRawText(), JsonRpcCodec.Options);
            }

            var now = DateTimeOffset.UtcNow;
            inst.State = "running";
            inst.StartedAtUtc = now;
            inst.LastHeartbeatUtc = now;
            inst.LastActivityUtc = now;
            inst.LastError = null;
            inst.ReadyTcs.TrySetResult(true);

            if (!string.IsNullOrWhiteSpace(logicalDevId))
            {
                if (!string.IsNullOrWhiteSpace(canonicalUid))
                {
                    var merged = await _broker.MergeCanonicalUidAsync(logicalDevId, canonicalUid, activeProfileId).ConfigureAwait(false);
                    if (merged is not null && merged.LogicalDeviceId != logicalDevId)
                    {
                        _deviceToInstance[merged.LogicalDeviceId] = inst.InstanceId;
                        inst.Devices[merged.LogicalDeviceId] = merged;
                    }
                }
                _broker.UpdateDeviceProfileAndStatus(logicalDevId, inst.DeviceStatus, activeProfileId, initTel, initTel is not null);
                if (initTel is not null)
                {
                    TelemetryReceived?.Invoke(logicalDevId, initTel);
                }
            }

            InstanceChanged?.Invoke(BuildSummary(inst));
            return new { accepted = true };
        }

        throw new AtcRpcException(AtcErrorCodes.MethodNotFound, $"Unknown host->core method '{req.Method}'.");
    }

    private Task HandleWorkerNotificationAsync(ManagedHostInstance inst, JsonRpcRequest req)
    {
        if (req.Method == RpcMethods.InstanceHeartbeat)
        {
            inst.LastHeartbeatUtc = DateTimeOffset.UtcNow;
            if (req.Params.TryGetProperty("status", out var stEl) &&
                Enum.TryParse<DeviceStatus>(stEl.GetString(), true, out var st))
            {
                inst.DeviceStatus = st;
            }
            if (req.Params.TryGetProperty("telemetry", out var telEl) &&
                telEl.ValueKind == JsonValueKind.Object)
            {
                var snap = JsonSerializer.Deserialize<TelemetrySnapshot>(telEl.GetRawText(), JsonRpcCodec.Options);
                if (snap is not null)
                {
                    var targetLid = string.IsNullOrWhiteSpace(snap.LogicalDeviceId)
                        ? inst.Devices.Keys.FirstOrDefault()
                        : snap.LogicalDeviceId;
                    if (!string.IsNullOrWhiteSpace(targetLid))
                    {
                        snap.LogicalDeviceId = targetLid;
                        _broker.UpdateDeviceProfileAndStatus(targetLid, snap.Status, telemetry: snap, markRefreshed: true);
                        TelemetryReceived?.Invoke(targetLid, snap);
                    }
                }
            }
        }
        else if (req.Method == RpcMethods.InstanceStatusChanged)
        {
            var oldSt = inst.DeviceStatus;
            if (req.Params.TryGetProperty("newStatus", out var stEl) &&
                Enum.TryParse<DeviceStatus>(stEl.GetString(), true, out var newSt))
            {
                inst.DeviceStatus = newSt;
                foreach (var lid in inst.Devices.Keys)
                {
                    _broker.UpdateDeviceProfileAndStatus(lid, newSt);
                    DeviceStatusChanged?.Invoke(lid, oldSt, newSt);
                }
                InstanceChanged?.Invoke(BuildSummary(inst));
            }
        }
        else if (req.Method == RpcMethods.InstanceError)
        {
            inst.LastError = req.Params.TryGetProperty("error", out var errEl) ? errEl.GetString() : "Unknown worker error";
            InstanceChanged?.Invoke(BuildSummary(inst));
        }

        return Task.CompletedTask;
    }

    private async Task WatchdogLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var inst in _instances.Values.ToList())
                {
                    if (inst.LifecycleLock.CurrentCount == 0)
                    {
                        continue;
                    }

                    if (inst.State == "running" && inst.Process is { HasExited: true })
                    {
                        var rc = inst.Process.ExitCode;
                        await inst.LifecycleLock.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            inst.LastError = $"Host exited unexpectedly (code={rc})";
                            await TerminateProcessLockedAsync(inst).ConfigureAwait(false);

                            var policy = inst.Plugin.RestartPolicy;
                            if (inst.RunMode == RunMode.Persistent &&
                                !inst.Devices.IsEmpty &&
                                inst.RestartCount < policy.MaxRetries)
                            {
                                var delay = Math.Min(
                                    policy.InitialBackoffSec * Math.Pow(policy.BackoffMultiplier, inst.RestartCount),
                                    policy.MaxBackoffSec);
                                inst.RestartCount++;
                                inst.NextRestartAtUtc = now.AddSeconds(delay);
                                inst.State = "backoff";
                            }
                            else
                            {
                                inst.State = inst.RunMode == RunMode.Persistent ? "failed" : "stopped";
                            }
                        }
                        finally
                        {
                            inst.LifecycleLock.Release();
                        }
                        InstanceChanged?.Invoke(BuildSummary(inst));
                        continue;
                    }

                    if (inst.State == "backoff" &&
                        inst.NextRestartAtUtc.HasValue &&
                        now >= inst.NextRestartAtUtc.Value &&
                        !inst.Devices.IsEmpty)
                    {
                        try
                        {
                            await EnsureInstanceRunningAsync(inst, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            inst.LastError = ex.Message;
                            var policy = inst.Plugin.RestartPolicy;
                            if (inst.RestartCount >= policy.MaxRetries)
                            {
                                inst.State = "failed";
                                inst.NextRestartAtUtc = null;
                            }
                            else
                            {
                                var delay = Math.Min(
                                    policy.InitialBackoffSec * Math.Pow(policy.BackoffMultiplier, inst.RestartCount),
                                    policy.MaxBackoffSec);
                                inst.RestartCount++;
                                inst.NextRestartAtUtc = DateTimeOffset.UtcNow.AddSeconds(delay);
                            }
                            InstanceChanged?.Invoke(BuildSummary(inst));
                        }
                        continue;
                    }

                    if (inst.State == "running" &&
                        inst.RestartCount > 0 &&
                        inst.StartedAtUtc.HasValue &&
                        (now - inst.StartedAtUtc.Value).TotalSeconds >= inst.Plugin.RestartPolicy.ResetAfterSec)
                    {
                        inst.RestartCount = 0;
                    }

                    if (inst.State == "running" &&
                        inst.RunMode == RunMode.OnDemand &&
                        (now - inst.LastActivityUtc).TotalSeconds >= inst.Plugin.IdleTimeoutSec)
                    {
                        await StopInstanceAsync(inst.InstanceId, "idle_timeout", ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep watchdog resilient.
            }

            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static async Task TerminateProcessLockedAsync(ManagedHostInstance inst)
    {
        if (inst.RpcChannel is not null)
        {
            try
            {
                await inst.RpcChannel.SendRequestAsync(RpcMethods.InstanceShutdown, new { }, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown RPC timeout.
            }
            await inst.RpcChannel.DisposeAsync().ConfigureAwait(false);
            inst.RpcChannel = null;
        }

        inst.PipeStream?.Dispose();
        inst.PipeStream = null;

        if (inst.Process is not null)
        {
            try
            {
                if (!inst.Process.HasExited)
                {
                    if (!inst.Process.WaitForExit(2000))
                    {
                        inst.Process.Kill(entireProcessTree: true);
                        inst.Process.WaitForExit(2000);
                    }
                }
            }
            catch
            {
                // Ignore termination errors.
            }
            inst.Process.Dispose();
            inst.Process = null;
        }

        inst.Pid = null;
        inst.ShmBuffer?.Dispose();
        inst.ShmBuffer = null;
    }

    public HostInstanceSummary BuildSummary(ManagedHostInstance inst) => new()
    {
        InstanceId = inst.InstanceId,
        PluginId = inst.Plugin.Id,
        Arch = inst.Arch,
        RunMode = inst.RunMode,
        State = inst.State,
        DeviceStatus = inst.DeviceStatus,
        Pid = inst.Pid,
        PipeName = inst.PipeName,
        ShmName = inst.ShmName,
        ResourceLockKey = inst.ResourceLockKey,
        RestartCount = inst.RestartCount,
        UptimeSec = inst.StartedAtUtc.HasValue && inst.State == "running"
            ? Math.Round((DateTimeOffset.UtcNow - inst.StartedAtUtc.Value).TotalSeconds, 1)
            : 0.0,
        LastError = inst.LastError,
        LastHeartbeatUtc = inst.LastHeartbeatUtc,
        Devices = [.. inst.Devices.Keys],
    };

    private ProcessStartInfo BuildHostProcessStartInfo(string hostExe, bool isX86)
    {
        var workDir = Path.GetDirectoryName(hostExe) ?? _paths.BaseDirectory;
        var hostDll = Path.ChangeExtension(hostExe, ".dll");
        var dotnetExe = isX86
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "dotnet.exe")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");

        if (File.Exists(hostDll) && File.Exists(dotnetExe))
        {
            var psiDotnet = new ProcessStartInfo
            {
                FileName = dotnetExe,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psiDotnet.ArgumentList.Add("exec");
            psiDotnet.ArgumentList.Add(hostDll);
            return psiDotnet;
        }

        return new ProcessStartInfo
        {
            FileName = hostExe,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
    }

    private static string EncodeB64Json(object obj)
    {
        var json = JsonSerializer.Serialize(obj, JsonRpcCodec.Options);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private static async Task DrainReaderAsync(
        StreamReader reader,
        ConcurrentQueue<string> tail,
        string label)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    tail.Enqueue($"[{label}] {line}");
                    while (tail.Count > 15)
                    {
                        tail.TryDequeue(out _);
                    }
                }
            }
        }
        catch
        {
            // Ignore stream end.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _watchdogCts?.Cancel();
        if (_watchdogTask is not null)
        {
            try
            {
                await _watchdogTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore teardown wait timeout.
            }
        }
        _watchdogCts?.Dispose();

        foreach (var iid in _instances.Keys.ToList())
        {
            await StopInstanceAsync(iid, "daemon_shutdown").ConfigureAwait(false);
        }
    }
}
