using Wpf.Ui.Controls;

namespace ATC.App.ViewModels;

public enum CatalogGroupingMode
{
    ByBrand,
    ByPlugin,
}

public sealed class DeviceGroupTabViewModel : ObservableObject
{
    private string _name;
    private int _deviceCount;
    private bool _isSelected;

    public string Id { get; }
    public bool IsAllTab { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                OnPropertyChanged(nameof(DisplayLabel));
            }
        }
    }

    public int DeviceCount
    {
        get => _deviceCount;
        set
        {
            if (SetField(ref _deviceCount, value))
            {
                OnPropertyChanged(nameof(DisplayLabel));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetField(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(ButtonAppearance));
            }
        }
    }

    public string DisplayLabel => $"{Name} ({DeviceCount})";
    public ControlAppearance ButtonAppearance => IsSelected ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public RelayCommand SelectCommand { get; }

    public DeviceGroupTabViewModel(string id, string name, bool isAllTab, Action<DeviceGroupTabViewModel> onSelect)
    {
        Id = id;
        _name = name;
        IsAllTab = isAllTab;
        SelectCommand = new RelayCommand(() => onSelect(this));
    }
}

public sealed record CatalogPluginSectionViewModel(
    string PluginId,
    string PluginName,
    string Version,
    string Arch,
    string RunMode,
    string Description,
    List<PluginWindowItemViewModel> PluginWindows,
    bool HasPluginWindows,
    List<SupportedDeviceEntry> Models)
{
    public string MetaLine => $"{PluginId} · v{Version} · {Arch} · {RunMode}";
    public string ModelCountBadge => $"{Models.Count}";
}

public sealed record CatalogGroupViewModel(
    string Key,
    string Title,
    string Subtitle,
    string BadgeText,
    int TotalModelCount,
    int PluginCount,
    List<CatalogPluginSectionViewModel> Plugins)
{
    public string DetailSummary => $"{PluginCount} 个插件 · {TotalModelCount} 款支持型号";
}
