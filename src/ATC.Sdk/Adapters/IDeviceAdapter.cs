using ATC.Sdk.Models;

namespace ATC.Sdk.Adapters;

public sealed class AdapterContext
{
    public string InstanceId { get; set; } = string.Empty;
    public string LogicalDeviceId { get; set; } = string.Empty;
    public string PluginId { get; set; } = string.Empty;
    public string PluginDir { get; set; } = string.Empty;
    public string? NativeDir { get; set; }
    public string? DevicesDir { get; set; }
    public string? LocalesDir { get; set; }
    public string? DeviceProfileId { get; set; }
    public DeviceProfile? DeviceProfile { get; set; }
    public TransportKind Transport { get; set; } = TransportKind.UsbHid;
    public Dictionary<string, object?> HardwareParams { get; set; } = new();
    public string? ResourceLockKey { get; set; }
    public Dictionary<string, object?> Config { get; set; } = new();
    public string? ShmName { get; set; }
    public int ShmSize { get; set; }
}

public sealed class FrameHeader
{
    public long Sequence { get; init; }
    public long TimestampUs { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public ColorFormat ColorFormat { get; init; }
    public int PayloadLength { get; init; }
}

public sealed class AdapterInitResult
{
    public bool Ready { get; set; } = true;
    public string? ActiveDeviceProfileId { get; set; }
    public string? CanonicalHardwareUid { get; set; }
    public TelemetrySnapshot? InitialTelemetry { get; set; }
    public Dictionary<string, object?> Details { get; set; } = new();
}

/// <summary>
/// Unified hardware driver contract implemented by all x64 and x86 adapters.
/// </summary>
public interface IDeviceAdapter : IAsyncDisposable
{
    Task<AdapterInitResult> InitAsync(AdapterContext context, CancellationToken ct = default);

    /// <summary>
    /// Actively query hardware for fresh telemetry/state (invoked by single-card / global refresh).
    /// </summary>
    Task<TelemetrySnapshot> RefreshAsync(CancellationToken ct = default);

    /// <summary>
    /// Request specific or full telemetry update without tearing down the active session.
    /// </summary>
    Task<TelemetrySnapshot> RequestTelemetryAsync(IReadOnlyList<string>? metricKeys = null, CancellationToken ct = default);

    Task<Dictionary<string, object?>> SetControlAsync(ControlCommand command, CancellationToken ct = default);

    Task RenderFrameAsync(ReadOnlyMemory<byte> frameData, FrameHeader header, CancellationToken ct = default);

    Task<DeviceStatusReport> PollStatusAsync(CancellationToken ct = default);

    Task<Dictionary<string, object?>> AttachEndpointAsync(
        string logicalDeviceId,
        TransportKind transport,
        Dictionary<string, object?> hardwareParams,
        Dictionary<string, object?>? config = null,
        CancellationToken ct = default);

    Task<Dictionary<string, object?>> DetachEndpointAsync(string logicalDeviceId, CancellationToken ct = default);
}
