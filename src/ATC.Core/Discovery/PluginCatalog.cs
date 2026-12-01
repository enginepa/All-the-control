using System.Text.Json;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

namespace ATC.Core.Discovery;

public sealed class PluginCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public Dictionary<string, PluginManifest> Plugins { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PluginErrors { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public void Scan(string pluginsDirectory)
    {
        Directory.CreateDirectory(pluginsDirectory);
        var loaded = new Dictionary<string, PluginManifest>(StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in Directory.GetDirectories(pluginsDirectory).OrderBy(d => d))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith('.') || folderName.Equals("__pycache__", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var json = File.ReadAllText(manifestPath);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions)
                    ?? throw new InvalidDataException("Empty manifest.json");
                if (string.IsNullOrWhiteSpace(manifest.Id))
                {
                    manifest.Id = folderName;
                }
                manifest.PluginDir = Path.GetFullPath(dir);

                var profiles = ProfileResolver.LoadPluginDeviceProfiles(manifest.PluginDir, manifest.DevicesDir);
                foreach (var kv in profiles)
                {
                    manifest.DeviceProfiles[kv.Key] = kv.Value;
                }

                var locales = ProfileResolver.LoadPluginLocales(manifest.PluginDir, manifest.LocalesDir);
                foreach (var kv in locales)
                {
                    manifest.Translations[kv.Key] = kv.Value;
                }

                var archSub = manifest.GetArchKind() == ArchKind.X86 ? "x86" : "x64";
                foreach (var dll in manifest.Dependencies.NativeDlls)
                {
                    var archPath = Path.Combine(manifest.PluginDir, "native", archSub, dll);
                    var rootPath = Path.Combine(manifest.PluginDir, "native", dll);
                    if (!File.Exists(archPath) && !File.Exists(rootPath))
                    {
                        throw new FileNotFoundException($"Missing declared native DLL '{dll}' under native/.");
                    }
                }

                loaded[manifest.Id] = manifest;
            }
            catch (Exception ex)
            {
                errors[folderName] = ex.Message;
            }
        }

        Plugins = loaded;
        PluginErrors = errors;
    }

    public static List<ControlDescriptor> BuildControlsFromCapabilities(
        IEnumerable<CapabilityDeclaration> capabilities,
        IReadOnlyDictionary<string, string>? translations = null)
    {
        var list = new List<ControlDescriptor>();
        foreach (var cap in capabilities)
        {
            if (string.Equals(cap.Type, "stateful_switch", StringComparison.OrdinalIgnoreCase))
            {
                if (cap.Schema.TryGetValue("switches", out var switchesEl) &&
                    switchesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in switchesEl.EnumerateObject())
                    {
                        var swId = prop.Name;
                        var meta = prop.Value;
                        var label = meta.TryGetProperty("label", out var lblEl) ? lblEl.GetString() ?? swId : swId;
                        if (translations is not null && translations.TryGetValue($"switch.{swId}.label", out var loc))
                        {
                            label = loc;
                        }

                        var vtype = meta.TryGetProperty("value_type", out var vtEl) ? vtEl.GetString() ?? "bool" : "bool";
                        object? val = meta.TryGetProperty("value", out var vEl) ? ConvertJsonElement(vEl) : null;

                        var kind = vtype switch
                        {
                            "bool" => ControlKind.Toggle,
                            "enum" => ControlKind.Select,
                            "int" or "float" => ControlKind.Slider,
                            _ => ControlKind.Button,
                        };

                        List<string>? options = null;
                        if (meta.TryGetProperty("options", out var optsEl) && optsEl.ValueKind == JsonValueKind.Array)
                        {
                            options = optsEl.EnumerateArray().Select(o => o.ToString()).ToList();
                        }

                        double? minV = meta.TryGetProperty("min_value", out var minEl) && minEl.TryGetDouble(out var mn) ? mn : null;
                        double? maxV = meta.TryGetProperty("max_value", out var maxEl) && maxEl.TryGetDouble(out var mx) ? mx : null;
                        double stepV = meta.TryGetProperty("step", out var stepEl) && stepEl.TryGetDouble(out var st) && st > 0
                            ? st
                            : (vtype == "int" ? 1.0 : 0.1);

                        list.Add(new ControlDescriptor
                        {
                            ControlId = swId,
                            Capability = "stateful_switch",
                            Kind = kind,
                            Label = label,
                            Value = val,
                            Options = options,
                            MinValue = minV,
                            MaxValue = maxV,
                            Step = stepV,
                        });
                    }
                }
            }
            else if (string.Equals(cap.Type, "rgb_matrix", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new ControlDescriptor
                {
                    ControlId = cap.Name ?? "rgb_matrix",
                    Capability = "rgb_matrix",
                    Kind = ControlKind.RgbMatrix,
                    Label = cap.Name ?? "RGB 矩阵",
                });
            }
            else if (string.Equals(cap.Type, "keymap", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new ControlDescriptor
                {
                    ControlId = cap.Name ?? "keymap",
                    Capability = "keymap",
                    Kind = ControlKind.Keymap,
                    Label = cap.Name ?? "键位映射",
                });
            }
        }
        return list;
    }

    private static object? ConvertJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when el.TryGetInt64(out var i) => i,
        JsonValueKind.Number when el.TryGetDouble(out var d) => d,
        JsonValueKind.String => el.GetString(),
        _ => el.ToString(),
    };
}
