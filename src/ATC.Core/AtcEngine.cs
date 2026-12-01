using System.Text.Json;
using ATC.Core.Automation;
using ATC.Core.Discovery;
using ATC.Core.Gateway;
using ATC.Core.Hosting;
using ATC.Core.Paths;
using ATC.Core.Storage;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

namespace ATC.Core;

/// <summary>
/// Unified ATC core orchestrator: Discovery + Multi-Mode Broker + x64/x86 Host Scheduler +
/// Active Refresh + Generic Automation + SQLite + Token-Authenticated WebSocket Gateway.
/// </summary>
public sealed class AtcEngine : IAsyncDisposable
{
    public PortablePaths Paths { get; }
    public AtcDatabase Database { get; }
    public PluginCatalog Catalog { get; }
    public DeviceBroker Broker { get; }
    public HostProcessScheduler Scheduler { get; }
    public SystemPowerExecutor PowerExecutor { get; }
    public AutomationEngine Automation { get; }
    public GatewaySecurityOptions GatewayOptions { get; }
    public WebSocketGateway Gateway { get; }

    public event Action<LogicalDevice>? DeviceUpdated;
    public event Action<string>? DeviceRemoved;
    public event Action<HostInstanceSummary>? InstanceChanged;
    public event Action<AutomationNotification>? AutomationNotificationRaised;
    public event Action<PowerCountdownEvent>? PowerCountdownChanged;
    public event Action<AutomationExecutionRecord>? AutomationExecuted;

