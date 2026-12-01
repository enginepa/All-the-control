using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using ATC.App.Services;
using ATC.Core;
using ATC.Core.Automation;
using ATC.Core.Gateway;
using ATC.Core.Hosting;
using ATC.Core.Storage;
using ATC.Sdk.Adapters;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.ViewModels;

public sealed record SupportedDeviceEntry(
    string PluginId,
    string PluginName,
    string Arch,
    string RunMode,
    string ProfileId,
    string DeviceName,
    string Description,
    string MatchSummary,
    string SpecsSummary,
    string CapabilitiesSummary,
    List<PluginWindowItemViewModel> PluginWindows,
    bool HasPluginWindows);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    private readonly AtcEngine _engine;
    private readonly ThemeManager _themeManager;
    private bool _disposed;

    private string _currentPageTag = "devices";
    private DeviceCardViewModel? _selectedDevice;
    private HostInstanceSummary? _selectedInstance;
    private bool _isGlobalRefreshing;
    private string _statusMessage;
    private bool _isDarkTheme;
    private string _catalogSearchText = string.Empty;

    private string _gatewayBindAddress;
    private int _gatewayPort;
    private string _gatewayPortText;
    private bool _allowLoopbackWithoutToken;
    private string _wsToken;
    private bool _showTokenPlaintext;
    private string _gatewayErrorMessage = string.Empty;

    private string _newRuleName = string.Empty;
    private string _newRuleDeviceId = string.Empty;
    private string _newRuleMetricKey = "battery_percent";
    private ComparisonOp _newRuleOperator = ComparisonOp.Lte;
    private double _newRuleThreshold = 15;
    private int _newRuleSustained = 10;
    private PowerActionKind _newRulePowerAction = PowerActionKind.Hibernate;
    private int _newRuleCountdownSec = 60;

    // Keymap & Raw Config / Protocol Debug fields
    private bool _supportsKeymap;
    private bool _isLangtuKeyboard;
    private bool _isLangtuWireless24g;
    private bool _isDeveloperMode;
    private bool _isTelemetryDrawerExpanded;
    private ControlTabViewModel? _selectedControlTab;
    private string _rawConfigJson = "{}";
    private string _committedRawConfigJson = "{}";
    private bool _isRawConfigDirty;
    private bool _isLoadingRawConfig;
    private string _rawEndpointsSummary = string.Empty;
    private string _debugCapability = "stateful_switch";
    private string _debugPayloadJson = "{\n  \n}";
    private string _debugResponseJson = string.Empty;
    private string _trayStatusSummary = string.Empty;
    private string _trayWarningMessage = string.Empty;
    private string _selectedDeviceCapabilitySignature = string.Empty;
    private string? _lastBuiltDeviceId;
    private const string AllGroupId = "__all__";
    private DeviceGroupTabViewModel? _selectedDeviceGroup;
    private Dictionary<string, string> _deviceGroupAssignments = new(StringComparer.OrdinalIgnoreCase);
    private CatalogGroupingMode _catalogGroupingMode = CatalogGroupingMode.ByBrand;
    private CatalogGroupViewModel? _selectedCatalogGroup;

    public LocalizationService L { get; }
    public IReadOnlyList<LocaleDescriptor> AvailableLocales => L.AvailableLocales;

    public string SelectedLocale
    {
        get => L.CurrentLocale;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(L.CurrentLocale, value, StringComparison.OrdinalIgnoreCase))
            {
                L.SetLocale(value, persist: true);
            }
        }
    }

    public ObservableCollection<DeviceCardViewModel> Devices { get; } = [];
    public ObservableCollection<DeviceCardViewModel> FilteredDevices { get; } = [];
    public ObservableCollection<DeviceGroupTabViewModel> DeviceGroups { get; } = [];
    public ObservableCollection<ControlItemViewModel> SelectedDeviceControls { get; } = [];
    public ObservableCollection<MetricRowViewModel> SelectedDeviceMetrics { get; } = [];
    public ObservableCollection<PluginWindowItemViewModel> SelectedDevicePluginWindows { get; } = [];
    public ObservableCollection<PluginWindowItemViewModel> HeaderPluginWindows { get; } = [];
    public ObservableCollection<ControlTabViewModel> SelectedDeviceTabs { get; } = [];
    public ObservableCollection<KeymapBindingViewModel> KeymapBindings { get; } = [];
    public ObservableCollection<string> DebugCapabilities { get; } = ["stateful_switch", "rgb_matrix", "keymap", "telemetry"];

    public ObservableCollection<HostInstanceSummary> Instances { get; } = [];
    public ObservableCollection<AutomationRuleViewModel> AutomationRules { get; } = [];
    public ObservableCollection<AutomationExecutionRecord> AutomationLogs { get; } = [];
    public ObservableCollection<string> IgnoredEndpoints { get; } = [];
    public ObservableCollection<SupportedDeviceEntry> SupportedDevices { get; } = [];
    public ObservableCollection<SupportedDeviceEntry> FilteredSupportedDevices { get; } = [];
    public ObservableCollection<CatalogGroupViewModel> CatalogGroups { get; } = [];

    public Array TransportPreferences { get; } = Enum.GetValues(typeof(TransportPreference));
    public Array ComparisonOperators { get; } = Enum.GetValues(typeof(ComparisonOp));
    public Array PowerActions { get; } = Enum.GetValues(typeof(PowerActionKind));

    public string CurrentPageTag { get => _currentPageTag; set => SetField(ref _currentPageTag, value); }

    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => Devices.Count == 0;
    public bool HasVisibleDevices => FilteredDevices.Count > 0;
    public bool IsEmptyCustomGroup => HasDevices && FilteredDevices.Count == 0 && CanManageSelectedGroup;
    public bool CanManageSelectedGroup => SelectedDeviceGroup is { IsAllTab: false };
    public bool HasSelectedDevice => SelectedDevice is not null;
    public bool HasNoSelectedDevice => SelectedDevice is null;
    public bool HasSelectedDevicePluginWindows => SelectedDevicePluginWindows.Count > 0;
    public bool HasHeaderPluginWindows => HeaderPluginWindows.Count > 0;
    public int DirtyControlsCount => SelectedDeviceControls.Count(c => c.IsDirty);
    public bool HasDirtyControls => DirtyControlsCount > 0;
    public string SelectedDeviceMetricsCountText => L.Format("control.drawer_metrics_count_fmt", ("count", SelectedDeviceMetrics.Count));
    public bool IsDeveloperMode
    {
        get => _isDeveloperMode;
        set
        {
            if (SetField(ref _isDeveloperMode, value))
            {
                _engine.Database.SetSetting("developer_mode", value ? "true" : "false");
                OnPropertyChanged(nameof(DeveloperModeButtonAppearance));
                RebuildSelectedDeviceTabs(preserveActiveTab: true);
            }
        }
    }
    public ControlAppearance DeveloperModeButtonAppearance => IsDeveloperMode ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public bool IsTelemetryDrawerExpanded
    {
        get => _isTelemetryDrawerExpanded;
        set
        {
            if (SetField(ref _isTelemetryDrawerExpanded, value))
            {
                OnPropertyChanged(nameof(TelemetryDrawerArrowGlyph));
                OnPropertyChanged(nameof(TelemetryDrawerToggleTooltip));
            }
        }
    }
    public string TelemetryDrawerArrowGlyph => IsTelemetryDrawerExpanded ? ">" : "<";
    public string TelemetryDrawerToggleTooltip => IsTelemetryDrawerExpanded
        ? L["control.drawer_collapse_tip"]
        : L["control.drawer_expand_tip"];

    public ControlTabViewModel? SelectedControlTab
    {
        get => _selectedControlTab;
        set => SetField(ref _selectedControlTab, value);
    }
    public bool HasIgnoredEndpoints => IgnoredEndpoints.Count > 0;
    public bool HasNoIgnoredEndpoints => IgnoredEndpoints.Count == 0;

    public DeviceGroupTabViewModel? SelectedDeviceGroup
    {
        get => _selectedDeviceGroup;
        set
        {
            if (SetField(ref _selectedDeviceGroup, value))
            {
                foreach (var g in DeviceGroups)
                {
                    g.IsSelected = ReferenceEquals(g, value);
                }
                OnPropertyChanged(nameof(CanManageSelectedGroup));
                ApplyDeviceGroupFilter();
            }
        }
    }

    public CatalogGroupingMode CatalogGroupingMode
    {
        get => _catalogGroupingMode;
        set
        {
            if (SetField(ref _catalogGroupingMode, value))
            {
                OnPropertyChanged(nameof(IsCatalogByBrand));
                OnPropertyChanged(nameof(IsCatalogByPlugin));
                OnPropertyChanged(nameof(CatalogBrandModeAppearance));
                OnPropertyChanged(nameof(CatalogPluginModeAppearance));
                ApplyCatalogFilter();
            }
        }
    }

    public bool IsCatalogByBrand => _catalogGroupingMode == CatalogGroupingMode.ByBrand;
    public bool IsCatalogByPlugin => _catalogGroupingMode == CatalogGroupingMode.ByPlugin;
    public ControlAppearance CatalogBrandModeAppearance => IsCatalogByBrand ? ControlAppearance.Primary : ControlAppearance.Secondary;
    public ControlAppearance CatalogPluginModeAppearance => IsCatalogByPlugin ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public CatalogGroupViewModel? SelectedCatalogGroup
    {
        get => _selectedCatalogGroup;
        set
        {
            if (SetField(ref _selectedCatalogGroup, value))
            {
                OnPropertyChanged(nameof(HasSelectedCatalogGroup));
                OnPropertyChanged(nameof(HasNoSelectedCatalogGroup));
            }
        }
    }

    public bool HasSelectedCatalogGroup => SelectedCatalogGroup is not null;
    public bool HasNoSelectedCatalogGroup => SelectedCatalogGroup is null;

    public string InstancesSummaryText
    {
        get
        {
            int running = Instances.Count(i => string.Equals(i.State, "running", StringComparison.OrdinalIgnoreCase));
            return L.Format("instances.summary_fmt", ("total", Instances.Count), ("running", running));
        }
    }

    public bool SupportsKeymap
    {
        get => _supportsKeymap;
        private set
        {
            if (SetField(ref _supportsKeymap, value))
            {
                OnPropertyChanged(nameof(HasNoKeymapSupport));
                ApplyKeymapCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool HasNoKeymapSupport => !SupportsKeymap;

    public bool IsLangtuKeyboard
    {
        get => _isLangtuKeyboard;
        private set
        {
            if (SetField(ref _isLangtuKeyboard, value))
            {
                OnPropertyChanged(nameof(KeymapHintText));
            }
        }
    }

    public bool IsLangtuWireless24g
    {
        get => _isLangtuWireless24g;
        private set => SetField(ref _isLangtuWireless24g, value);
    }

    public string KeymapHintText => IsLangtuKeyboard ? L["keymap.hint_langtu"] : L["keymap.hint_inphic"];

    public string RawConfigJson
    {
        get => _rawConfigJson;
        set
        {
            if (SetField(ref _rawConfigJson, value) && !_isLoadingRawConfig)
            {
                IsRawConfigDirty = !string.Equals(_rawConfigJson, _committedRawConfigJson, StringComparison.Ordinal);
            }
        }
    }

    public bool IsRawConfigDirty
    {
        get => _isRawConfigDirty;
        private set
        {
            if (SetField(ref _isRawConfigDirty, value))
            {
                OnPropertyChanged(nameof(SaveRawConfigButtonAppearance));
                NotifyTabsDirtyState();
            }
        }
    }

    public ControlAppearance SaveRawConfigButtonAppearance => IsRawConfigDirty ? ControlAppearance.Primary : ControlAppearance.Secondary;
    public string RawEndpointsSummary { get => _rawEndpointsSummary; private set => SetField(ref _rawEndpointsSummary, value); }
    public string DebugCapability { get => _debugCapability; set => SetField(ref _debugCapability, value); }
    public string DebugPayloadJson { get => _debugPayloadJson; set => SetField(ref _debugPayloadJson, value); }
    public string DebugResponseJson { get => _debugResponseJson; private set => SetField(ref _debugResponseJson, value); }
    public string TrayStatusSummary { get => _trayStatusSummary; private set => SetField(ref _trayStatusSummary, value); }
    public string TrayWarningMessage
    {
        get => _trayWarningMessage;
        private set
        {
            if (SetField(ref _trayWarningMessage, value))
            {
                OnPropertyChanged(nameof(HasTrayWarning));
            }
        }
    }
    public bool HasTrayWarning => !string.IsNullOrWhiteSpace(_trayWarningMessage);

    public string PluginCountSummary => L.Format(
        "catalog.plugin_count_fmt",
        ("plugins", _engine.Catalog.Plugins.Count),
        ("models", SupportedDevices.Count));

    public string CatalogSearchText
    {
        get => _catalogSearchText;
        set
        {
            if (SetField(ref _catalogSearchText, value))
            {
                ApplyCatalogFilter();
            }
        }
    }

    public DeviceCardViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetField(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(HasSelectedDevice));
                OnPropertyChanged(nameof(HasNoSelectedDevice));
                RebuildSelectedDevicePanels();
            }
        }
    }

    public HostInstanceSummary? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (SetField(ref _selectedInstance, value))
            {
                StartInstanceCommand.RaiseCanExecuteChanged();
                StopInstanceCommand.RaiseCanExecuteChanged();
                RestartInstanceCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsGlobalRefreshing
    {
        get => _isGlobalRefreshing;
        private set
        {
            if (SetField(ref _isGlobalRefreshing, value))
            {
                RefreshAllCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(GlobalRefreshLabel));
            }
        }
    }

    public string GlobalRefreshLabel => IsGlobalRefreshing ? L["devices.refreshing_all"] : L["devices.refresh_all"];
    public string StatusMessage { get => _statusMessage; set => SetField(ref _statusMessage, value); }

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetField(ref _isDarkTheme, value))
            {
                ThemeChangeRequested?.Invoke(value ? ThemeManager.DarkThemeId : ThemeManager.LightThemeId);
            }
        }
    }

    public string GatewayBindAddress { get => _gatewayBindAddress; set => SetField(ref _gatewayBindAddress, value); }
    public int GatewayPort
    {
        get => _gatewayPort;
        set
        {
            if (SetField(ref _gatewayPort, value))
            {
                var asText = value.ToString();
                if (!string.Equals(_gatewayPortText, asText, StringComparison.Ordinal))
                {
                    _gatewayPortText = asText;
                    OnPropertyChanged(nameof(GatewayPortText));
                }
            }
        }
    }
    public string GatewayPortText
    {
        get => _gatewayPortText;
        set
        {
            if (SetField(ref _gatewayPortText, value) && int.TryParse(value?.Trim(), out var parsed))
            {
                if (_gatewayPort != parsed)
                {
                    _gatewayPort = parsed;
                    OnPropertyChanged(nameof(GatewayPort));
                }
            }
        }
    }
    public string GatewayErrorMessage
    {
        get => _gatewayErrorMessage;
        private set
        {
            if (SetField(ref _gatewayErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasGatewayError));
            }
        }
    }
    public bool HasGatewayError => !string.IsNullOrWhiteSpace(_gatewayErrorMessage);
    public bool AllowLoopbackWithoutToken { get => _allowLoopbackWithoutToken; set => SetField(ref _allowLoopbackWithoutToken, value); }
    public string WsToken { get => _wsToken; private set { if (SetField(ref _wsToken, value)) OnPropertyChanged(nameof(DisplayedToken)); } }
    public bool ShowTokenPlaintext { get => _showTokenPlaintext; set { if (SetField(ref _showTokenPlaintext, value)) OnPropertyChanged(nameof(DisplayedToken)); } }
    public string DisplayedToken => ShowTokenPlaintext
        ? WsToken
        : (WsToken.Length > 8 ? $"{WsToken[..4]}••••••••••••••••{WsToken[^4..]}" : "••••••••");
    public string GatewayClientSummary => !_engine.GatewayOptions.Enabled
        ? L["status.gateway_disabled"]
        : L.Format(
            "status.gateway_running_fmt",
            ("port", _engine.Gateway.ActualPort > 0 ? _engine.Gateway.ActualPort : _gatewayPort),
            ("clients", _engine.Gateway.ClientCount));

    public string NewRuleName
    {
        get => _newRuleName;
        set
        {
            if (SetField(ref _newRuleName, value) && IsEditingRule)
            {
                OnPropertyChanged(nameof(AutomationBuilderHeaderTitle));
            }
        }
    }
    public string NewRuleDeviceId
    {
        get => _newRuleDeviceId;
        set
        {
            if (_isRebuildingAutomationOptions) return;
            var normalized = (value ?? string.Empty).Trim();
            if (AutomationTrigger.IsWildcardOrEmptyDevice(normalized))
            {
                normalized = string.Empty;
            }
            if (SetField(ref _newRuleDeviceId, normalized))
            {
                RefreshAutomationTriggerMetrics();
                AddCustomPowerRuleCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public string NewRuleMetricKey { get => _newRuleMetricKey; set => SetField(ref _newRuleMetricKey, value); }
    public ComparisonOp NewRuleOperator { get => _newRuleOperator; set => SetField(ref _newRuleOperator, value); }
    public double NewRuleThreshold { get => _newRuleThreshold; set => SetField(ref _newRuleThreshold, value); }
    public int NewRuleSustained { get => _newRuleSustained; set => SetField(ref _newRuleSustained, value); }
    public PowerActionKind NewRulePowerAction { get => _newRulePowerAction; set => SetField(ref _newRulePowerAction, value); }
    public int NewRuleCountdownSec { get => _newRuleCountdownSec; set => SetField(ref _newRuleCountdownSec, value); }

    public AsyncRelayCommand RefreshAllCommand { get; }
    public AsyncRelayCommand RefreshSelectedDeviceCommand { get; }
    public AsyncRelayCommand ScanHardwareCommand { get; }
    public AsyncRelayCommand ReloadPluginsCommand { get; }
    public AsyncRelayCommand StartInstanceCommand { get; }
    public AsyncRelayCommand StopInstanceCommand { get; }
    public AsyncRelayCommand RestartInstanceCommand { get; }
    public RelayCommand AddCustomPowerRuleCommand { get; }
    public RelayCommand ResetTokenCommand { get; }
    public RelayCommand CopyTokenCommand { get; }
    public AsyncRelayCommand ApplyGatewaySettingsCommand { get; }
    public AsyncRelayCommand UnignoreEndpointCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }
    public RelayCommand ExitAppCommand { get; }
    public RelayCommand RebuildTrayCommand { get; }

    public RelayCommand AddKeymapBindingCommand { get; }
    public RelayCommand ResetKeymapPresetCommand { get; }
    public AsyncRelayCommand ApplyKeymapCommand { get; }
    public RelayCommand ReloadRawConfigCommand { get; }
    public RelayCommand SaveRawConfigCommand { get; }
    public AsyncRelayCommand SendDebugCommand { get; }
    public RelayCommand SetCatalogByBrandCommand { get; }
    public RelayCommand SetCatalogByPluginCommand { get; }
    public RelayCommand OpenInstancesMonitorCommand { get; }
    public RelayCommand BackToSettingsCommand { get; }
    public RelayCommand ToggleTelemetryDrawerCommand { get; }
    public RelayCommand ToggleDeveloperModeCommand { get; }

    public event Action<string>? ThemeChangeRequested;
    public event Action<string>? PageNavigationRequested;

    public MainViewModel(
        AtcEngine engine,
        ThemeManager themeManager,
        LocalizationService? localization = null,
        Action? exitApplication = null,
        Func<string>? rebuildTrayAction = null,
        Func<string>? getTrayStatus = null,
        Func<string>? getTrayWarning = null)
    {
        _engine = engine;
        _themeManager = themeManager;
        L = localization ?? new LocalizationService(engine.Paths.LocalesDirectory, engine.Database);
        _isDarkTheme = themeManager.IsDark;
        _statusMessage = L["app.status_ready"];
        _trayStatusSummary = getTrayStatus?.Invoke() ?? "Tray ready";
        _trayWarningMessage = getTrayWarning?.Invoke() ?? string.Empty;

        _gatewayBindAddress = engine.GatewayOptions.BindAddress;
        _gatewayPort = engine.Gateway.ActualPort > 0 ? engine.Gateway.ActualPort : engine.GatewayOptions.Port;
        _gatewayPortText = _gatewayPort.ToString();
        _allowLoopbackWithoutToken = engine.GatewayOptions.AllowLoopbackWithoutToken;
        _wsToken = engine.GatewayOptions.Token;
        _isDeveloperMode = string.Equals(engine.Database.GetSetting("developer_mode"), "true", StringComparison.OrdinalIgnoreCase);

        void OnAsyncCommandError(Exception ex) => Dispatch(() => StatusMessage = L.Format("status.op_failed", ("err", ex.Message)));

        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync, onException: OnAsyncCommandError);
        RefreshSelectedDeviceCommand = new AsyncRelayCommand(
            () => SelectedDevice is null ? Task.CompletedTask : RefreshSingleAsync(SelectedDevice.LogicalDeviceId),
            () => SelectedDevice is not null && SelectedDevice.IsOnline,
            OnAsyncCommandError);
        ScanHardwareCommand = new AsyncRelayCommand(async () =>
        {
            StatusMessage = L["status.scanning_hw"];
            await _engine.Broker.ScanOnceAsync();
            StatusMessage = L.Format("status.scan_done", ("count", Devices.Count));
        }, onException: OnAsyncCommandError);
        ReloadPluginsCommand = new AsyncRelayCommand(async () =>
        {
            await _engine.ReloadPluginsAsync();
            BuildSupportedCatalog();
            StatusMessage = PluginCountSummary;
        }, onException: OnAsyncCommandError);

        StartInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.StartInstanceAsync(SelectedInstance.InstanceId),
            () => SelectedInstance is not null,
            OnAsyncCommandError);
        StopInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.StopInstanceAsync(SelectedInstance.InstanceId, "ui"),
            () => SelectedInstance is not null,
            OnAsyncCommandError);
        RestartInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.RestartInstanceAsync(SelectedInstance.InstanceId),
            () => SelectedInstance is not null,
            OnAsyncCommandError);

        AddCustomPowerRuleCommand = new RelayCommand(SaveAutomationRule);
        ResetTokenCommand = new RelayCommand(() =>
        {
            WsToken = _engine.ResetGatewayToken();
            StatusMessage = L["status.token_reset"];
        });
        CopyTokenCommand = new RelayCommand(() =>
        {
            try
            {
                System.Windows.Clipboard.SetText(WsToken);
                StatusMessage = L["status.token_copied"];
            }
            catch { }
        });
        ApplyGatewaySettingsCommand = new AsyncRelayCommand(ApplyGatewaySettingsAsync, onException: OnAsyncCommandError);
        UnignoreEndpointCommand = new AsyncRelayCommand(async obj =>
        {
            if (obj is string epKey)
            {
                await _engine.Broker.UnignoreEndpointAsync(epKey);
                SyncIgnoredEndpoints();
            }
        }, onException: OnAsyncCommandError);
        ToggleThemeCommand = new RelayCommand(() => IsDarkTheme = !IsDarkTheme);
        ExitAppCommand = new RelayCommand(
            () => exitApplication?.Invoke(),
            () => exitApplication is not null);
        RebuildTrayCommand = new RelayCommand(
            () =>
            {
                if (rebuildTrayAction is null) return;
                TrayStatusSummary = rebuildTrayAction();
                TrayWarningMessage = getTrayWarning?.Invoke() ?? string.Empty;
                StatusMessage = L.Format("status.tray_diag", ("summary", TrayStatusSummary));
            },
            () => rebuildTrayAction is not null);

        AddKeymapBindingCommand = new RelayCommand(AddKeymapBindingRow);
        ResetKeymapPresetCommand = new RelayCommand(LoadKeymapPresetsForSelected);
        ApplyKeymapCommand = new AsyncRelayCommand(ApplyKeymapAsync, () => SelectedDevice is not null && SupportsKeymap, OnAsyncCommandError);
        ReloadRawConfigCommand = new RelayCommand(() => LoadRawConfigForSelected(force: true));
        SaveRawConfigCommand = new RelayCommand(SaveRawConfigForSelected);
        SendDebugCommand = new AsyncRelayCommand(SendDebugCommandAsync, () => SelectedDevice is not null, OnAsyncCommandError);
        SetCatalogByBrandCommand = new RelayCommand(() => CatalogGroupingMode = CatalogGroupingMode.ByBrand);
        SetCatalogByPluginCommand = new RelayCommand(() => CatalogGroupingMode = CatalogGroupingMode.ByPlugin);
        ToggleTelemetryDrawerCommand = new RelayCommand(() => IsTelemetryDrawerExpanded = !IsTelemetryDrawerExpanded);
        ToggleDeveloperModeCommand = new RelayCommand(() => IsDeveloperMode = !IsDeveloperMode);
        OpenInstancesMonitorCommand = new RelayCommand(() =>
        {
            if (_engine.Scheduler.ListInstances().Count > 0)
            {
                SyncInstances();
            }
            CurrentPageTag = "instances";
            PageNavigationRequested?.Invoke("instances");
        });
        BackToSettingsCommand = new RelayCommand(() =>
        {
            CurrentPageTag = "settings";
            PageNavigationRequested?.Invoke("settings");
        });

        InitializeAutomationAndSettings();
        L.LocaleChanged += OnLocaleChanged;
        _themeManager.ThemeChanged += OnThemeManagerThemeChanged;
        SubscribeEngineEvents();
        SyncAllSnapshots();
    }

    private void OnThemeManagerThemeChanged(string themeId)
    {
        Dispatch(() =>
        {
            bool dark = !string.Equals(themeId, ThemeManager.LightThemeId, StringComparison.OrdinalIgnoreCase);
            if (_isDarkTheme != dark)
            {
                _isDarkTheme = dark;
                OnPropertyChanged(nameof(IsDarkTheme));
            }
        });
    }

    private void OnGatewayClientCountChanged(int _) => Dispatch(() => OnPropertyChanged(nameof(GatewayClientSummary)));

    private void OnGatewayStateChanged() => Dispatch(() => OnPropertyChanged(nameof(GatewayClientSummary)));

    public async Task ApplyGatewaySettingsAsync()
    {
        var rawAddr = (GatewayBindAddress ?? string.Empty).Trim();
        var rawPort = (GatewayPortText ?? string.Empty).Trim();

        if (!int.TryParse(rawPort, out var parsedPort) || parsedPort < 1 || parsedPort > 65535)
        {
            var err = L.Format("status.gateway_port_invalid", ("raw", rawPort));
            GatewayErrorMessage = err;
            StatusMessage = err;
            return;
        }

        if (!WebSocketGateway.TryValidateEndpoint(rawAddr, parsedPort, out _, out var normalizedAddr, out var validationError, allowEphemeralZero: false))
        {
            var err = validationError ?? L["status.gateway_endpoint_invalid"];
            GatewayErrorMessage = err;
            StatusMessage = err;
            return;
        }

        try
        {
            await _engine.UpdateGatewaySettingsAsync(normalizedAddr, parsedPort, AllowLoopbackWithoutToken);
            GatewayBindAddress = normalizedAddr;
            GatewayPort = _engine.Gateway.ActualPort > 0 ? _engine.Gateway.ActualPort : parsedPort;
            GatewayErrorMessage = string.Empty;
            OnPropertyChanged(nameof(GatewayClientSummary));
            StatusMessage = _engine.GatewayOptions.Enabled
                ? L.Format("status.gateway_applied", ("addr", GatewayBindAddress), ("port", _engine.Gateway.ActualPort))
                : L["status.gateway_saved_disabled"];
        }
        catch (Exception ex)
        {
            GatewayErrorMessage = ex.Message;
            StatusMessage = L.Format("status.gateway_apply_failed", ("err", ex.Message));
            OnPropertyChanged(nameof(GatewayClientSummary));
        }
    }

    private void OnLocaleChanged(string _)
    {
        Dispatch(() =>
        {
            OnPropertyChanged(nameof(SelectedLocale));
            OnPropertyChanged(nameof(GlobalRefreshLabel));
            OnPropertyChanged(nameof(PluginCountSummary));
            OnPropertyChanged(nameof(KeymapHintText));
            OnPropertyChanged(nameof(InstancesSummaryText));
            OnPropertyChanged(nameof(TelemetryDrawerToggleTooltip));
            OnPropertyChanged(nameof(SelectedDeviceMetricsCountText));
            OnPropertyChanged(nameof(GatewayClientSummary));
            foreach (var card in Devices)
            {
                card.NotifyLocaleChanged();
            }
            RefreshLocalizedSettingsOptions();
            RefreshAutomationLocalizedOptions();
            RefreshAutomationDeviceOptions();
            if (!IsEditingRule &&
                (string.IsNullOrWhiteSpace(_newRuleName) ||
                 string.Equals(_newRuleName, _lastDefaultRuleName, StringComparison.Ordinal)))
            {
                _lastDefaultRuleName = L["automation.default_rule_name"];
                NewRuleName = _lastDefaultRuleName;
            }
            SyncDeviceGroups();
            BuildSupportedCatalog();
            SyncAutomationRules();
            RebuildSelectedDevicePanels();
        });
    }

    public PluginWindowHostContext CreatePluginWindowContext(string pluginId, LogicalDevice? targetDev = null) => new()
    {
        Engine = _engine,
        Localization = L,
        ThemeManager = _themeManager,
        PluginId = pluginId,
        TargetDevice = targetDev ?? (SelectedDevice?.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase) == true ? SelectedDevice.Model : null),
        NotifyStatus = msg => Dispatch(() => StatusMessage = msg),
        RefreshMainUi = () => Dispatch(() =>
        {
            RebuildSelectedDevicePanels();
            OnPropertyChanged(nameof(GatewayClientSummary));
        }),
    };

    public void OpenPluginWindow(string pluginId, string windowId, LogicalDevice? targetDev = null)
    {
        try
        {
            var owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                        ?? System.Windows.Application.Current?.MainWindow;
            PluginWindowRegistry.OpenOrActivate(pluginId, windowId, CreatePluginWindowContext(pluginId, targetDev), owner);
        }
        catch (Exception ex)
        {
            StatusMessage = L.Format("status.plugin_window_failed", ("err", ex.Message));
        }
    }

    private void SubscribeEngineEvents()
    {
        _engine.DeviceUpdated += OnDeviceUpdated;
        _engine.DeviceRemoved += OnDeviceRemoved;
        _engine.InstanceChanged += OnInstanceChanged;
        _engine.AutomationExecuted += OnAutomationExecuted;
        _engine.Gateway.ClientCountChanged += OnGatewayClientCountChanged;
        _engine.Gateway.StateChanged += OnGatewayStateChanged;
    }

    private void OnDeviceUpdated(LogicalDevice dev)
    {
        Dispatch(() =>
        {
            var existing = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(dev.LogicalDeviceId, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                var card = CreateCardVm(dev);
                ApplyGroupBadgeToCard(card);
                Devices.Add(card);
                OnPropertyChanged(nameof(HasDevices));
                OnPropertyChanged(nameof(HasNoDevices));
            }
            else
            {
                existing.UpdateModel(dev);
                ApplyGroupBadgeToCard(existing);
            }
            ApplyDeviceGroupFilter();

            if (SelectedDevice is null && Devices.Count > 0)
            {
                SelectedDevice = Devices[0];
            }
            else if (SelectedDevice is not null &&
                     SelectedDevice.LogicalDeviceId.Equals(dev.LogicalDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                var expectedControlIds = GetDisplayableControls(dev).Select(c => c.ControlId).ToList();
                bool controlsNeedRebuild =
                    (SelectedDeviceControls.Count == 0 && expectedControlIds.Count > 0) ||
                    SelectedDeviceControls.Count != expectedControlIds.Count ||
                    !SelectedDeviceControls.Select(c => c.ControlId).SequenceEqual(expectedControlIds, StringComparer.OrdinalIgnoreCase);

                var expectedCapSig = BuildCapabilitySignature(dev);
                bool capabilitiesChanged = !string.Equals(_selectedDeviceCapabilitySignature, expectedCapSig, StringComparison.OrdinalIgnoreCase);

                if (controlsNeedRebuild || capabilitiesChanged)
                {
                    RebuildSelectedDevicePanels();
                }
                else
                {
                    IsLangtuWireless24g = IsLangtuKeyboard && SelectedDevice.Model.ActiveTransport != TransportKind.Wired;
                    UpdateSelectedDeviceMetrics();
                    SyncSelectedDeviceControlsFromTelemetry(force: false);
                    LoadRawConfigForSelected(force: false);
                    RefreshSelectedDeviceCommand.RaiseCanExecuteChanged();
                }
            }
            SyncIgnoredEndpoints();
            RefreshAutomationDeviceOptions();
        });
    }

    private void OnDeviceRemoved(string devId)
    {
        Dispatch(() =>
        {
            var existing = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(devId, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                Devices.Remove(existing);
                OnPropertyChanged(nameof(HasDevices));
                OnPropertyChanged(nameof(HasNoDevices));
                if (SelectedDevice == existing)
                {
                    SelectedDevice = Devices.FirstOrDefault();
                }
            }
            ApplyDeviceGroupFilter();
            SyncIgnoredEndpoints();
            RefreshAutomationDeviceOptions();
        });
    }

    private void OnInstanceChanged(HostInstanceSummary _) => Dispatch(SyncInstances);

    private void OnAutomationExecuted(AutomationExecutionRecord rec)
    {
        Dispatch(() =>
        {
            AutomationLogs.Insert(0, rec);
            while (AutomationLogs.Count > 50)
            {
                AutomationLogs.RemoveAt(AutomationLogs.Count - 1);
            }
            StatusMessage = L.Format("status.automation_triggered", ("name", rec.RuleName));
        });
    }

    public void SyncAllSnapshots()
    {
        PluginWindowRegistry.RegisterFromPlugins(_engine.Catalog.Plugins.Values);
        Devices.Clear();
        foreach (var dev in _engine.Broker.GetAllDevices())
        {
            Devices.Add(CreateCardVm(dev));
        }
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        SelectedDevice ??= Devices.FirstOrDefault();

        SyncDeviceGroups();
        BuildSupportedCatalog();
        SyncInstances();
        RefreshAutomationDeviceOptions();
        SyncAutomationRules();
        SyncIgnoredEndpoints();

        AutomationLogs.Clear();
        foreach (var log in _engine.Database.GetRecentAutomationLogs(40))
        {
            AutomationLogs.Add(log);
        }
        OnPropertyChanged(nameof(GatewayClientSummary));
    }

    public void BuildSupportedCatalog()
    {
        PluginWindowRegistry.RegisterFromPlugins(_engine.Catalog.Plugins.Values);
        SupportedDevices.Clear();
        foreach (var plugin in _engine.Catalog.Plugins.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            var winItems = plugin.UiWindows
                .Where(w => PluginWindowRegistry.CanOpen(plugin.Id, w.Id))
                .Select(w =>
                {
                    var title = L.GetPluginText(plugin, $"window.{w.Id}.title", w.Title);
                    var desc = L.GetPluginText(plugin, $"window.{w.Id}.description", w.Description);
                    return new PluginWindowItemViewModel(
                        plugin.Id,
                        w.Id,
                        title,
                        desc,
                        new RelayCommand(() => OpenPluginWindow(plugin.Id, w.Id)));
                })
                .ToList();

            if (plugin.DeviceProfiles.Count == 0)
            {
                SupportedDevices.Add(new SupportedDeviceEntry(
                    plugin.Id,
                    L.GetPluginText(plugin, "plugin.name", plugin.Name),
                    plugin.Arch.ToUpperInvariant(),
                    plugin.RunMode,
                    plugin.DefaultDeviceProfile ?? plugin.Id,
                    L.GetPluginText(plugin, "plugin.name", plugin.Name),
                    L.GetPluginText(plugin, "plugin.description", plugin.Description),
                    FormatMatchSummary(plugin.Match),
                    L["catalog.standard_plugin_profile"],
                    string.Join(" · ", plugin.Capabilities.Select(c => LocalizeCapabilityName(plugin, c)).Distinct()),
                    winItems,
                    winItems.Count > 0));
                continue;
            }

            foreach (var prof in plugin.DeviceProfiles.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
            {
                var caps = plugin.GetEffectiveCapabilities(prof.Id)
                    .Select(c => LocalizeCapabilityName(plugin, c))
                    .Distinct();
                var localizedName = L.GetPluginText(plugin, $"device.{prof.Id}.name", prof.Name);
                var localizedDesc = L.GetPluginText(plugin, $"device.{prof.Id}.description", prof.Description);
                SupportedDevices.Add(new SupportedDeviceEntry(
                    plugin.Id,
                    L.GetPluginText(plugin, "plugin.name", plugin.Name),
                    plugin.Arch.ToUpperInvariant(),
                    plugin.RunMode,
                    prof.Id,
                    localizedName,
                    localizedDesc,
                    FormatMatchSummary(prof.Match, prof.ProfileParams),
                    FormatSpecsSummary(prof.ProfileParams, plugin.GetEffectiveCapabilities(prof.Id)),
                    string.Join(" · ", caps),
                    winItems,
                    winItems.Count > 0));
            }
        }

        OnPropertyChanged(nameof(PluginCountSummary));
        ApplyCatalogFilter();
    }

    public void SyncDeviceGroups()
    {
        var prevSelectedId = SelectedDeviceGroup?.Id ?? AllGroupId;
        var records = _engine.Database.LoadDeviceGroups();
        _deviceGroupAssignments = _engine.Database.LoadDeviceGroupAssignments();

        DeviceGroups.Clear();
        var allTab = new DeviceGroupTabViewModel(AllGroupId, L["devices.group_all"], isAllTab: true, g => SelectedDeviceGroup = g);
        DeviceGroups.Add(allTab);

        foreach (var rec in records)
        {
            DeviceGroups.Add(new DeviceGroupTabViewModel(rec.Id, rec.Name, isAllTab: false, g => SelectedDeviceGroup = g));
        }

        foreach (var card in Devices)
        {
            ApplyGroupBadgeToCard(card);
        }

        var nextSelected = DeviceGroups.FirstOrDefault(g => g.Id.Equals(prevSelectedId, StringComparison.OrdinalIgnoreCase)) ?? allTab;
        _selectedDeviceGroup = nextSelected;
        foreach (var g in DeviceGroups)
        {
            g.IsSelected = ReferenceEquals(g, nextSelected);
        }
        OnPropertyChanged(nameof(SelectedDeviceGroup));
        OnPropertyChanged(nameof(CanManageSelectedGroup));
        ApplyDeviceGroupFilter();
    }

    private void ApplyGroupBadgeToCard(DeviceCardViewModel card)
    {
        if (_deviceGroupAssignments.TryGetValue(card.LogicalDeviceId, out var gid) &&
            DeviceGroups.FirstOrDefault(g => !g.IsAllTab && g.Id.Equals(gid, StringComparison.OrdinalIgnoreCase)) is { } grp)
        {
            card.SetGroupInfo(grp.Id, grp.Name);
        }
        else
        {
            card.SetGroupInfo(null, null);
        }
    }

    public void ApplyDeviceGroupFilter()
    {
        foreach (var g in DeviceGroups)
        {
            g.DeviceCount = g.IsAllTab
                ? Devices.Count
                : Devices.Count(d => string.Equals(d.GroupId, g.Id, StringComparison.OrdinalIgnoreCase));
        }

        var activeGroup = SelectedDeviceGroup ?? DeviceGroups.FirstOrDefault();
        FilteredDevices.Clear();
        foreach (var card in Devices)
        {
            if (activeGroup is null || activeGroup.IsAllTab ||
                string.Equals(card.GroupId, activeGroup.Id, StringComparison.OrdinalIgnoreCase))
            {
                FilteredDevices.Add(card);
            }
        }

        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(HasVisibleDevices));
        OnPropertyChanged(nameof(IsEmptyCustomGroup));
    }

    public DeviceGroupTabViewModel? CreateDeviceGroup(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        var existing = DeviceGroups.FirstOrDefault(g => !g.IsAllTab && g.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedDeviceGroup = existing;
            return existing;
        }

        var rec = new DeviceGroupRecord
        {
            Id = "grp_" + Guid.NewGuid().ToString("N")[..8],
            Name = trimmed,
            SortOrder = DeviceGroups.Count,
        };
        _engine.Database.UpsertDeviceGroup(rec);
        SyncDeviceGroups();
        var created = DeviceGroups.FirstOrDefault(g => g.Id == rec.Id);
        if (created is not null) SelectedDeviceGroup = created;
        StatusMessage = L.Format("status.group_created", ("name", trimmed));
        return created;
    }

    public bool RenameDeviceGroup(string groupId, string newName)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(trimmed)) return false;

        var tab = DeviceGroups.FirstOrDefault(g => !g.IsAllTab && g.Id.Equals(groupId, StringComparison.OrdinalIgnoreCase));
        if (tab is null) return false;

        var idx = DeviceGroups.IndexOf(tab);
        _engine.Database.UpsertDeviceGroup(new DeviceGroupRecord
        {
            Id = tab.Id,
            Name = trimmed,
            SortOrder = Math.Max(0, idx),
        });
        SyncDeviceGroups();
        StatusMessage = L.Format("status.group_renamed", ("name", trimmed));
        return true;
    }

    public bool DeleteDeviceGroup(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId) || groupId == AllGroupId) return false;
        var tab = DeviceGroups.FirstOrDefault(g => !g.IsAllTab && g.Id.Equals(groupId, StringComparison.OrdinalIgnoreCase));
        if (tab is null) return false;

        _engine.Database.DeleteDeviceGroup(tab.Id);
        if (SelectedDeviceGroup?.Id == tab.Id)
        {
            _selectedDeviceGroup = DeviceGroups.FirstOrDefault();
        }
        SyncDeviceGroups();
        StatusMessage = L.Format("status.group_deleted", ("name", tab.Name));
        return true;
    }

    public void AssignDeviceToGroup(string logicalDeviceId, string? groupId)
    {
        var normalizedGid = string.IsNullOrWhiteSpace(groupId) || groupId == AllGroupId ? null : groupId;
        _engine.Database.SetDeviceGroup(logicalDeviceId, normalizedGid);
        if (normalizedGid is null)
        {
            _deviceGroupAssignments.Remove(logicalDeviceId);
        }
        else
        {
            _deviceGroupAssignments[logicalDeviceId] = normalizedGid;
        }

        if (Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(logicalDeviceId, StringComparison.OrdinalIgnoreCase)) is { } card)
        {
            ApplyGroupBadgeToCard(card);
        }
        ApplyDeviceGroupFilter();
        var groupLabel = normalizedGid is null
            ? L["devices.menu_group_none"]
            : (DeviceGroups.FirstOrDefault(g => g.Id == normalizedGid)?.Name ?? normalizedGid);
        StatusMessage = L.Format("status.group_updated", ("name", groupLabel));
    }

    public IReadOnlyList<DeviceCardViewModel> GetMergeCandidatesFor(DeviceCardViewModel source) =>
        Devices.Where(d =>
            !d.LogicalDeviceId.Equals(source.LogicalDeviceId, StringComparison.OrdinalIgnoreCase) &&
            d.PluginId.Equals(source.PluginId, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public async Task MergeDevicesAsync(string sourceLogicalId, string targetLogicalId)
    {
        var merged = await _engine.Broker.MergeLogicalDevicesAsync(sourceLogicalId, targetLogicalId);
        if (merged is not null)
        {
            SyncDeviceGroups();
            StatusMessage = L.Format("status.device_merged", ("name", merged.DisplayName), ("count", merged.Endpoints.Count));
        }
    }

    public async Task SplitDeviceAsync(string logicalDeviceId, string? endpointKey = null)
    {
        var splitList = await _engine.Broker.SplitLogicalDeviceAsync(logicalDeviceId, endpointKey);
        if (splitList.Count > 0)
        {
            SyncDeviceGroups();
            StatusMessage = L.Format("status.device_split", ("count", splitList.Count));
        }
    }

    private void ApplyCatalogFilter()
    {
        FilteredSupportedDevices.Clear();
        var q = CatalogSearchText.Trim();
        foreach (var item in SupportedDevices)
        {
            if (string.IsNullOrEmpty(q) ||
                item.DeviceName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.ProfileId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.PluginId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.PluginName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.MatchSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.SpecsSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Arch.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                ResolveBrandDisplayName(item.PluginId, item.PluginName).Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredSupportedDevices.Add(item);
            }
        }

        RebuildCatalogMasterDetail();
    }

    private void RebuildCatalogMasterDetail()
    {
        var prevKey = SelectedCatalogGroup?.Key;
        CatalogGroups.Clear();

        var modelsByPlugin = FilteredSupportedDevices
            .GroupBy(m => m.PluginId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var sections = new List<(string BrandKey, string BrandTitle, CatalogPluginSectionViewModel Section)>();
        foreach (var kv in modelsByPlugin.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var models = kv.Value;
            _engine.Catalog.Plugins.TryGetValue(kv.Key, out var plugin);
            var first = models[0];
            var pluginName = plugin is not null ? L.GetPluginText(plugin, "plugin.name", plugin.Name) : first.PluginName;
            var pluginDesc = plugin is not null ? L.GetPluginText(plugin, "plugin.description", plugin.Description) : string.Empty;
            var pluginWindows = first.PluginWindows;
            var version = plugin?.Version ?? "1.0.0";

            var section = new CatalogPluginSectionViewModel(
                kv.Key,
                pluginName,
                version,
                first.Arch,
                first.RunMode,
                pluginDesc,
                pluginWindows,
                pluginWindows.Count > 0,
                models);

            var brandKey = ResolveBrandKey(kv.Key);
            var brandTitle = ResolveBrandDisplayName(kv.Key, pluginName);
            sections.Add((brandKey, brandTitle, section));
        }

        if (_catalogGroupingMode == CatalogGroupingMode.ByBrand)
        {
            foreach (var grp in sections
                .GroupBy(s => s.BrandKey, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.First().BrandTitle, StringComparer.OrdinalIgnoreCase))
            {
                var pluginSections = grp.Select(x => x.Section).ToList();
                int modelCount = pluginSections.Sum(p => p.Models.Count);
                var archSet = string.Join(" / ", pluginSections.Select(p => p.Arch).Distinct(StringComparer.OrdinalIgnoreCase));
                string subtitle = L.Format("catalog.group_subtitle_fmt", ("plugins", pluginSections.Count), ("arch", archSet));
                string detailSummary = L.Format("catalog.detail_summary_fmt", ("plugins", pluginSections.Count), ("models", modelCount));
                CatalogGroups.Add(new CatalogGroupViewModel(
                    $"brand:{grp.Key}",
                    grp.First().BrandTitle,
                    subtitle,
                    $"{modelCount}",
                    modelCount,
                    pluginSections.Count,
                    pluginSections,
                    detailSummary));
            }
        }
        else
        {
            foreach (var item in sections.OrderBy(s => s.Section.PluginId, StringComparer.OrdinalIgnoreCase))
            {
                var s = item.Section;
                string detailSummary = L.Format("catalog.detail_summary_fmt", ("plugins", 1), ("models", s.Models.Count));
                CatalogGroups.Add(new CatalogGroupViewModel(
                    $"plugin:{s.PluginId}",
                    s.PluginName,
                    $"{s.PluginId} · {s.Arch}",
                    $"{s.Models.Count}",
                    s.Models.Count,
                    1,
                    [s],
                    detailSummary));
            }
        }

        SelectedCatalogGroup = CatalogGroups.FirstOrDefault(g => string.Equals(g.Key, prevKey, StringComparison.OrdinalIgnoreCase))
                               ?? CatalogGroups.FirstOrDefault();
    }

    private static string ResolveBrandKey(string pluginId)
    {
        var dot = pluginId.IndexOf('.');
        return (dot > 0 ? pluginId[..dot] : pluginId).Trim().ToLowerInvariant();
    }

    private string ResolveBrandDisplayName(string pluginId, string pluginName)
    {
        var key = ResolveBrandKey(pluginId);
        return key switch
        {
            "ecoflow" => L["catalog.brand_ecoflow"],
            "inphic" => L["catalog.brand_inphic"],
            "langtu" => L["catalog.brand_langtu"],
            _ => !string.IsNullOrWhiteSpace(pluginName)
                ? pluginName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]
                : char.ToUpperInvariant(key[0]) + key[1..],
        };
    }

    private string FormatMatchSummary(PluginMatch? match, Dictionary<string, JsonElement>? pparams = null)
    {
        var parts = new List<string>();
        if (match?.UsbHid is { Count: > 0 } hids)
        {
            var vids = hids.Select(h => $"{h.Vid}:{h.Pid}{(string.IsNullOrEmpty(h.TransportHint) ? "" : $"({h.TransportHint})")}").Distinct();
            parts.Add("USB HID: " + string.Join(", ", vids));
        }
        else if (pparams is not null && pparams.TryGetValue("vid", out var vEl))
        {
            var wp = pparams.TryGetValue("wired_pid", out var wpEl) ? wpEl.ToString() : "";
            parts.Add($"USB VID={vEl} {wp}");
        }

        if (match?.Ble is { Count: > 0 } bles)
        {
            var mfg = bles.Where(b => b.ManufacturerId.HasValue).Select(b => $"Mfg={b.ManufacturerId}").Distinct().ToList();
            parts.Add(mfg.Count > 0 ? $"BLE ({string.Join(", ", mfg)})" : "BLE GATT");
        }
        return parts.Count > 0 ? string.Join(" | ", parts) : L["catalog.protocol_match"];
    }

    private static string FormatSpecsSummary(Dictionary<string, JsonElement> pparams, List<CapabilityDeclaration> caps)
    {
        var list = new List<string>();
        if (pparams.TryGetValue("model_code", out var mc)) list.Add($"Model: {mc}");
        if (pparams.TryGetValue("ac_charge_max_w", out var acW)) list.Add($"AC Max: {acW}W");
        if (pparams.TryGetValue("max_dpi", out var dpi)) list.Add($"Max DPI: {dpi}");
        if (pparams.TryGetValue("model_byte", out var mb)) list.Add($"Byte: {mb}");
        if (pparams.TryGetValue("layout", out var layout)) list.Add($"Layout: {layout}");
        if (caps.FirstOrDefault(c => c.Type.Equals("rgb_matrix", StringComparison.OrdinalIgnoreCase)) is { } rgbCap &&
            rgbCap.Schema.TryGetValue("rows", out var rowsEl) && rgbCap.Schema.TryGetValue("cols", out var colsEl))
        {
            list.Add($"Matrix: {rowsEl}x{colsEl}");
        }
        return list.Count > 0 ? string.Join(" · ", list) : "Standard Driver";
    }

    private DeviceCardViewModel CreateCardVm(LogicalDevice dev) => new(
        dev,
        RefreshSingleAsync,
        id => _engine.Broker.DisconnectDeviceAsync(id),
        id => _engine.Broker.ReconnectDeviceAsync(id),
        (id, ignore) => _engine.Broker.DeleteDeviceAsync(id, ignore),
        (id, pref) => _engine.Broker.SetPreferredTransportAsync(id, pref),
        card =>
        {
            SelectedDevice = card;
            CurrentPageTag = "control";
            PageNavigationRequested?.Invoke("control");
        },
        L,
        pid => _engine.Catalog.Plugins.TryGetValue(pid, out var pl) ? pl : null);

    private string LocalizeCapabilityName(PluginManifest? plugin, CapabilityDeclaration cap)
    {
        if (!string.IsNullOrWhiteSpace(cap.Name))
        {
            var byName = L.GetPluginText(plugin, $"capability.{cap.Name}", string.Empty);
            if (!string.IsNullOrWhiteSpace(byName) && !string.Equals(byName, $"capability.{cap.Name}", StringComparison.Ordinal))
            {
                return byName;
            }
        }
        return L.GetPluginText(plugin, $"capability.{cap.Type}", string.IsNullOrWhiteSpace(cap.Name) ? cap.Type : cap.Name);
    }

    private List<ControlSelectOption>? BuildLocalizedSelectOptions(PluginManifest? plugin, string controlId, List<string>? rawOptions)
    {
        if (rawOptions is null || rawOptions.Count == 0) return null;
        return rawOptions.Select(opt =>
        {
            var bySwitch = L.GetPluginText(plugin, $"switch.{controlId}.options.{opt}", string.Empty);
            if (!string.IsNullOrWhiteSpace(bySwitch) && !string.Equals(bySwitch, $"switch.{controlId}.options.{opt}", StringComparison.Ordinal))
            {
                return new ControlSelectOption(opt, bySwitch);
            }
            var byOpt = L.GetPluginText(plugin, $"option.{opt}", opt);
            return new ControlSelectOption(opt, byOpt);
        }).ToList();
    }

    private string LocalizeTelemetryValue(PluginManifest? plugin, string key, string rawVal)
    {
        if (string.IsNullOrWhiteSpace(rawVal)) return rawVal;
        if (key.Equals("transport", StringComparison.OrdinalIgnoreCase))
        {
            var tk = rawVal.Trim().ToLowerInvariant() switch
            {
                "wired" => "transport.wired",
                "usb_hid" or "usbhid" => "transport.usb_hid",
                "dongle_24g" or "dongle24g" or "2.4g" => "transport.dongle_24g",
                "bluetooth_hid" or "bluetoothhid" => "transport.bluetooth_hid",
                "ble" => "transport.ble",
                _ => string.Empty,
            };
            if (!string.IsNullOrEmpty(tk)) return L[tk];
        }
        if (bool.TryParse(rawVal, out var b))
        {
            return b ? L["control.toggle_on"] : L["control.toggle_off"];
        }
        if (plugin is not null)
        {
            var swKey = $"switch.{key}.options.{rawVal}";
            var bySwitch = L.GetPluginText(plugin, swKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(bySwitch) && !string.Equals(bySwitch, swKey, StringComparison.Ordinal))
            {
                return bySwitch;
            }
            var optKey = $"option.{rawVal}";
            var byOpt = L.GetPluginText(plugin, optKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(byOpt) && !string.Equals(byOpt, optKey, StringComparison.Ordinal))
            {
                return byOpt;
            }
        }
        return rawVal;
    }

    private void SyncInstances()
    {
        var prevId = SelectedInstance?.InstanceId;
        Instances.Clear();
        foreach (var inst in _engine.Scheduler.ListInstances())
        {
            Instances.Add(inst);
        }
        SelectedInstance = Instances.FirstOrDefault(i => i.InstanceId == prevId) ?? Instances.FirstOrDefault();
        OnPropertyChanged(nameof(InstancesSummaryText));
    }

    public void SyncAutomationRules()
    {
        AutomationRules.Clear();
        foreach (var r in _engine.Automation.GetRules())
        {
            AutomationRules.Add(new AutomationRuleViewModel(
                r,
                rule =>
                {
                    if (AutomationEngine.IsLegacyWildcardRule(rule))
                    {
                        rule.Enabled = false;
                        StatusMessage = L["status.rule_legacy_wildcard_blocked"];
                        BeginEditAutomationRule(rule);
                        return;
                    }
                    _engine.Automation.SaveRule(rule);
                },
                ruleId =>
                {
                    if (string.Equals(EditingRuleId, ruleId, StringComparison.OrdinalIgnoreCase))
                    {
                        EditingRuleId = null;
                    }
                    _engine.Automation.DeleteRule(ruleId);
                    SyncAutomationRules();
                },
                ruleId => _engine.Automation.TriggerRuleManuallyAsync(ruleId),
                BeginEditAutomationRule,
                FormatAutomationRuleSummary));
        }
    }

    private void SyncIgnoredEndpoints()
    {
        IgnoredEndpoints.Clear();
        foreach (var ep in _engine.Broker.GetIgnoredEndpoints())
        {
            IgnoredEndpoints.Add(ep);
        }
        OnPropertyChanged(nameof(HasIgnoredEndpoints));
        OnPropertyChanged(nameof(HasNoIgnoredEndpoints));
    }

    private void RebuildSelectedDevicePanels()
    {
        bool sameDevice = SelectedDevice is not null &&
                          string.Equals(_lastBuiltDeviceId, SelectedDevice.LogicalDeviceId, StringComparison.OrdinalIgnoreCase);

        SelectedDeviceControls.Clear();
        SelectedDevicePluginWindows.Clear();
        HeaderPluginWindows.Clear();
        SelectedDeviceTabs.Clear();
        KeymapBindings.Clear();
        if (!sameDevice)
        {
            SelectedDeviceMetrics.Clear();
        }

        RefreshSelectedDeviceCommand.RaiseCanExecuteChanged();
        SendDebugCommand.RaiseCanExecuteChanged();

        if (SelectedDevice is null)
        {
            _lastBuiltDeviceId = null;
            SupportsKeymap = false;
            IsLangtuKeyboard = false;
            IsLangtuWireless24g = false;
            _isLoadingRawConfig = true;
            try
            {
                _committedRawConfigJson = "{}";
                RawConfigJson = "{}";
                IsRawConfigDirty = false;
            }
            finally
            {
                _isLoadingRawConfig = false;
            }
            RawEndpointsSummary = string.Empty;
            _selectedDeviceCapabilitySignature = string.Empty;
            SelectedControlTab = null;
            OnPropertyChanged(nameof(HasSelectedDevicePluginWindows));
            OnPropertyChanged(nameof(HasHeaderPluginWindows));
            OnPropertyChanged(nameof(SelectedDeviceMetricsCountText));
            NotifyDirtyControlsChanged();
            return;
        }

        var dev = SelectedDevice.Model;
        _lastBuiltDeviceId = dev.LogicalDeviceId;
        _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);
        _selectedDeviceCapabilitySignature = BuildCapabilitySignature(dev);

        // Plugin Extension Windows for selected device
        if (plugin is not null)
        {
            foreach (var w in plugin.UiWindows)
            {
                if (!PluginWindowRegistry.CanOpen(plugin.Id, w.Id)) continue;
                var title = L.GetPluginText(plugin, $"window.{w.Id}.title", w.Title);
                var desc = L.GetPluginText(plugin, $"window.{w.Id}.description", w.Description);
                SelectedDevicePluginWindows.Add(new PluginWindowItemViewModel(
                    plugin.Id, w.Id, title, desc, new RelayCommand(() => OpenPluginWindow(plugin.Id, w.Id, dev))));
            }
        }
        OnPropertyChanged(nameof(HasSelectedDevicePluginWindows));

        // Localized controls
        foreach (var ctrl in GetDisplayableControls(dev))
        {
            var localizedLabel = L.GetPluginText(plugin, $"switch.{ctrl.ControlId}.label", ctrl.Label);
            var localizedCtrl = new ControlDescriptor
            {
                ControlId = ctrl.ControlId,
                Capability = ctrl.Capability,
                Kind = ctrl.Kind,
                Label = localizedLabel,
                Value = ctrl.Value,
                Options = ctrl.Options,
                MinValue = ctrl.MinValue,
                MaxValue = ctrl.MaxValue,
                Step = ctrl.Step,
            };
            dev.Config.TryGetValue(ctrl.ControlId, out var cfgVal);
            var liveVal = ResolveControlValueFromTelemetry(dev, ctrl.ControlId);
            var selectOpts = BuildLocalizedSelectOptions(plugin, ctrl.ControlId, ctrl.Options);
            SelectedDeviceControls.Add(new ControlItemViewModel(
                localizedCtrl,
                liveVal ?? cfgVal,
                ApplyControlAsync,
                _ => NotifyDirtyControlsChanged(),
                selectOpts));
        }

        // Keymap / Macro state (restore saved dev.Config["keymap_bindings"] first, fallback to plugin presets)
        SupportsKeymap = dev.Capabilities.Any(c => c.Type.Equals("keymap", StringComparison.OrdinalIgnoreCase));
        IsLangtuKeyboard = dev.PluginId.Equals("langtu.l1", StringComparison.OrdinalIgnoreCase);
        IsLangtuWireless24g = IsLangtuKeyboard && dev.ActiveTransport != TransportKind.Wired;
        if (SupportsKeymap)
        {
            LoadKeymapBindingsForSelected();
        }

        // Build plugin-declared tabs (+ optional Developer Mode debug tab)
        RebuildSelectedDeviceTabs(preserveActiveTab: sameDevice);

        // Raw Config + Endpoints + In-place Metrics
        LoadRawConfigForSelected(force: true);
        UpdateSelectedDeviceMetrics();
        NotifyDirtyControlsChanged();
    }

    private void RebuildSelectedDeviceTabs(bool preserveActiveTab)
    {
        var prevTabId = preserveActiveTab ? SelectedControlTab?.Id : null;
        SelectedDeviceTabs.Clear();
        HeaderPluginWindows.Clear();

        if (SelectedDevice is null)
        {
            SelectedControlTab = null;
            OnPropertyChanged(nameof(HasHeaderPluginWindows));
            return;
        }

        var dev = SelectedDevice.Model;
        _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);

        var declared = plugin?.GetEffectiveControlTabs(dev.DeviceProfileId);
        List<ControlTabDeclaration> tabSpecs = declared is { Count: > 0 }
            ? declared
            : BuildFallbackControlTabs(dev, SelectedDevicePluginWindows);

        var controlsById = SelectedDeviceControls.ToDictionary(c => c.ControlId, c => c, StringComparer.OrdinalIgnoreCase);
        var explicitlyClaimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in tabSpecs)
        {
            if (spec.DeveloperOnly && !IsDeveloperMode) continue;
            foreach (var cid in spec.ControlIds)
            {
                explicitlyClaimed.Add(cid);
            }
        }

        var assignedControls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hostedWindowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasDebugTab = false;

        foreach (var spec in tabSpecs)
        {
            if (spec.DeveloperOnly && !IsDeveloperMode) continue;

            var kind = string.IsNullOrWhiteSpace(spec.Kind) ? "controls" : spec.Kind.Trim().ToLowerInvariant();
            if (kind == "keymap" && !SupportsKeymap) continue;
            if (kind == "debug")
            {
                if (!IsDeveloperMode) continue;
                hasDebugTab = true;
            }

            var tabControls = new List<ControlItemViewModel>();
            if (kind is "controls" or "lighting")
            {
                foreach (var cid in spec.ControlIds)
                {
                    if (controlsById.TryGetValue(cid, out var item) && assignedControls.Add(item.ControlId))
                    {
                        tabControls.Add(item);
                    }
                }
                if (spec.IncludeUnassignedControls)
                {
                    foreach (var item in SelectedDeviceControls)
                    {
                        if (!explicitlyClaimed.Contains(item.ControlId) && assignedControls.Add(item.ControlId))
                        {
                            tabControls.Add(item);
                        }
                    }
                }
            }

            var tabWindows = new List<PluginWindowItemViewModel>();
            if (kind == "account")
            {
                IEnumerable<PluginWindowItemViewModel> matched = spec.WindowIds.Count > 0
                    ? SelectedDevicePluginWindows.Where(w => spec.WindowIds.Contains(w.WindowId, StringComparer.OrdinalIgnoreCase))
                    : SelectedDevicePluginWindows;
                foreach (var w in matched)
                {
                    tabWindows.Add(w);
                    hostedWindowIds.Add(w.WindowId);
                }
                if (tabWindows.Count == 0 && SelectedDevicePluginWindows.Count == 0)
                {
                    // Still allow account tab if declared explicitly with no window assembly loaded, or skip if empty?
                    // Keeping it only when windows exist or plugin explicitly declared account tab for auth info.
                }
            }

            bool showRgb = spec.IncludeRgbMatrix && SelectedDevice.SupportsRgbMatrix;
            var fallbackTitle = string.IsNullOrWhiteSpace(spec.Title) ? spec.Id : spec.Title;
            var title = plugin is not null
                ? L.GetPluginText(plugin, $"tab.{spec.Id}.title", fallbackTitle)
                : fallbackTitle;

            SelectedDeviceTabs.Add(new ControlTabViewModel(
                spec.Id,
                title,
                kind,
                this,
                showRgbMatrix: showRgb,
                controls: tabControls,
                pluginWindows: tabWindows));
        }

        // Ensure no control is ever orphaned if a plugin declared partial control_ids without include_unassigned_controls
        var unassigned = SelectedDeviceControls.Where(c => !assignedControls.Contains(c.ControlId)).ToList();
        if (unassigned.Count > 0)
        {
            var target = SelectedDeviceTabs.FirstOrDefault(t => t.IsControlsOrLighting);
            if (target is not null)
            {
                foreach (var item in unassigned)
                {
                    target.Controls.Add(item);
                }
            }
            else
            {
                SelectedDeviceTabs.Insert(0, new ControlTabViewModel(
                    "basic",
                    L["control.tab_basic_params"],
                    "controls",
                    this,
                    controls: unassigned));
            }
        }

        // Remaining plugin windows not already hosted inside an Account tab remain in the top header
        foreach (var w in SelectedDevicePluginWindows)
        {
            if (!hostedWindowIds.Contains(w.WindowId))
            {
                HeaderPluginWindows.Add(w);
            }
        }
        OnPropertyChanged(nameof(HasHeaderPluginWindows));

        // Append Raw Config & Protocol Debugger tab ONLY when Developer Mode is enabled
        if (IsDeveloperMode && !hasDebugTab)
        {
            SelectedDeviceTabs.Add(new ControlTabViewModel(
                "debug",
                L["control.tab_debug"],
                "debug",
                this));
        }

        SelectedControlTab = (!string.IsNullOrWhiteSpace(prevTabId)
            ? SelectedDeviceTabs.FirstOrDefault(t => t.Id.Equals(prevTabId, StringComparison.OrdinalIgnoreCase))
            : null) ?? SelectedDeviceTabs.FirstOrDefault();

        NotifyTabsDirtyState();
    }

    private List<ControlTabDeclaration> BuildFallbackControlTabs(
        LogicalDevice dev,
        IReadOnlyCollection<PluginWindowItemViewModel> pluginWindows)
    {
        var list = new List<ControlTabDeclaration>
        {
            new()
            {
                Id = "basic",
                Title = L["control.tab_basic_params"],
                Kind = "controls",
                IncludeUnassignedControls = true,
            },
        };

        if (dev.Capabilities.Any(c => c.Type.Equals("keymap", StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new ControlTabDeclaration
            {
                Id = "keymap",
                Title = L["control.tab_keymap"],
                Kind = "keymap",
            });
        }

        if (dev.Capabilities.Any(c => c.Type.Equals("rgb_matrix", StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new ControlTabDeclaration
            {
                Id = "lighting",
                Title = L["control.tab_lighting"],
                Kind = "lighting",
                IncludeRgbMatrix = true,
            });
        }

        if (pluginWindows.Count > 0)
        {
            list.Add(new ControlTabDeclaration
            {
                Id = "account",
                Title = L["control.plugin_windows"],
                Kind = "account",
                WindowIds = pluginWindows.Select(w => w.WindowId).ToList(),
            });
        }

        return list;
    }

    private void NotifyDirtyControlsChanged()
    {
        OnPropertyChanged(nameof(DirtyControlsCount));
        OnPropertyChanged(nameof(HasDirtyControls));
        NotifyTabsDirtyState();
    }

    private void NotifyTabsDirtyState()
    {
        foreach (var tab in SelectedDeviceTabs)
        {
            tab.NotifyDirtyStateChanged();
        }
    }

    private void ForceClearDirtyAndSyncSelected()
    {
        if (SelectedDevice is null) return;
        SyncSelectedDeviceControlsFromTelemetry(force: true);
        LoadRawConfigForSelected(force: true);
        UpdateSelectedDeviceMetrics();
        NotifyDirtyControlsChanged();
    }

    private static IEnumerable<ControlDescriptor> GetDisplayableControls(LogicalDevice dev) =>
        dev.Controls.Where(c => c.Kind is ControlKind.Toggle or ControlKind.Slider or ControlKind.Select or ControlKind.Button);

    private static string BuildCapabilitySignature(LogicalDevice dev) =>
        string.Join("|", dev.Capabilities.Select(c => c.Type).OrderBy(t => t, StringComparer.OrdinalIgnoreCase));

    private static readonly IReadOnlyDictionary<string, string> ControlToMetricMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ac_output"] = "ac_out_open",
            ["dc_12v_output"] = "dc_out_open",
            ["usb_output"] = "usb_switch",
            ["xboost_enabled"] = "xboost_en",
            ["beep_enabled"] = "en_beep",
            ["bypass_output_disable"] = "bypass_out_disable",
            ["ac_charge_watts"] = "ac_in_chg_pow_max",
            ["max_charge_soc"] = "max_charge_soc",
            ["min_discharge_soc"] = "min_discharge_soc",
            ["lcd_brightness"] = "lcd_light",
            ["screen_off_time_sec"] = "screen_off_time",
            ["ac_standby_time_min"] = "ac_standby_time",
            ["dc_standby_time_min"] = "dc_standby_time",
            ["device_standby_time_min"] = "dev_standby_time",
            ["active_dpi_stage"] = "active_dpi_stage",
            ["polling_rate_hz"] = "polling_rate_hz",
            ["light_mode"] = "light_mode",
            ["brightness"] = "brightness",
            ["speed"] = "speed",
        };

    private static object? ResolveControlValueFromTelemetry(LogicalDevice dev, string controlId)
    {
        if (dev.LastTelemetry is not { Metrics.Count: > 0 } tel) return null;
        if (tel.Metrics.TryGetValue(controlId, out var direct)) return direct.Value;
        if (ControlToMetricMap.TryGetValue(controlId, out var metricKey) &&
            tel.Metrics.TryGetValue(metricKey, out var mapped))
        {
            return mapped.Value;
        }
        return null;
    }

    private void SyncSelectedDeviceControlsFromTelemetry(bool force = false)
    {
        if (SelectedDevice is null) return;
        var dev = SelectedDevice.Model;
        foreach (var ctrl in SelectedDeviceControls)
        {
            var liveVal = ResolveControlValueFromTelemetry(dev, ctrl.ControlId);
            if (liveVal is not null)
            {
                ctrl.SyncFromHardware(liveVal, force: force);
            }
            else if (force)
            {
                dev.Config.TryGetValue(ctrl.ControlId, out var cfgVal);
                ctrl.SyncFromHardware(cfgVal ?? ctrl.Descriptor.Value, force: true);
            }
        }
        if (force)
        {
            NotifyDirtyControlsChanged();
        }
    }

    private void UpdateSelectedDeviceMetrics()
    {
        if (SelectedDevice?.Model.LastTelemetry is not { } tel)
        {
            if (SelectedDeviceMetrics.Count > 0)
            {
                SelectedDeviceMetrics.Clear();
            }
            OnPropertyChanged(nameof(SelectedDeviceMetricsCountText));
            return;
        }

        var dev = SelectedDevice.Model;
        _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);
        var descMap = tel.Descriptors.ToDictionary(d => d.Key, d => d, StringComparer.OrdinalIgnoreCase);
        var ordered = tel.Metrics.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList();

        var incomingKeys = new HashSet<string>(ordered.Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
        for (int i = SelectedDeviceMetrics.Count - 1; i >= 0; i--)
        {
            if (!incomingKeys.Contains(SelectedDeviceMetrics[i].Key))
            {
                SelectedDeviceMetrics.RemoveAt(i);
            }
        }

        var existingByKey = new Dictionary<string, MetricRowViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in SelectedDeviceMetrics)
        {
            existingByKey[row.Key] = row;
        }

        for (int targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            var kv = ordered[targetIndex];
            descMap.TryGetValue(kv.Key, out var desc);
            var fallback = string.IsNullOrWhiteSpace(desc?.DisplayName) ? kv.Key : desc.DisplayName;
            var localizedName = L.GetPluginText(plugin, $"metric.{kv.Key}", fallback);
            var valStr = LocalizeTelemetryValue(plugin, kv.Key, kv.Value.AsString());
            var unitStr = kv.Value.Unit ?? desc?.Unit ?? string.Empty;
            var updatedStr = kv.Value.UpdatedAtUtc.LocalDateTime.ToString("HH:mm:ss");

            if (existingByKey.TryGetValue(kv.Key, out var existingRow))
            {
                existingRow.Update(localizedName, valStr, unitStr, updatedStr);
                int currentIndex = SelectedDeviceMetrics.IndexOf(existingRow);
                if (currentIndex >= 0 && currentIndex != targetIndex)
                {
                    SelectedDeviceMetrics.Move(currentIndex, targetIndex);
                }
            }
            else
            {
                var newRow = new MetricRowViewModel
                {
                    Key = kv.Key,
                    DisplayName = localizedName,
                    Value = valStr,
                    Unit = unitStr,
                    UpdatedText = updatedStr,
                };
                SelectedDeviceMetrics.Insert(targetIndex, newRow);
                existingByKey[kv.Key] = newRow;
            }
        }

        OnPropertyChanged(nameof(SelectedDeviceMetricsCountText));
    }

    private void LoadKeymapBindingsForSelected()
    {
        if (SelectedDevice is null) return;
        KeymapBindings.Clear();
        var (keys, actions, _) = KeymapBindingViewModel.GetPresetsForPlugin(SelectedDevice.PluginId);
        if (SelectedDevice.Model.Config.TryGetValue("keymap_bindings", out var savedRaw) &&
            KeymapBindingViewModel.TryDeserializeBindings(savedRaw, keys, actions, row => KeymapBindings.Remove(row), out var restored) &&
            restored.Count > 0)
        {
            foreach (var row in restored)
            {
                KeymapBindings.Add(row);
            }
            return;
        }

        LoadKeymapPresetsForSelected();
    }

    private void LoadKeymapPresetsForSelected()
    {
        if (SelectedDevice is null) return;
        KeymapBindings.Clear();
        var (keys, actions, presets) = KeymapBindingViewModel.GetPresetsForPlugin(SelectedDevice.PluginId);
        foreach (var (k, act, val) in presets)
        {
            KeymapBindings.Add(new KeymapBindingViewModel(
                k, act, val, keys, actions, row => KeymapBindings.Remove(row),
                macroStepsText: act == "macro" ? "A:20, B:30, Enter:20" : null));
        }
    }

    private void AddKeymapBindingRow()
    {
        if (SelectedDevice is null) return;
        var (keys, actions, _) = KeymapBindingViewModel.GetPresetsForPlugin(SelectedDevice.PluginId);
        KeymapBindings.Add(new KeymapBindingViewModel(
            keys.FirstOrDefault() ?? "F1",
            actions.FirstOrDefault() ?? "keycode",
            IsLangtuKeyboard ? "F2" : "left_click",
            keys,
            actions,
            row => KeymapBindings.Remove(row)));
    }

    private async Task ApplyKeymapAsync()
    {
        if (SelectedDevice is null) return;
        try
        {
            var devId = SelectedDevice.LogicalDeviceId;
            var serializedBindings = KeymapBindingViewModel.SerializeBindings(KeymapBindings);
            var payload = KeymapBindingViewModel.BuildKeymapCommandPayload(KeymapBindings);
            var res = await _engine.Scheduler.SendControlAsync(devId, new ControlCommand
            {
                Capability = "keymap",
                ControlId = "keymap",
                Payload = payload,
            });
            DebugResponseJson = JsonSerializer.Serialize(res, PrettyJson);

            bool ok = !res.TryGetValue("ok", out var okVal) ||
                      !AdapterValueHelpers.TryGetBool(okVal, out var okBool) ||
                      okBool;
            bool cached = res.TryGetValue("cached", out var cachedVal) &&
                          AdapterValueHelpers.TryGetBool(cachedVal, out var cachedBool) &&
                          cachedBool;

            if (ok || cached)
            {
                var patch = new Dictionary<string, object?> { ["keymap_bindings"] = serializedBindings };
                _engine.Broker.UpdateDeviceConfig(devId, patch, merge: true);
                SelectedDevice.Model.Config["keymap_bindings"] = serializedBindings;
                LoadRawConfigForSelected(force: false);
            }

            StatusMessage = ok
                ? L.Format("status.keymap_applied", ("count", KeymapBindings.Count))
                : cached
                    ? L.Format("status.keymap_cached", ("count", KeymapBindings.Count))
                    : L.Format("status.keymap_not_ok", ("resp", DebugResponseJson));
        }
        catch (Exception ex)
        {
            StatusMessage = L.Format("status.keymap_failed", ("err", ex.Message));
        }
    }

    private void LoadRawConfigForSelected(bool force = false)
    {
        if (SelectedDevice is null) return;
        var dev = SelectedDevice.Model;
        RawEndpointsSummary = string.Join(
            Environment.NewLine,
            dev.Endpoints.Select(e =>
                $"[{e.State}] {e.Transport} | Key={e.EndpointKey} | VID={e.Vid ?? "-"} PID={e.Pid ?? "-"} BLE={e.BleAddress ?? "-"}"));

        if (IsRawConfigDirty && !force)
        {
            return;
        }

        var serialized = JsonSerializer.Serialize(dev.Config, PrettyJson);
        _isLoadingRawConfig = true;
        try
        {
            _committedRawConfigJson = serialized;
            RawConfigJson = serialized;
            IsRawConfigDirty = false;
        }
        finally
        {
            _isLoadingRawConfig = false;
        }
    }

    private void SaveRawConfigForSelected()
    {
        if (SelectedDevice is null) return;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(RawConfigJson) ? "{}" : RawConfigJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                StatusMessage = L["status.raw_cfg_must_obj"];
                return;
            }
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                dict[prop.Name] = AdapterValueHelpers.ConvertJsonElement(prop.Value);
            }
            _engine.Broker.UpdateDeviceConfig(SelectedDevice.LogicalDeviceId, dict, merge: false);
            SelectedDevice.Model.Config = new Dictionary<string, object?>(dict, StringComparer.OrdinalIgnoreCase);
            IsRawConfigDirty = false;
            RebuildSelectedDevicePanels();
            StatusMessage = L["status.raw_cfg_saved"];
        }
        catch (Exception ex)
        {
            StatusMessage = L.Format("status.raw_cfg_failed", ("err", ex.Message));
        }
    }

    private async Task SendDebugCommandAsync()
    {
        if (SelectedDevice is null) return;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(DebugPayloadJson) ? "{}" : DebugPayloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                StatusMessage = L["status.debug_payload_must_obj"];
                return;
            }
            var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                payload[prop.Name] = AdapterValueHelpers.ConvertJsonElement(prop.Value);
            }

            var res = await _engine.Scheduler.SendControlAsync(SelectedDevice.LogicalDeviceId, new ControlCommand
            {
                Capability = DebugCapability.Trim(),
                ControlId = "debug",
                Payload = payload,
            });
            DebugResponseJson = JsonSerializer.Serialize(res, PrettyJson);
            StatusMessage = L.Format("status.debug_sent_ok", ("cap", DebugCapability));
        }
        catch (Exception ex)
        {
            DebugResponseJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, PrettyJson);
            StatusMessage = L.Format("status.debug_sent_failed", ("err", ex.Message));
        }
    }

    private async void ApplyControlAsync(ControlItemViewModel item) =>
        await ApplyControlItemAsync(item);

    public async Task ApplyControlItemAsync(ControlItemViewModel item)
    {
        if (SelectedDevice is null) return;
        try
        {
            var payload = new Dictionary<string, object?> { [item.ControlId] = item.Value };
            var devId = SelectedDevice.LogicalDeviceId;
            await _engine.Scheduler.SendControlAsync(devId, new ControlCommand
            {
                Capability = item.Capability,
                ControlId = item.ControlId,
                Payload = payload,
            });
            _engine.Broker.UpdateDeviceConfig(devId, payload, merge: true);
            item.MarkClean();
            NotifyDirtyControlsChanged();
            StatusMessage = L.Format("status.control_applied", ("label", item.Label), ("val", item.Value));
            _ = Task.Run(async () =>
            {
                await Task.Delay(400).ConfigureAwait(false);
                await _engine.RefreshDeviceAsync(devId).ConfigureAwait(false);
            });
        }
        catch (Exception ex)
        {
            StatusMessage = L.Format("status.control_failed", ("err", ex.Message));
        }
    }

    public async Task PushRgbFrameAsync(int width, int height, ColorFormat fmt, byte[] bytes)
    {
        if (SelectedDevice is null) return;
        try
        {
            var seq = await _engine.Scheduler.PushFrameAsync(SelectedDevice.LogicalDeviceId, bytes, width, height, fmt);
            StatusMessage = L.Format("status.shm_pushed", ("seq", seq), ("bytes", bytes.Length));
        }
        catch (Exception ex)
        {
            StatusMessage = L.Format("status.shm_failed", ("err", ex.Message));
        }
    }

    private async Task RefreshSingleAsync(string logicalDeviceId)
    {
        StatusMessage = L.Format("status.refreshing_single", ("id", logicalDeviceId));
        var res = await _engine.RefreshDeviceAsync(logicalDeviceId);
        if (SelectedDevice is not null &&
            SelectedDevice.LogicalDeviceId.Equals(logicalDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            Dispatch(ForceClearDirtyAndSyncSelected);
        }
        StatusMessage = res.Success
            ? L.Format("status.refreshed_single", ("id", logicalDeviceId), ("ms", res.DurationMs))
            : L.Format("status.refresh_failed", ("id", logicalDeviceId), ("err", res.Error));
    }

    private async Task RefreshAllAsync()
    {
        IsGlobalRefreshing = true;
        StatusMessage = L["status.refreshing_all"];
        try
        {
            var list = await _engine.RefreshAllDevicesAsync();
            if (SelectedDevice is not null)
            {
                Dispatch(ForceClearDirtyAndSyncSelected);
            }
            var okCount = list.Count(r => r.Success);
            StatusMessage = L.Format("status.refreshed_all", ("ok", okCount), ("total", list.Count));
        }
        finally
        {
            IsGlobalRefreshing = false;
        }
    }

    private static void Dispatch(Action action)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null || disp.HasShutdownStarted || disp.HasShutdownFinished || !disp.Thread.IsAlive || disp.CheckAccess()) action();
        else disp.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        L.LocaleChanged -= OnLocaleChanged;
        _themeManager.ThemeChanged -= OnThemeManagerThemeChanged;
        _engine.DeviceUpdated -= OnDeviceUpdated;
        _engine.DeviceRemoved -= OnDeviceRemoved;
        _engine.InstanceChanged -= OnInstanceChanged;
        _engine.AutomationExecuted -= OnAutomationExecuted;
        _engine.Gateway.ClientCountChanged -= OnGatewayClientCountChanged;
        _engine.Gateway.StateChanged -= OnGatewayStateChanged;
        Devices.Clear();
        FilteredDevices.Clear();
        DeviceGroups.Clear();
        SelectedDeviceControls.Clear();
        SelectedDeviceMetrics.Clear();
        SelectedDevicePluginWindows.Clear();
        KeymapBindings.Clear();
        Instances.Clear();
        AutomationRules.Clear();
        AutomationLogs.Clear();
        IgnoredEndpoints.Clear();
        SupportedDevices.Clear();
        FilteredSupportedDevices.Clear();
        CatalogGroups.Clear();
    }
}
