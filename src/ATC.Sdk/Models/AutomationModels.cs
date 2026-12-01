using System.Text.Json.Serialization;

namespace ATC.Sdk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TriggerKind
{
    TelemetryThreshold,
    DeviceEvent,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComparisonOp
{
    Lt,
    Lte,
    Gt,
    Gte,
    Eq,
    Neq,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActionKind
{
    SetDeviceControl,
    Notify,
    SystemPower,
    RefreshDevice,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PowerActionKind
{
    None,
    NotifyOnly,
    Sleep,
    Hibernate,
    Shutdown,
}

public sealed class AutomationTrigger
{
    public TriggerKind Kind { get; set; } = TriggerKind.TelemetryThreshold;
    public string DeviceId { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public string MetricKey { get; set; } = "battery_percent";
    public string? MetricBinding { get; set; }
    public ComparisonOp Operator { get; set; } = ComparisonOp.Lte;
    public double Threshold { get; set; }
    public string? EventName { get; set; } // e.g., online, offline, standby, disconnected

    public static bool IsWildcardOrEmptyDevice(string? deviceId) =>
        string.IsNullOrWhiteSpace(deviceId) || deviceId.Trim() == "*";

    public static string FormatMetricBinding(string deviceName, string metricKey) =>
        $"{deviceName.Trim()}:{metricKey.Trim()}";

    public static bool TryParseMetricBinding(string? binding, out string deviceName, out string metricKey)
    {
        deviceName = string.Empty;
        metricKey = string.Empty;
        if (string.IsNullOrWhiteSpace(binding)) return false;
        int idx = binding.LastIndexOf(':');
        if (idx <= 0 || idx >= binding.Length - 1) return false;
        deviceName = binding[..idx].Trim();
        metricKey = binding[(idx + 1)..].Trim();
        return !string.IsNullOrWhiteSpace(deviceName) && !string.IsNullOrWhiteSpace(metricKey);
    }
}

public sealed class AutomationCondition
{
    public string? DeviceId { get; set; } // null => use triggering device
    public string Field { get; set; } = "charging"; // metric key or status/active_transport
    public ComparisonOp Operator { get; set; } = ComparisonOp.Eq;
    public string ExpectedValue { get; set; } = "false";
}

public sealed class AutomationAction
{
    public ActionKind Kind { get; set; } = ActionKind.Notify;
    public string? TargetDeviceId { get; set; }
    public string? Capability { get; set; }
    public string? ControlId { get; set; }
    public Dictionary<string, object?> Payload { get; set; } = new();

    public string? NotificationTitle { get; set; }
    public string? NotificationMessage { get; set; }
    public bool PlaySound { get; set; } = true;

    public PowerActionKind PowerAction { get; set; } = PowerActionKind.None;
    public int CountdownSeconds { get; set; } = 60;
}

public sealed class AutomationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public AutomationTrigger Trigger { get; set; } = new();
    public List<AutomationCondition> Conditions { get; set; } = [];
    public List<AutomationAction> Actions { get; set; } = [];

    // Anti-jitter / debounce / hysteresis settings
    public double Hysteresis { get; set; } = 5.0;
    public int SustainedSeconds { get; set; } = 15;
    public int CooldownSeconds { get; set; } = 300;
    public DateTimeOffset? LastTriggeredUtc { get; set; }
}

public sealed class PowerCountdownEvent
{
    public string RequestId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public PowerActionKind Action { get; set; } = PowerActionKind.Shutdown;
    public int TotalSeconds { get; set; }
    public int RemainingSeconds { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool Cancelled { get; set; }
    public bool Executed { get; set; }
    public bool DryRun { get; set; }
}

public sealed class AutomationExecutionRecord
{
    public long Id { get; set; }
    public string RuleId { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public string TriggerDeviceId { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public DateTimeOffset ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public string LocalExecutedTimeText => ExecutedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}
