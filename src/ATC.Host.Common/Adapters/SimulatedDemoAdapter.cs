using System.Text.Json;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

namespace ATC.Host.Common.Adapters;

/// <summary>
/// Deterministic cross-architecture simulation adapter used for offline UI development,
/// multi-mode UID merging tests, active refresh verification, and Seqlock SHM validation.
/// </summary>
public sealed class SimulatedDemoAdapter : IDeviceAdapter
{
    private AdapterContext _ctx = new();
    private DeviceStatus _status = DeviceStatus.Online;
    private int _battery = 85;
    private bool _charging = false;
    private double _temp = 33.4;
    private int _dpi = 1600;
    private long _lastFrameSeq;
    private int _lastFrameBytes;
    private readonly List<string> _attachedEndpoints = [];

    public Task<AdapterInitResult> InitAsync(AdapterContext context, CancellationToken ct = default)
    {
        _ctx = context;
        _attachedEndpoints.Add(context.LogicalDeviceId);

        var canonicalUid = context.HardwareParams.TryGetValue("simulated_canonical_uid", out var uidObj)
            ? uidObj?.ToString()
            : null;

        return Task.FromResult(new AdapterInitResult
        {
            Ready = true,
            ActiveDeviceProfileId = context.DeviceProfileId,
            CanonicalHardwareUid = canonicalUid,
            InitialTelemetry = BuildTelemetry(),
            Details = new()
            {
                ["arch"] = Environment.Is64BitProcess ? "x64" : "x86",
                ["bits"] = Environment.Is64BitProcess ? "64bit" : "32bit",
            },
        });
    }

    public Task<TelemetrySnapshot> RefreshAsync(CancellationToken ct = default)
    {
        _temp = Math.Round(_temp + 0.1, 1);
        return Task.FromResult(BuildTelemetry());
    }

    public Task<TelemetrySnapshot> RequestTelemetryAsync(IReadOnlyList<string>? metricKeys = null, CancellationToken ct = default) =>
        Task.FromResult(BuildTelemetry());

    public Task<Dictionary<string, object?>> SetControlAsync(ControlCommand command, CancellationToken ct = default)
    {
        if (command.Capability.Equals("lifecycle", StringComparison.OrdinalIgnoreCase) &&
            command.Payload.TryGetValue("status", out var stObj) &&
            Enum.TryParse<DeviceStatus>(stObj?.ToString(), true, out var nextStatus))
        {
            _status = nextStatus;
        }
        if (command.Payload.TryGetValue("battery_percent", out var batObj) && int.TryParse(batObj?.ToString(), out var bat))
        {
            _battery = Math.Clamp(bat, 0, 100);
        }
        if (command.Payload.TryGetValue("charging", out var chObj) && bool.TryParse(chObj?.ToString(), out var ch))
        {
            _charging = ch;
        }
        if (command.Payload.TryGetValue("dpi_stage_1", out var dpiObj) && int.TryParse(dpiObj?.ToString(), out var dpi))
        {
            _dpi = dpi;
        }

        return Task.FromResult(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["arch"] = Environment.Is64BitProcess ? "x64" : "x86",
            ["bits"] = Environment.Is64BitProcess ? "64bit" : "32bit",
            ["status"] = _status.ToString(),
            ["battery_percent"] = _battery,
            ["charging"] = _charging,
            ["dpi"] = _dpi,
            ["last_frame_seq"] = _lastFrameSeq,
            ["last_frame_bytes"] = _lastFrameBytes,
        });
    }

    public Task RenderFrameAsync(ReadOnlyMemory<byte> frameData, FrameHeader header, CancellationToken ct = default)
    {
        _lastFrameSeq = header.Sequence;
        _lastFrameBytes = header.PayloadLength;
        return Task.CompletedTask;
    }

    public Task<DeviceStatusReport> PollStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(new DeviceStatusReport
        {
            Status = _status,
            Telemetry = BuildTelemetry(),
            ActiveDeviceProfileId = _ctx.DeviceProfileId,
            Details = new()
            {
                ["arch"] = Environment.Is64BitProcess ? "x64" : "x86",
                ["last_frame_seq"] = _lastFrameSeq,
                ["last_frame_bytes"] = _lastFrameBytes,
                ["attached_count"] = _attachedEndpoints.Count,
            },
        });

    public Task<Dictionary<string, object?>> AttachEndpointAsync(
        string logicalDeviceId,
        TransportKind transport,
        Dictionary<string, object?> hardwareParams,
        Dictionary<string, object?>? config = null,
        CancellationToken ct = default)
    {
        if (!_attachedEndpoints.Contains(logicalDeviceId))
        {
            _attachedEndpoints.Add(logicalDeviceId);
        }
        return Task.FromResult(new Dictionary<string, object?>
        {
            ["attached"] = logicalDeviceId,
            ["transport"] = transport.ToProtocolString(),
            ["count"] = _attachedEndpoints.Count,
        });
    }

    public Task<Dictionary<string, object?>> DetachEndpointAsync(string logicalDeviceId, CancellationToken ct = default)
    {
        _attachedEndpoints.Remove(logicalDeviceId);
        return Task.FromResult(new Dictionary<string, object?>
        {
            ["detached"] = logicalDeviceId,
        });
    }

    private TelemetrySnapshot BuildTelemetry() => new()
    {
        LogicalDeviceId = _ctx.LogicalDeviceId,
        Status = _status,
        BatteryPercent = _battery,
        Charging = _charging,
        TemperatureC = _temp,
        CollectedAtUtc = DateTimeOffset.UtcNow,
        Metrics = new(StringComparer.OrdinalIgnoreCase)
        {
            ["battery_percent"] = new() { Key = "battery_percent", Value = _battery, Unit = "%" },
            ["charging"] = new() { Key = "charging", Value = _charging },
            ["temperature_c"] = new() { Key = "temperature_c", Value = _temp, Unit = "°C" },
            ["dpi"] = new() { Key = "dpi", Value = _dpi, Unit = "DPI" },
            ["last_frame_seq"] = new() { Key = "last_frame_seq", Value = _lastFrameSeq },
        },
        Descriptors =
        [
            new() { Key = "battery_percent", DisplayName = "电池电量", Unit = "%", DataType = "number", MinValue = 0, MaxValue = 100 },
            new() { Key = "charging", DisplayName = "充电状态", DataType = "boolean" },
            new() { Key = "temperature_c", DisplayName = "温度", Unit = "°C", DataType = "number" },
            new() { Key = "dpi", DisplayName = "当前 DPI", Unit = "DPI", DataType = "number" },
        ],
    };

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
