using System.Text.Json;
using ATC.Sdk.Models;

namespace ATC.Sdk.Adapters;

public static class ProfileResolver
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Dictionary<string, DeviceProfile> LoadPluginDeviceProfiles(
        string pluginDir,
        string devicesDir = "devices")
    {
        var profiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(Path.GetFullPath(pluginDir), devicesDir);
        if (!Directory.Exists(root))
        {
            return profiles;
        }

        foreach (var file in Directory.GetFiles(root, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f))
        {
            try
            {
                var json = File.ReadAllText(file);
                var profile = JsonSerializer.Deserialize<DeviceProfile>(json, JsonOptions);
                if (profile is null)
                {
                    continue;
                }
                if (string.IsNullOrWhiteSpace(profile.Id))
                {
                    profile.Id = Path.GetFileNameWithoutExtension(file);
                }
                profile.ProfileFile = file;
                profiles[profile.Id] = profile;
            }
            catch
            {
                // Ignore malformed profile file here; PluginCatalog surfaces validation errors cleanly.
            }
        }
        return profiles;
    }

    public static Dictionary<string, Dictionary<string, string>> LoadPluginLocales(
        string pluginDir,
        string localesDir = "locales")
    {
        var locales = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(Path.GetFullPath(pluginDir), localesDir);
        if (!Directory.Exists(root))
        {
            return locales;
        }

        foreach (var file in Directory.GetFiles(root, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f))
        {
            try
            {
                var json = File.ReadAllText(file);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
                if (dict is null)
                {
                    continue;
                }
                var lang = Path.GetFileNameWithoutExtension(file);
                locales[lang] = new Dictionary<string, string>(dict, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                // Keep best-effort locale loading.
            }
        }
        return locales;
    }

    public static DeviceProfile? ResolveDeviceProfile(
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        string? profileId = null,
        int? vid = null,
        int? pid = null,
        int? modelByte = null,
        string? snPrefix = null,
        string? defaultId = null)
    {
        if (profiles.Count == 0)
        {
            return null;
        }

        var ordered = profiles.Values
            .OrderByDescending(p => p.MatchPriority)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (modelByte.HasValue)
        {
            foreach (var prof in ordered)
            {
                if (TryGetParamInt(prof, "model_byte") == modelByte.Value)
                {
                    return prof;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(snPrefix))
        {
            var upper = snPrefix.Trim().ToUpperInvariant();
            foreach (var prof in ordered)
            {
                if (prof.ProfileParams.TryGetValue("sn_prefix", out var snEl) &&
                    snEl.ValueKind == JsonValueKind.String)
                {
                    var expected = snEl.GetString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrEmpty(expected) && upper.StartsWith(expected, StringComparison.Ordinal))
                    {
                        return prof;
                    }
                }
            }
        }

        if (vid.HasValue && pid.HasValue)
        {
            foreach (var prof in ordered)
            {
                if (TryGetParamInt(prof, "wired_pid") == pid.Value)
                {
                    return prof;
                }
                if (prof.Match.UsbHid.Any(r => r.ParseVid() == vid.Value && r.ParsePid() == pid.Value))
                {
                    return prof;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(profileId) && profiles.TryGetValue(profileId, out var direct))
        {
            return direct;
        }

        if (!string.IsNullOrWhiteSpace(defaultId) && profiles.TryGetValue(defaultId, out var fallback))
        {
            return fallback;
        }

        return ordered.FirstOrDefault();
    }

    public static int? TryGetParamInt(DeviceProfile profile, string key)
    {
        if (!profile.ProfileParams.TryGetValue(key, out var el))
        {
            return null;
        }
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var num))
        {
            return num;
        }
        if (el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString()?.Trim();
            if (string.IsNullOrEmpty(str)) return null;
            if (str.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(str[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex))
            {
                return hex;
            }
            if (int.TryParse(str, out var dec))
            {
                return dec;
            }
        }
        return null;
    }

    public static string? TryGetParamString(DeviceProfile profile, string key)
    {
        if (profile.ProfileParams.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }
        return null;
    }
}
