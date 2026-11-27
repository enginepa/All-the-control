using System.Reflection;
using System.Windows;
using ATC.Core;
using ATC.Sdk.Models;

namespace ATC.App.Services;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AtcPluginWindowAttribute(string pluginId, string windowId) : Attribute
{
    public string PluginId { get; } = pluginId;
    public string WindowId { get; } = windowId;
}

public sealed class PluginWindowHostContext
{
    public required AtcEngine Engine { get; init; }
    public required LocalizationService Localization { get; init; }
    public required ThemeManager ThemeManager { get; init; }
    public required string PluginId { get; init; }
    public PluginManifest? Plugin => Engine.Catalog.Plugins.GetValueOrDefault(PluginId);
    public LogicalDevice? TargetDevice { get; set; }
    public required Action<string> NotifyStatus { get; init; }
    public required Action RefreshMainUi { get; init; }

    public string TranslatePlugin(string key, string fallback = "") =>
        Localization.GetPluginText(Plugin, key, fallback);

    public string FormatPlugin(string key, string fallback, params (string Name, object? Value)[] args)
    {
        var text = TranslatePlugin(key, fallback);
        foreach (var (n, v) in args)
        {
            text = text.Replace($"{{{n}}}", v?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
        return text;
    }
}

/// <summary>
/// Discovers native WinUI 3 plugin extension windows via [AtcPluginWindow]
/// and manages single-instance activation per plugin/window ID.
/// </summary>
public static class PluginWindowRegistry
{
    private static readonly Dictionary<(string PluginId, string WindowId), Type> WindowTypes = DiscoverWindowTypes();
    private static readonly Dictionary<(string PluginId, string WindowId), Window> OpenWindows = new();

    private static Dictionary<(string, string), Type> DiscoverWindowTypes()
    {
        var map = new Dictionary<(string, string), Type>();
        foreach (var type in typeof(PluginWindowRegistry).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(Window).IsAssignableFrom(type)) continue;
            var attr = type.GetCustomAttribute<AtcPluginWindowAttribute>();
            if (attr is null) continue;
            map[(attr.PluginId.ToLowerInvariant(), attr.WindowId.ToLowerInvariant())] = type;
        }
        return map;
    }

    public static bool CanOpen(string pluginId, string windowId) =>
        WindowTypes.ContainsKey((pluginId.ToLowerInvariant(), windowId.ToLowerInvariant()));

    public static Window OpenOrActivate(
        string pluginId,
        string windowId,
        PluginWindowHostContext context,
        Window? owner = null)
    {
        var key = (pluginId.ToLowerInvariant(), windowId.ToLowerInvariant());
        if (OpenWindows.TryGetValue(key, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }

        if (!WindowTypes.TryGetValue(key, out var winType))
        {
            throw new KeyNotFoundException($"No native .NET plugin window registered for '{pluginId}/{windowId}'.");
        }

        var win = (Window)(Activator.CreateInstance(winType, context)
            ?? throw new InvalidOperationException($"Failed to instantiate {winType.Name}."));

        if (owner is not null) win.Owner = owner;
        context.ThemeManager.ApplyTheme(context.ThemeManager.ActiveThemeId, win, persist: false);
        OpenWindows[key] = win;
        win.Closed += (_, _) => OpenWindows.Remove(key);
        win.Show();
        win.Activate();
        return win;
    }
}
