using System.Collections.ObjectModel;

namespace ATC.App.ViewModels;

/// <summary>
/// Dynamic plugin-declared tab on ControlPage (controls / lighting / keymap / account / debug).
/// </summary>
public sealed class ControlTabViewModel : ObservableObject
{
    private string _title;

    public string Id { get; }
    public string Kind { get; }
    public MainViewModel Host { get; }
    public bool ShowRgbMatrix { get; }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public ObservableCollection<ControlItemViewModel> Controls { get; } = [];
    public ObservableCollection<PluginWindowItemViewModel> PluginWindows { get; } = [];

    public bool IsControlsOrLighting =>
        Kind.Equals("controls", StringComparison.OrdinalIgnoreCase) ||
        Kind.Equals("lighting", StringComparison.OrdinalIgnoreCase);

    public bool IsLightingKind => Kind.Equals("lighting", StringComparison.OrdinalIgnoreCase);
    public bool IsKeymapKind => Kind.Equals("keymap", StringComparison.OrdinalIgnoreCase);
    public bool IsAccountKind => Kind.Equals("account", StringComparison.OrdinalIgnoreCase);
    public bool IsDebugKind => Kind.Equals("debug", StringComparison.OrdinalIgnoreCase);

    public bool HasControls => Controls.Count > 0;
    public bool HasNoControls => Controls.Count == 0 && !ShowRgbMatrix;
    public bool HasPluginWindows => PluginWindows.Count > 0;

    public int DirtyControlCount => Controls.Count(c => c.IsDirty);

    public bool HasUnsavedChanges => IsDebugKind
        ? Host.IsRawConfigDirty
        : (IsControlsOrLighting && DirtyControlCount > 0);

    public string UnsavedBannerText => Host.L.CurrentLocale == "en_US"
        ? $"{DirtyControlCount} unsaved change(s) — passive telemetry will not overwrite edited controls until Applied or Refreshed."
        : $"当前有 {DirtyControlCount} 项未保存修改（编辑期间已自动暂停被动遥测覆盖，点击「应用」或「立即刷新」后同步）";

    public ControlTabViewModel(
        string id,
        string title,
        string kind,
        MainViewModel host,
        bool showRgbMatrix = false,
        IEnumerable<ControlItemViewModel>? controls = null,
        IEnumerable<PluginWindowItemViewModel>? pluginWindows = null)
    {
        Id = id;
        _title = title;
        Kind = string.IsNullOrWhiteSpace(kind) ? "controls" : kind.Trim().ToLowerInvariant();
        Host = host;
        ShowRgbMatrix = showRgbMatrix;

        if (controls is not null)
        {
            foreach (var c in controls)
            {
                Controls.Add(c);
            }
        }

        if (pluginWindows is not null)
        {
            foreach (var w in pluginWindows)
            {
                PluginWindows.Add(w);
            }
        }
    }

    public void NotifyDirtyStateChanged()
    {
        OnPropertyChanged(nameof(DirtyControlCount));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(UnsavedBannerText));
    }
}
