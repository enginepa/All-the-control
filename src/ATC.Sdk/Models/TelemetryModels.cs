using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATC.Sdk.Models;

public sealed class MetricDescriptor
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Unit { get; set; }
    public string DataType { get; set; } = "number"; // number | boolean | string
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
}

public sealed class MetricValue
{
    public string Key { get; set; } = string.Empty;
    public object? Value { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public double? AsDouble()
    {
        if (Value is null)
        {
            return null;
        }
        if (Value is double d) return d;
        if (Value is float f) return f;
        if (Value is int i) return i;
        if (Value is long l) return l;
        if (Value is decimal m) return (double)m;
        if (Value is bool b) return b ? 1.0 : 0.0;
        if (Value is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Number => je.TryGetDouble(out var n) ? n : null,
                JsonValueKind.True => 1.0,
                JsonValueKind.False => 0.0,
                JsonValueKind.String => double.TryParse(je.GetString(), out var s) ? s : null,
                _ => null,
            };
        }
        return double.TryParse(Value.ToString(), out var parsed) ? parsed : null;
    }

    public bool? AsBool()
    {
        if (Value is null) return null;
        if (Value is bool b) return b;
        if (Value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.True) return true;
            if (je.ValueKind == JsonValueKind.False) return false;
            if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var n)) return Math.Abs(n) > double.Epsilon;
            if (je.ValueKind == JsonValueKind.String && bool.TryParse(je.GetString(), out var sb)) return sb;
            return null;
        }
        if (bool.TryParse(Value.ToString(), out var parsed)) return parsed;
        var num = AsDouble();
        return num.HasValue ? Math.Abs(num.Value) > double.Epsilon : null;
    }

    public string AsString()
    {
        if (Value is null) return string.Empty;
        if (Value is JsonElement je) return je.ToString();
        return Value.ToString() ?? string.Empty;
    }
}

public sealed class TelemetrySnapshot
{
    public string LogicalDeviceId { get; set; } = string.Empty;
    public DeviceStatus Status { get; set; } = DeviceStatus.Online;
    public int? BatteryPercent { get; set; }
    public bool? Charging { get; set; }
    public double? TemperatureC { get; set; }
    public Dictionary<string, MetricValue> Metrics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MetricDescriptor> Descriptors { get; set; } = [];
    public DateTimeOffset CollectedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public MetricValue? TryGetMetric(string key)
    {
        if (Metrics.TryGetValue(key, out var val))
        {
            return val;
        }
        return key.ToLowerInvariant() switch
        {
            "battery_percent" when BatteryPercent.HasValue => new MetricValue { Key = "battery_percent", Value = BatteryPercent.Value, Unit = "%", UpdatedAtUtc = CollectedAtUtc },
            "charging" when Charging.HasValue => new MetricValue { Key = "charging", Value = Charging.Value, UpdatedAtUtc = CollectedAtUtc },
            "temperature_c" when TemperatureC.HasValue => new MetricValue { Key = "temperature_c", Value = TemperatureC.Value, Unit = "°C", UpdatedAtUtc = CollectedAtUtc },
            _ => null,
        };
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ControlKind
{
    Button,
    Toggle,
    Slider,
    Select,
    RgbMatrix,
    Keymap,
}

public sealed class ControlDescriptor
{
    public string ControlId { get; set; } = string.Empty;
    public string Capability { get; set; } = string.Empty;
    public ControlKind Kind { get; set; }
    public string Label { get; set; } = string.Empty;
    public object? Value { get; set; }
    public List<string>? Options { get; set; }
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    public double? Step { get; set; }
}

public sealed class ControlCommand
{
    public string Capability { get; set; } = string.Empty;
    public Dictionary<string, object?> Payload { get; set; } = new();
    public string? TargetDeviceId { get; set; }
    public string? ControlId { get; set; }
}

public sealed class DeviceStatusReport
{
    public DeviceStatus Status { get; set; } = DeviceStatus.Online;
    public TelemetrySnapshot? Telemetry { get; set; }
    public string? ActiveDeviceProfileId { get; set; }
    public string? CanonicalHardwareUid { get; set; }
    public Dictionary<string, object?> Details { get; set; } = new();
    public Dictionary<string, DeviceStatus> PerDeviceStatus { get; set; } = new();
}

public sealed class RefreshResult
{
    public string LogicalDeviceId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public TelemetrySnapshot? Telemetry { get; set; }
    public DeviceStatus Status { get; set; } = DeviceStatus.Offline;
    public DateTimeOffset RefreshedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public long DurationMs { get; set; }
    public string? Error { get; set; }
}
