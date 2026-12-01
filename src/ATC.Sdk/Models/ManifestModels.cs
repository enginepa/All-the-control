using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATC.Sdk.Models;

public sealed class UsbHidMatch
{
    [JsonPropertyName("vid")]
    public string Vid { get; set; } = string.Empty;

    [JsonPropertyName("pid")]
    public string Pid { get; set; } = string.Empty;

    [JsonPropertyName("usage_page")]
    public string? UsagePage { get; set; }

    [JsonPropertyName("usage")]
    public string? Usage { get; set; }

    [JsonPropertyName("interface_number")]
    public int? InterfaceNumber { get; set; }

    [JsonPropertyName("transport_hint")]
    public string? TransportHint { get; set; }

    public int ParseVid() => ParseHexOrInt(Vid);
    public int ParsePid() => ParseHexOrInt(Pid);
    public int? ParseUsagePage() => UsagePage is null ? null : ParseHexOrInt(UsagePage);
    public int? ParseUsage() => Usage is null ? null : ParseHexOrInt(Usage);

    public static int ParseHexOrInt(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return Convert.ToInt32(trimmed[2..], 16);
        }
        return int.Parse(trimmed);
    }
}

public sealed class BleMatch
{
    [JsonPropertyName("service_uuids")]
    public List<string> ServiceUuids { get; set; } = [];

    [JsonPropertyName("name_prefix")]
    public string? NamePrefix { get; set; }

    [JsonPropertyName("name_regex")]
    public string? NameRegex { get; set; }

    [JsonPropertyName("manufacturer_id")]
    public int? ManufacturerId { get; set; }

    [JsonPropertyName("manufacturer_data_prefix")]
    public string? ManufacturerDataPrefix { get; set; }

    [JsonPropertyName("manufacturer_data_regex")]
    public string? ManufacturerDataRegex { get; set; }
}

public sealed class LogicalIdStrategy
{
    [JsonPropertyName("namespace")]
    public string? Namespace { get; set; }

    [JsonPropertyName("fields")]
    public List<string> Fields { get; set; } = ["serial_number", "feature_signature", "mac_address", "vid_pid_path"];
}

public sealed class PluginMatch
{
    [JsonPropertyName("usb_hid")]
    public List<UsbHidMatch> UsbHid { get; set; } = [];

    [JsonPropertyName("ble")]
    public List<BleMatch> Ble { get; set; } = [];

    [JsonPropertyName("logical_id_strategy")]
    public LogicalIdStrategy LogicalIdStrategy { get; set; } = new();
}

public sealed class PluginDependencies
{
    [JsonPropertyName("pawnio")]
    public bool PawnIo { get; set; }

    [JsonPropertyName("native_dlls")]
    public List<string> NativeDlls { get; set; } = [];

    [JsonPropertyName("os_min_build")]
    public int? OsMinBuild { get; set; }
}

public sealed class ControlTabDeclaration
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "controls";

    [JsonPropertyName("control_ids")]
    public List<string> ControlIds { get; set; } = [];

    [JsonPropertyName("include_unassigned_controls")]
    public bool IncludeUnassignedControls { get; set; }

    [JsonPropertyName("include_rgb_matrix")]
    public bool IncludeRgbMatrix { get; set; }

    [JsonPropertyName("window_ids")]
    public List<string> WindowIds { get; set; } = [];

    [JsonPropertyName("developer_only")]
    public bool DeveloperOnly { get; set; }
}

public sealed class PluginWindowDeclaration
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("assembly")]
    public string? Assembly { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = "both";

    [JsonPropertyName("modal")]
    public bool Modal { get; set; }
}

public sealed class PluginShmConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("buffer_bytes")]
    public int BufferBytes { get; set; } = 65536;

    [JsonPropertyName("fps_limit")]
    public int FpsLimit { get; set; } = 60;
}

public sealed class RestartPolicy
{
    [JsonPropertyName("max_retries")]
    public int MaxRetries { get; set; } = 5;

    [JsonPropertyName("initial_backoff_sec")]
    public double InitialBackoffSec { get; set; } = 1.0;

    [JsonPropertyName("max_backoff_sec")]
    public double MaxBackoffSec { get; set; } = 30.0;

    [JsonPropertyName("backoff_multiplier")]
    public double BackoffMultiplier { get; set; } = 2.0;

    [JsonPropertyName("reset_after_sec")]
    public double ResetAfterSec { get; set; } = 60.0;
}

public sealed class CapabilityDeclaration
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("schema")]
    public Dictionary<string, JsonElement> Schema { get; set; } = new();
}

public sealed class DeviceProfile
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("match_priority")]
    public int MatchPriority { get; set; } = 100;

    [JsonPropertyName("match")]
    public PluginMatch Match { get; set; } = new();

    [JsonPropertyName("resource_lock_key")]
    public string? ResourceLockKey { get; set; }

    [JsonPropertyName("conflicting_processes")]
    public List<string>? ConflictingProcesses { get; set; }

    [JsonPropertyName("shm")]
    public PluginShmConfig? Shm { get; set; }

    [JsonPropertyName("capabilities")]
    public List<CapabilityDeclaration> Capabilities { get; set; } = [];

    [JsonPropertyName("control_tabs")]
    public List<ControlTabDeclaration> ControlTabs { get; set; } = [];

    [JsonPropertyName("defaults")]
    public Dictionary<string, JsonElement> Defaults { get; set; } = new();

    [JsonPropertyName("profile_params")]
    public Dictionary<string, JsonElement> ProfileParams { get; set; } = new();

    [JsonIgnore]
    public string ProfileFile { get; set; } = string.Empty;
}

