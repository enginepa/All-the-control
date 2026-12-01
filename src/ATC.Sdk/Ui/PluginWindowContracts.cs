using ATC.Sdk.Models;

namespace ATC.Sdk.Ui;

/// <summary>
/// Marks a WPF Window class inside an external UI plugin assembly for automatic discovery by PluginWindowRegistry.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AtcPluginWindowAttribute(string pluginId, string windowId) : Attribute
{
    public string PluginId { get; } = pluginId;
    public string WindowId { get; } = windowId;
}

/// <summary>
/// Host context abstraction provided by the desktop console to dynamically loaded plugin extension windows.
/// </summary>
public interface IPluginWindowHostContext
{
    string PluginId { get; }
    string DataDirectory { get; }
    string? PluginDir { get; }
    string CurrentLocale { get; }
    LogicalDevice? TargetDevice { get; set; }

    event Action<string>? LocaleChanged;

    IReadOnlyList<LogicalDevice> GetDevicesForPlugin(string pluginId);
    void UpdateDeviceConfig(string logicalDeviceId, Dictionary<string, object?> config, bool merge = true);
    Task<Dictionary<string, object?>> SendControlAsync(
        string logicalDeviceId,
        ControlCommand command,
        CancellationToken ct = default);

    string TranslatePlugin(string key, string fallback = "");
    string FormatPlugin(string key, string fallback, params (string Name, object? Value)[] args);
    void NotifyStatus(string message);
    void RefreshMainUi();
}
