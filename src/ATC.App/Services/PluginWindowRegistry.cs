using System.Reflection;
using System.Windows;
using ATC.Core;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;
using ATC.Sdk.Ui;

namespace ATC.App.Services;

public sealed class PluginWindowHostContext : IPluginWindowHostContext
{
    public required AtcEngine Engine { get; init; }
    public required LocalizationService Localization { get; init; }
    public required ThemeManager ThemeManager { get; init; }
    public required string PluginId { get; init; }
    public PluginManifest? Plugin => Engine.Catalog.Plugins.GetValueOrDefault(PluginId);
    public string DataDirectory => Engine.Paths.DataDirectory;
    public string? PluginDir => Plugin?.PluginDir;
    public string CurrentLocale => Localization.CurrentLocale;
    public LogicalDevice? TargetDevice { get; set; }
    public required Action<string> NotifyStatus { get; init; }
    public required Action RefreshMainUi { get; init; }

    public event Action<string>? LocaleChanged
    {
        add => Localization.LocaleChanged += value;
        remove => Localization.LocaleChanged -= value;
    }

    public IReadOnlyList<LogicalDevice> GetDevicesForPlugin(string pluginId) =>
        Engine.Broker.GetAllDevices()
            .Where(d => d.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public void UpdateDeviceConfig(string logicalDeviceId, Dictionary<string, object?> config, bool merge = true) =>
        Engine.Broker.UpdateDeviceConfig(logicalDeviceId, config, merge);

    public Task<Dictionary<string, object?>> SendControlAsync(
        string logicalDeviceId,
        ControlCommand command,
        CancellationToken ct = default) =>
        Engine.Scheduler.SendControlAsync(logicalDeviceId, command, ct);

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

    void IPluginWindowHostContext.NotifyStatus(string message) => NotifyStatus(message);

    void IPluginWindowHostContext.RefreshMainUi() => RefreshMainUi();
}

/// <summary>
/// Discovers WPF-UI plugin extension windows via <see cref="AtcPluginWindowAttribute"/> from
/// external plugin UI assemblies loaded through <see cref="PluginAssemblyLoadContext"/> and
/// manages single-instance activation per plugin/window ID.
/// </summary>
public static class PluginWindowRegistry
{
    private static readonly object SyncRoot = new();
    private static readonly Dictionary<(string PluginId, string WindowId), Type> WindowTypes = DiscoverWindowTypes(typeof(PluginWindowRegistry).Assembly);
    private static readonly Dictionary<(string PluginId, string WindowId), Window> OpenWindows = new();

    private static Dictionary<(string, string), Type> DiscoverWindowTypes(Assembly assembly)
    {
        var map = new Dictionary<(string, string), Type>();
        RegisterAssemblyIntoMap(assembly, map);
        return map;
    }

    private static void RegisterAssemblyIntoMap(Assembly assembly, Dictionary<(string, string), Type> map)
    {
        foreach (var type in AtcPluginRegistry.GetLoadableTypes(assembly))
        {
            if (type.IsAbstract || !typeof(Window).IsAssignableFrom(type)) continue;
            var attr = type.GetCustomAttribute<AtcPluginWindowAttribute>();
            if (attr is null) continue;
            map[(attr.PluginId.ToLowerInvariant(), attr.WindowId.ToLowerInvariant())] = type;
        }
    }

    public static void RegisterAssembly(Assembly assembly)
    {
        lock (SyncRoot)
        {
            RegisterAssemblyIntoMap(assembly, WindowTypes);
        }
    }

    public static void RegisterFromPlugins(IEnumerable<PluginManifest> plugins)
    {
        foreach (var plugin in plugins)
        {
            if (string.IsNullOrWhiteSpace(plugin.PluginDir)) continue;
            foreach (var w in plugin.UiWindows)
            {
                if (string.IsNullOrWhiteSpace(w.Assembly)) continue;
                try
                {
                    var asm = PluginAssemblyLoader.LoadPluginAssembly(plugin.PluginDir, w.Assembly);
                    RegisterAssembly(asm);
                }
                catch
                {
                    // Skip unloadable or unbuilt UI extension assemblies while keeping host operational.
                }
            }
        }
    }

    public static bool CanOpen(string pluginId, string windowId)
    {
        lock (SyncRoot)
        {
            return WindowTypes.ContainsKey((pluginId.ToLowerInvariant(), windowId.ToLowerInvariant()));
        }
    }

    public static Window CreateWindow(string pluginId, string windowId, IPluginWindowHostContext context)
    {
        var key = (pluginId.ToLowerInvariant(), windowId.ToLowerInvariant());
        Type? winType;
        lock (SyncRoot)
        {
            WindowTypes.TryGetValue(key, out winType);
        }

        if (winType is null)
        {
            throw new KeyNotFoundException($"No .NET plugin window registered for '{pluginId}/{windowId}'.");
        }

        return (Window)(Activator.CreateInstance(winType, context)
            ?? throw new InvalidOperationException($"Failed to instantiate {winType.Name}."));
    }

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

        var win = CreateWindow(pluginId, windowId, context);

        if (owner is not null) win.Owner = owner;
        context.ThemeManager.ApplyTheme(context.ThemeManager.ActiveThemeId, win, persist: false);
        OpenWindows[key] = win;
        win.Closed += (_, _) => OpenWindows.Remove(key);
        win.Show();
        win.Activate();
        return win;
    }
}
