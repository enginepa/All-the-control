using System.Text.Json.Serialization;

namespace ATC.Sdk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EndpointState
{
    Available,
    Active,
    Standby,
    Disconnected,
    Lost,
}

public sealed class ChannelEndpoint
{
    public string EndpointKey { get; set; } = string.Empty;
    public TransportKind Transport { get; set; } = TransportKind.UsbHid;
    public string? DevicePath { get; set; }
    public string? Vid { get; set; }
    public string? Pid { get; set; }
    public string? BleAddress { get; set; }
    public string? SerialNumber { get; set; }
    public string? FeatureSignature { get; set; }
    public int Priority { get; set; }
    public EndpointState State { get; set; } = EndpointState.Available;
    public Dictionary<string, object?> RawInfo { get; set; } = new();
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConsumerLease
{
    public string LeaseId { get; set; } = Guid.NewGuid().ToString("N");
    public string ConsumerName { get; set; } = string.Empty;
    public string LogicalDeviceId { get; set; } = string.Empty;
    public string EndpointKey { get; set; } = string.Empty;
    public DateTimeOffset AcquiredAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class LogicalDevice
{
    public string LogicalDeviceId { get; set; } = string.Empty;
    public string PluginId { get; set; } = string.Empty;
    public string? DeviceProfileId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? CanonicalUid { get; set; }
    public string? SerialNumber { get; set; }
    public string? ResourceLockKey { get; set; }

    public TransportPreference PreferredTransport { get; set; } = TransportPreference.Auto;
    public TransportKind ActiveTransport { get; set; } = TransportKind.UsbHid;
    public string? ActiveEndpointKey { get; set; }
    public DeviceStatus Status { get; set; } = DeviceStatus.Offline;
    public bool IsManuallyDisconnected { get; set; }
    public bool IsOnline { get; set; }

    public Dictionary<string, object?> Config { get; set; } = new();
    public TelemetrySnapshot? LastTelemetry { get; set; }
    public DateTimeOffset? LastRefreshedUtc { get; set; }
    public bool IsRefreshing { get; set; }

    public List<ChannelEndpoint> Endpoints { get; set; } = [];
    public List<ConsumerLease> ActiveLeases { get; set; } = [];
    public List<CapabilityDeclaration> Capabilities { get; set; } = [];
    public List<ControlDescriptor> Controls { get; set; } = [];
    public List<string> RunningConflicts { get; set; } = [];
    public DateTimeOffset FirstSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
}
