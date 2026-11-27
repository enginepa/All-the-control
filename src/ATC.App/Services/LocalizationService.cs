using System.IO;
using System.Text;
using System.Text.Json;
using ATC.App.ViewModels;
using ATC.Core.Storage;
using ATC.Sdk.Models;

namespace ATC.App.Services;

public sealed record LocaleDescriptor(string Code, string DisplayName);

/// <summary>
/// Multi-language i18n engine backed by locales/*.json and per-plugin locales/*.json,
/// supporting live UI indexer binding (<c>{Binding L[key]}</c>) and SQLite persistence.
/// </summary>
public sealed class LocalizationService : ObservableObject
{
    private readonly string _localesDirectory;
    private readonly AtcDatabase? _db;
    private Dictionary<string, string> _fallback = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _active = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentLocale { get; private set; } = "zh_CN";

    public IReadOnlyList<LocaleDescriptor> AvailableLocales { get; } =
    [
        new("zh_CN", "简体中文 (zh_CN)"),
        new("en_US", "English (en_US)"),
    ];

    public event Action<string>? LocaleChanged;

    public LocalizationService(string localesDirectory, AtcDatabase? db = null)
    {
        _localesDirectory = Path.GetFullPath(localesDirectory);
        _db = db;
        _fallback = LoadLocaleFile("zh_CN");
        var initial = GetSavedOrDefaultLocale();
        SetLocale(initial, persist: false);
    }

    public string this[string key] => Get(key);

    public string GetSavedOrDefaultLocale()
    {
        var saved = _db?.GetSetting("ui_locale");
        if (!string.IsNullOrWhiteSpace(saved) &&
            AvailableLocales.Any(l => l.Code.Equals(saved, StringComparison.OrdinalIgnoreCase)))
        {
            return saved;
        }
        return "zh_CN";
    }

    public void SetLocale(string locale, bool persist = true)
    {
        var normalized = AvailableLocales.FirstOrDefault(l => l.Code.Equals(locale, StringComparison.OrdinalIgnoreCase))?.Code ?? "zh_CN";
        CurrentLocale = normalized;
        _active = normalized.Equals("zh_CN", StringComparison.OrdinalIgnoreCase)
            ? _fallback
            : LoadLocaleFile(normalized);

        if (persist)
        {
            _db?.SetSetting("ui_locale", normalized);
        }

        OnPropertyChanged("Item[]");
        OnPropertyChanged(nameof(CurrentLocale));
        LocaleChanged?.Invoke(normalized);
    }

    public string Get(string key)
    {
        if (_active.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val)) return val;
        if (_fallback.TryGetValue(key, out var fb) && !string.IsNullOrEmpty(fb)) return fb;
        return key;
    }

    public string Format(string key, params (string Name, object? Value)[] args)
    {
        var text = Get(key);
        foreach (var (name, value) in args)
        {
            text = text.Replace($"{{{name}}}", value?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
        return text;
    }

    public string GetPluginText(PluginManifest? plugin, string key, string fallback = "")
    {
        if (plugin is not null)
        {
            if (plugin.Translations.TryGetValue(CurrentLocale, out var dict) &&
                dict.TryGetValue(key, out var hit) && !string.IsNullOrWhiteSpace(hit))
            {
                return hit;
            }
            if (plugin.Translations.TryGetValue("zh_CN", out var fbDict) &&
                fbDict.TryGetValue(key, out var fbHit) && !string.IsNullOrWhiteSpace(fbHit))
            {
                return fbHit;
            }
        }
        return string.IsNullOrEmpty(fallback) ? key : fallback;
    }

    private Dictionary<string, string> LoadLocaleFile(string localeCode)
    {
        var path = Path.Combine(_localesDirectory, $"{localeCode}.json");
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(raw);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