public sealed class PluginManifest
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("runtime")]
    public string Runtime { get; set; } = "dotnet";

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = "x64";

    [JsonPropertyName("entry_assembly")]
    public string? EntryAssembly { get; set; }

    [JsonPropertyName("run_mode")]
    public string RunMode { get; set; } = "persistent";

    [JsonPropertyName("idle_timeout_sec")]
    public int IdleTimeoutSec { get; set; } = 60;

    [JsonPropertyName("shm")]
    public PluginShmConfig Shm { get; set; } = new();

    [JsonPropertyName("restart_policy")]
    public RestartPolicy RestartPolicy { get; set; } = new();

    [JsonPropertyName("dependencies")]
    public PluginDependencies Dependencies { get; set; } = new();

    [JsonPropertyName("devices_dir")]
    public string DevicesDir { get; set; } = "devices";

    [JsonPropertyName("default_device_profile")]
    public string? DefaultDeviceProfile { get; set; }

    [JsonPropertyName("locales_dir")]
    public string LocalesDir { get; set; } = "locales";

    [JsonPropertyName("default_locale")]
    public string DefaultLocale { get; set; } = "zh_CN";

    [JsonPropertyName("match")]
    public PluginMatch? Match { get; set; }

    [JsonPropertyName("resource_lock_key")]
    public string? ResourceLockKey { get; set; }

    [JsonPropertyName("conflicting_processes")]
    public List<string> ConflictingProcesses { get; set; } = [];

    [JsonPropertyName("conflict_policy")]
    public string ConflictPolicy { get; set; } = "warn";

    [JsonPropertyName("capabilities")]
    public List<CapabilityDeclaration> Capabilities { get; set; } = [];

    [JsonPropertyName("control_tabs")]
    public List<ControlTabDeclaration> ControlTabs { get; set; } = [];

    [JsonPropertyName("ui_windows")]
    public List<PluginWindowDeclaration> UiWindows { get; set; } = [];

    [JsonIgnore]
    public string PluginDir { get; set; } = string.Empty;

    [JsonIgnore]
    public Dictionary<string, DeviceProfile> DeviceProfiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public Dictionary<string, Dictionary<string, string>> Translations { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ArchKind GetArchKind() =>
        string.Equals(Arch, "x86", StringComparison.OrdinalIgnoreCase) ? ArchKind.X86 : ArchKind.X64;

    public RunMode GetRunMode() =>
        string.Equals(RunMode, "on_demand", StringComparison.OrdinalIgnoreCase)
            ? Models.RunMode.OnDemand
            : Models.RunMode.Persistent;

    public DeviceProfile? GetDeviceProfile(string? profileId = null)
    {
        if (DeviceProfiles.Count == 0)
        {
            return null;
        }
        if (!string.IsNullOrWhiteSpace(profileId) && DeviceProfiles.TryGetValue(profileId, out var found))
        {
            return found;
        }
        if (!string.IsNullOrWhiteSpace(DefaultDeviceProfile) &&
            DeviceProfiles.TryGetValue(DefaultDeviceProfile, out var def))
        {
            return def;
        }
        return DeviceProfiles.Values
            .OrderByDescending(p => p.MatchPriority)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public IEnumerable<(DeviceProfile? Profile, PluginMatch Match)> IterMatchTargets()
    {
        if (DeviceProfiles.Count > 0)
        {
            foreach (var profile in DeviceProfiles.Values
                .OrderByDescending(p => p.MatchPriority)
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
            {
                yield return (profile, profile.Match);
            }
            yield break;
        }
        if (Match is not null)
        {
            yield return (null, Match);
        }
    }

    public List<CapabilityDeclaration> GetEffectiveCapabilities(string? profileId = null)
    {
        var prof = GetDeviceProfile(profileId);
        return prof is not null && prof.Capabilities.Count > 0 ? prof.Capabilities : Capabilities;
    }

    public List<ControlTabDeclaration> GetEffectiveControlTabs(string? profileId = null)
    {
        var prof = GetDeviceProfile(profileId);
        return prof is not null && prof.ControlTabs.Count > 0 ? prof.ControlTabs : ControlTabs;
    }

    public PluginShmConfig GetEffectiveShm(string? profileId = null)
    {
        var prof = GetDeviceProfile(profileId);
        return prof?.Shm ?? Shm;
    }

    public List<string> GetEffectiveConflictingProcesses(string? profileId = null)
    {
        var prof = GetDeviceProfile(profileId);
        if (prof?.ConflictingProcesses is null || prof.ConflictingProcesses.Count == 0)
        {
            return [.. ConflictingProcesses];
        }
        return ConflictingProcesses.Concat(prof.ConflictingProcesses).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