    public AtcEngine(
        PortablePaths? paths = null,
        bool startDiscoveryLoop = true,
        Func<List<HidDeviceInfo>>? hidEnumeratorOverride = null,
        int? overrideGatewayPort = null,
        bool dryRunPower = false)
    {
        Paths = paths ?? new PortablePaths();
        Paths.EnsureDirectories();

        Database = new AtcDatabase(Paths.DatabasePath);
        Catalog = new PluginCatalog();
        Catalog.Scan(Paths.PluginsDirectory);
        Broker = new DeviceBroker(Database, Catalog, hidEnumerator: hidEnumeratorOverride);
        Scheduler = new HostProcessScheduler(Paths, Broker);
        PowerExecutor = new SystemPowerExecutor { DryRun = dryRunPower };
        Automation = new AutomationEngine(Database, PowerExecutor);

        var rawEnabled = Database.GetSetting("ws_enabled");
        var gatewayEnabled = string.IsNullOrWhiteSpace(rawEnabled) ||
                             !string.Equals(rawEnabled, "false", StringComparison.OrdinalIgnoreCase);

        if (double.TryParse(Database.GetSetting("bg_poll_interval_sec"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pollSec) &&
            pollSec is >= 0.5 and <= 60.0)
        {
            Broker.SetPollInterval(TimeSpan.FromSeconds(pollSec));
        }

        var rawBindAddr = Database.GetSetting("ws_bind_address") ?? "127.0.0.1";
        var rawPort = overrideGatewayPort ?? (int.TryParse(Database.GetSetting("ws_port"), out var p) ? p : 17650);
        if (!WebSocketGateway.TryValidateEndpoint(rawBindAddr, rawPort, out _, out var bindAddr, out _, allowEphemeralZero: overrideGatewayPort == 0))
        {
            bindAddr = "127.0.0.1";
            rawPort = overrideGatewayPort ?? 17650;
        }
        var port = rawPort;
        var allowLoopback = bool.TryParse(Database.GetSetting("ws_allow_loopback_no_auth"), out var al) && al;
        var token = Database.GetOrCreateWsToken();

        GatewayOptions = new GatewaySecurityOptions
        {
            Enabled = gatewayEnabled,
            BindAddress = bindAddr,
            Port = port,
            AllowLoopbackWithoutToken = allowLoopback,
            Token = token,
        };
        Gateway = new WebSocketGateway(GatewayOptions)
        {
            SnapshotProvider = BuildSnapshotPayload,
            OnRpcRequestAsync = HandleGatewayRpcAsync,
            OnHttpRequestAsync = (req, ct) => HttpRestRouter.HandleAsync(this, req, ct),
        };

        _startDiscoveryLoop = startDiscoveryLoop;
        WireInternalEvents();
    }

    private readonly bool _startDiscoveryLoop;

    private void WireInternalEvents()
    {
        Broker.IsHostActiveChecker = Scheduler.IsDeviceActive;
        Broker.OnDeviceBecameActiveAsync = async (dev, plugin) =>
        {
            await Scheduler.HandleDeviceActiveAsync(dev, plugin).ConfigureAwait(false);
            await Automation.OnDeviceEventAsync(dev, "online").ConfigureAwait(false);
        };
        Broker.OnDeviceTransportSwitchedAsync = async (dev, oldEp, newEp) =>
        {
            await Scheduler.HandleTransportSwitchedAsync(dev, oldEp, newEp).ConfigureAwait(false);
            await Automation.OnDeviceEventAsync(dev, "transport_changed").ConfigureAwait(false);
        };
        Broker.OnDeviceShouldStopHostAsync = async devId =>
        {
            await Scheduler.HandleDeviceStopAsync(devId).ConfigureAwait(false);
        };

        Broker.DeviceUpdated += dev =>
        {
            Automation.UpdateDeviceSnapshot(dev);
            DeviceUpdated?.Invoke(dev);
            _ = Gateway.BroadcastEventAsync("device.updated", dev);
        };
        Broker.DeviceRemoved += devId =>
        {
            DeviceRemoved?.Invoke(devId);
            _ = Gateway.BroadcastEventAsync("device.removed", new { logicalDeviceId = devId });
        };

        Scheduler.InstanceChanged += summary =>
        {
            InstanceChanged?.Invoke(summary);
            _ = Gateway.BroadcastEventAsync("instance.state", summary);
        };
        Scheduler.TelemetryReceived += (devId, snap) =>
        {
            _ = Gateway.BroadcastEventAsync("device.telemetry", new { logicalDeviceId = devId, telemetry = snap });
            if (Broker.GetDevice(devId) is { } dev)
            {
                _ = Automation.OnTelemetryUpdatedAsync(dev, snap);
            }
        };
        Scheduler.DeviceStatusChanged += (devId, _oldSt, newSt) =>
        {
            if (Broker.GetDevice(devId) is { } dev)
            {
                _ = Automation.OnDeviceEventAsync(dev, newSt.ToString().ToLowerInvariant());
            }
        };

        Automation.ExecuteControlAsync = (devId, cmd, ct) => Scheduler.SendControlAsync(devId, cmd, ct);
        Automation.RefreshDeviceAsync = (devId, ct) => Scheduler.RefreshDeviceAsync(devId, ct);
        Automation.NotificationRaised += note =>
        {
            AutomationNotificationRaised?.Invoke(note);
            _ = Gateway.BroadcastEventAsync("automation.notify", note);
        };
        Automation.RuleExecuted += rec =>
        {
            AutomationExecuted?.Invoke(rec);
            _ = Gateway.BroadcastEventAsync("automation.triggered", rec);
        };
        PowerExecutor.CountdownChanged += evt =>
        {
            PowerCountdownChanged?.Invoke(evt);
            _ = Gateway.BroadcastEventAsync("automation.power_countdown", evt);
        };
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        Catalog.Scan(Paths.PluginsDirectory);
        Broker.HydrateCatalogMetadata();
        Scheduler.Start();
        Automation.Start();
        if (GatewayOptions.Enabled)
        {
            Gateway.Start();
        }
        await Broker.ScanOnceAsync(ct).ConfigureAwait(false);
        if (_startDiscoveryLoop)
        {
            Broker.StartBackgroundDiscovery();
        }
    }

    public Task<RefreshResult> RefreshDeviceAsync(string logicalDeviceId, CancellationToken ct = default) =>
        Scheduler.RefreshDeviceAsync(logicalDeviceId, ct);

    public Task<List<RefreshResult>> RefreshAllDevicesAsync(CancellationToken ct = default) =>
        Scheduler.RefreshAllDevicesAsync(ct);

    public async Task ReloadPluginsAsync(CancellationToken ct = default)
    {
        Catalog.Scan(Paths.PluginsDirectory);
        Broker.HydrateCatalogMetadata();
        await Broker.ScanOnceAsync(ct).ConfigureAwait(false);
        await Gateway.BroadcastEventAsync("plugins.reloaded", new
        {
            plugins = Catalog.Plugins.Keys.ToArray(),
            errors = Catalog.PluginErrors,
        }, ct).ConfigureAwait(false);
    }

    public string ResetGatewayToken()
    {
        var token = Database.ResetWsToken();
        GatewayOptions.Token = token;
        Gateway.UpdateToken(token);
        return token;
    }

    public async Task SetGatewayEnabledAsync(bool enabled)
    {
        if (enabled)
        {
            if (!Gateway.IsListening)
            {
                Gateway.Start();
            }
        }
        else
        {
            await Gateway.StopAsync().ConfigureAwait(false);
        }

        GatewayOptions.Enabled = enabled;
        Database.SetSetting("ws_enabled", enabled ? "true" : "false");
    }

    public void UpdateBackgroundPollInterval(double seconds)
    {
        var clamped = Math.Clamp(seconds, 0.5, 60.0);
        Broker.SetPollInterval(TimeSpan.FromSeconds(clamped));
        Database.SetSetting("bg_poll_interval_sec", clamped.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task UpdateGatewaySettingsAsync(string bindAddress, int port, bool allowLoopbackWithoutToken)
    {
        if (!WebSocketGateway.TryValidateEndpoint(bindAddress, port, out _, out var normalizedAddr, out var err, allowEphemeralZero: false))
        {
            throw new ArgumentException(err ?? "无效的网关监听配置。");
        }

        if (GatewayOptions.Enabled)
        {
            await Gateway.RestartAsync(normalizedAddr, port, allowLoopbackWithoutToken, GatewayOptions.Token)
                .ConfigureAwait(false);
        }
        else
        {
            GatewayOptions.BindAddress = normalizedAddr;
            GatewayOptions.Port = port;
            GatewayOptions.AllowLoopbackWithoutToken = allowLoopbackWithoutToken;
        }

        Database.SetSetting("ws_bind_address", normalizedAddr);
        Database.SetSetting("ws_port", port.ToString());
        Database.SetSetting("ws_allow_loopback_no_auth", allowLoopbackWithoutToken.ToString());
    }

    public bool CancelPowerCountdown(string requestId) => PowerExecutor.CancelCountdown(requestId);

    public object BuildSnapshotPayload() => new
    {
        gateway = new
        {
            bindAddress = GatewayOptions.BindAddress,
            port = Gateway.ActualPort,
            allowLoopbackWithoutToken = GatewayOptions.AllowLoopbackWithoutToken,
        },
        plugins = Catalog.Plugins.Values.Select(p => new
        {
            p.Id,
            p.Name,
            p.Version,
            p.Arch,
            p.RunMode,
            deviceProfiles = p.DeviceProfiles.Keys.ToArray(),
        }).ToArray(),
        devices = Broker.GetAllDevices(),
        instances = Scheduler.ListInstances(),
        automationRules = Automation.GetRules(),
    };

    private async Task<object?> HandleGatewayRpcAsync(JsonRpcRequest req, CancellationToken ct)
    {
        switch (req.Method)
        {
            case "system.snapshot":
                return BuildSnapshotPayload();

            case RpcMethods.DeviceRefresh:
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                return await RefreshDeviceAsync(lid, ct).ConfigureAwait(false);
            }

            case "device.refresh_all":
                return await RefreshAllDevicesAsync(ct).ConfigureAwait(false);

            case RpcMethods.DeviceSetControl:
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                var cmd = JsonSerializer.Deserialize<ControlCommand>(req.Params.GetProperty("command").GetRawText(), JsonRpcCodec.Options)
                    ?? throw new AtcRpcException(AtcErrorCodes.InvalidParams, "Invalid command");
                return await Scheduler.SendControlAsync(lid, cmd, ct).ConfigureAwait(false);
            }

            case "device.disconnect":
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                return await Broker.DisconnectDeviceAsync(lid, ct).ConfigureAwait(false);
            }

            case "device.connect":
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                return await Broker.ReconnectDeviceAsync(lid, ct).ConfigureAwait(false);
            }

            case "device.delete":
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                var ignore = req.Params.TryGetProperty("ignoreEndpoint", out var igEl) && igEl.GetBoolean();
                var deleted = await Broker.DeleteDeviceAsync(lid, ignore, ct).ConfigureAwait(false);
                return new { deleted, logicalDeviceId = lid, ignored = ignore };
            }

            case "device.set_transport":
            {
                var lid = req.Params.GetProperty("logicalDeviceId").GetString() ?? "";
                var prefStr = req.Params.GetProperty("preferredTransport").GetString() ?? "Auto";
                var pref = Enum.TryParse<TransportPreference>(prefStr, true, out var p) ? p : TransportPreference.Auto;
                return await Broker.SetPreferredTransportAsync(lid, pref, ct).ConfigureAwait(false);
            }

            case "automation.cancel_power":
            {
                var reqId = req.Params.GetProperty("requestId").GetString() ?? "";
                return new { cancelled = PowerExecutor.CancelCountdown(reqId) };
            }

            case "automation.list_rules":
                return Automation.GetRules();

            default:
                throw new AtcRpcException(AtcErrorCodes.MethodNotFound, $"Unknown gateway RPC method '{req.Method}'.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Broker.StopBackgroundDiscoveryAsync().ConfigureAwait(false);
        await Automation.StopAsync().ConfigureAwait(false);
        PowerExecutor.Dispose();
        await Scheduler.DisposeAsync().ConfigureAwait(false);
        await Gateway.DisposeAsync().ConfigureAwait(false);
        Broker.Dispose();
        Database.Dispose();
    }
}
