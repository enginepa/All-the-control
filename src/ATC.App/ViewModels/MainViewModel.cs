using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using ATC.App.Services;
using ATC.Core;
using ATC.Core.Automation;
using ATC.Core.Hosting;
using ATC.Sdk.Adapters;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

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

public sealed class MainViewModel : ObservableObject, IDisposable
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
    private bool _allowLoopbackWithoutToken;
    private string _wsToken;
    private bool _showTokenPlaintext;

    private string _newRuleName = "自定义电量联动规则";
    private string _newRuleDeviceId = "*";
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
    private string _rawConfigJson = "{}";
    private string _rawEndpointsSummary = string.Empty;
    private string _debugCapability = "stateful_switch";
    private string _debugPayloadJson = "{\n  \n}";
    private string _debugResponseJson = string.Empty;
    private string _trayStatusSummary = string.Empty;
    private string _trayWarningMessage = string.Empty;
    private string _selectedDeviceCapabilitySignature = string.Empty;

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
    public ObservableCollection<ControlItemViewModel> SelectedDeviceControls { get; } = [];
    public ObservableCollection<MetricRowViewModel> SelectedDeviceMetrics { get; } = [];
    public ObservableCollection<PluginWindowItemViewModel> SelectedDevicePluginWindows { get; } = [];
    public ObservableCollection<KeymapBindingViewModel> KeymapBindings { get; } = [];
    public ObservableCollection<string> DebugCapabilities { get; } = ["stateful_switch", "rgb_matrix", "keymap", "telemetry"];

    public ObservableCollection<HostInstanceSummary> Instances { get; } = [];
    public ObservableCollection<AutomationRuleViewModel> AutomationRules { get; } = [];
    public ObservableCollection<AutomationExecutionRecord> AutomationLogs { get; } = [];
    public ObservableCollection<string> IgnoredEndpoints { get; } = [];
    public ObservableCollection<SupportedDeviceEntry> SupportedDevices { get; } = [];
    public ObservableCollection<SupportedDeviceEntry> FilteredSupportedDevices { get; } = [];

    public Array TransportPreferences { get; } = Enum.GetValues(typeof(TransportPreference));
    public Array ComparisonOperators { get; } = Enum.GetValues(typeof(ComparisonOp));
    public Array PowerActions { get; } = Enum.GetValues(typeof(PowerActionKind));

    public string CurrentPageTag { get => _currentPageTag; set => SetField(ref _currentPageTag, value); }

    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => Devices.Count == 0;
    public bool HasSelectedDevice => SelectedDevice is not null;
    public bool HasNoSelectedDevice => SelectedDevice is null;
    public bool HasSelectedDevicePluginWindows => SelectedDevicePluginWindows.Count > 0;
    public bool HasIgnoredEndpoints => IgnoredEndpoints.Count > 0;
    public bool HasNoIgnoredEndpoints => IgnoredEndpoints.Count == 0;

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

    public string RawConfigJson { get => _rawConfigJson; set => SetField(ref _rawConfigJson, value); }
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

    public string PluginCountSummary => L.CurrentLocale == "en_US"
        ? $"{_engine.Catalog.Plugins.Count} .NET Plugins · {SupportedDevices.Count} Models"
        : $"已加载 {_engine.Catalog.Plugins.Count} 个 .NET 原生插件 · 支持 {SupportedDevices.Count} 款硬件型号";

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
    public int GatewayPort { get => _gatewayPort; set => SetField(ref _gatewayPort, value); }
    public bool AllowLoopbackWithoutToken { get => _allowLoopbackWithoutToken; set => SetField(ref _allowLoopbackWithoutToken, value); }
    public string WsToken { get => _wsToken; private set { if (SetField(ref _wsToken, value)) OnPropertyChanged(nameof(DisplayedToken)); } }
    public bool ShowTokenPlaintext { get => _showTokenPlaintext; set { if (SetField(ref _showTokenPlaintext, value)) OnPropertyChanged(nameof(DisplayedToken)); } }
    public string DisplayedToken => ShowTokenPlaintext
        ? WsToken
        : (WsToken.Length > 8 ? $"{WsToken[..4]}••••••••••••••••{WsToken[^4..]}" : "••••••••");
    public string GatewayClientSummary => $"HTTP+WS :{(_engine.Gateway.ActualPort > 0 ? _engine.Gateway.ActualPort : _gatewayPort)} · WS: {_engine.Gateway.ClientCount}";

    public string NewRuleName { get => _newRuleName; set => SetField(ref _newRuleName, value); }
    public string NewRuleDeviceId { get => _newRuleDeviceId; set => SetField(ref _newRuleDeviceId, value); }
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
    public RelayCommand AddUpsPresetsCommand { get; }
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
        _allowLoopbackWithoutToken = engine.GatewayOptions.AllowLoopbackWithoutToken;
        _wsToken = engine.GatewayOptions.Token;

        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync);
        RefreshSelectedDeviceCommand = new AsyncRelayCommand(
            () => SelectedDevice is null ? Task.CompletedTask : RefreshSingleAsync(SelectedDevice.LogicalDeviceId),
            () => SelectedDevice is not null && SelectedDevice.IsOnline);
        ScanHardwareCommand = new AsyncRelayCommand(async () =>
        {
            StatusMessage = "正在扫描 USB HID / BLE 硬件...";
            await _engine.Broker.ScanOnceAsync();
            StatusMessage = $"硬件扫描完成，当前已发现 {Devices.Count} 台设备";
        });
        ReloadPluginsCommand = new AsyncRelayCommand(async () =>
        {
            await _engine.ReloadPluginsAsync();
            BuildSupportedCatalog();
            StatusMessage = PluginCountSummary;
        });

        StartInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.StartInstanceAsync(SelectedInstance.InstanceId),
            () => SelectedInstance is not null);
        StopInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.StopInstanceAsync(SelectedInstance.InstanceId, "ui"),
            () => SelectedInstance is not null);
        RestartInstanceCommand = new AsyncRelayCommand(
            () => SelectedInstance is null ? Task.CompletedTask : _engine.Scheduler.RestartInstanceAsync(SelectedInstance.InstanceId),
            () => SelectedInstance is not null);

        AddUpsPresetsCommand = new RelayCommand(AddUpsPresets);
        AddCustomPowerRuleCommand = new RelayCommand(AddCustomRule);
        ResetTokenCommand = new RelayCommand(() =>
        {
            WsToken = _engine.ResetGatewayToken();
            StatusMessage = "WebSocket / REST Token 已重置";
        });
        CopyTokenCommand = new RelayCommand(() =>
        {
            try
            {
                System.Windows.Clipboard.SetText(WsToken);
                StatusMessage = "Token 已复制到剪贴板";
            }
            catch { }
        });
        ApplyGatewaySettingsCommand = new AsyncRelayCommand(async () =>
        {
            await _engine.UpdateGatewaySettingsAsync(GatewayBindAddress.Trim(), GatewayPort, AllowLoopbackWithoutToken);
            OnPropertyChanged(nameof(GatewayClientSummary));
            StatusMessage = $"网关监听配置已应用: {GatewayBindAddress}:{_engine.Gateway.ActualPort}";
        });
        UnignoreEndpointCommand = new AsyncRelayCommand(async obj =>
        {
            if (obj is string epKey)
            {
                await _engine.Broker.UnignoreEndpointAsync(epKey);
                SyncIgnoredEndpoints();
            }
        });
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
                StatusMessage = $"托盘诊断结果: {TrayStatusSummary}";
            },
            () => rebuildTrayAction is not null);

        AddKeymapBindingCommand = new RelayCommand(AddKeymapBindingRow);
        ResetKeymapPresetCommand = new RelayCommand(LoadKeymapPresetsForSelected);
        ApplyKeymapCommand = new AsyncRelayCommand(ApplyKeymapAsync, () => SelectedDevice is not null && SupportsKeymap);
        ReloadRawConfigCommand = new RelayCommand(LoadRawConfigForSelected);
        SaveRawConfigCommand = new RelayCommand(SaveRawConfigForSelected);
        SendDebugCommand = new AsyncRelayCommand(SendDebugCommandAsync, () => SelectedDevice is not null);

        L.LocaleChanged += OnLocaleChanged;
        SubscribeEngineEvents();
        SyncAllSnapshots();
    }

    private void OnLocaleChanged(string _)
    {
        Dispatch(() =>
        {
            OnPropertyChanged(nameof(SelectedLocale));
            OnPropertyChanged(nameof(GlobalRefreshLabel));
            OnPropertyChanged(nameof(PluginCountSummary));
            OnPropertyChanged(nameof(KeymapHintText));
            BuildSupportedCatalog();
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
            StatusMessage = $"打开插件窗口失败: {ex.Message}";
        }
    }

    private void SubscribeEngineEvents()
    {
        _engine.DeviceUpdated += OnDeviceUpdated;
        _engine.DeviceRemoved += OnDeviceRemoved;
        _engine.InstanceChanged += OnInstanceChanged;
        _engine.AutomationExecuted += OnAutomationExecuted;
    }

    private void OnDeviceUpdated(LogicalDevice dev)
    {
        Dispatch(() =>
        {
            var existing = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(dev.LogicalDeviceId, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                Devices.Add(CreateCardVm(dev));
                OnPropertyChanged(nameof(HasDevices));
                OnPropertyChanged(nameof(HasNoDevices));
            }
            else
            {
                existing.UpdateModel(dev);
            }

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
                    RebuildSelectedDeviceMetrics();
                    SyncSelectedDeviceControlsFromTelemetry();
                    LoadRawConfigForSelected();
                    RefreshSelectedDeviceCommand.RaiseCanExecuteChanged();
                }
            }
            SyncIgnoredEndpoints();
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
            SyncIgnoredEndpoints();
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
            StatusMessage = $"自动化规则触发: {rec.RuleName}";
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

        BuildSupportedCatalog();
        SyncInstances();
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
                    "标准插件配置",
                    string.Join(", ", plugin.Capabilities.Select(c => c.Type)),
                    winItems,
                    winItems.Count > 0));
                continue;
            }

            foreach (var prof in plugin.DeviceProfiles.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
            {
                var caps = plugin.GetEffectiveCapabilities(prof.Id).Select(c => c.Type).Distinct();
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
                item.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.MatchSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.SpecsSummary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Arch.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredSupportedDevices.Add(item);
            }
        }
    }

    private static string FormatMatchSummary(PluginMatch? match, Dictionary<string, JsonElement>? pparams = null)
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
        return parts.Count > 0 ? string.Join(" | ", parts) : "协议匹配";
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
        });

    private void SyncInstances()
    {
        var prevId = SelectedInstance?.InstanceId;
        Instances.Clear();
        foreach (var inst in _engine.Scheduler.ListInstances())
        {
            Instances.Add(inst);
        }
        SelectedInstance = Instances.FirstOrDefault(i => i.InstanceId == prevId) ?? Instances.FirstOrDefault();
    }

    private void SyncAutomationRules()
    {
        AutomationRules.Clear();
        foreach (var r in _engine.Automation.GetRules())
        {
            AutomationRules.Add(new AutomationRuleViewModel(
                r,
                rule => _engine.Automation.SaveRule(rule),
                ruleId => { _engine.Automation.DeleteRule(ruleId); SyncAutomationRules(); },
                ruleId => _engine.Automation.TriggerRuleManuallyAsync(ruleId)));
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
        SelectedDeviceControls.Clear();
        SelectedDeviceMetrics.Clear();
        SelectedDevicePluginWindows.Clear();
        KeymapBindings.Clear();

        RefreshSelectedDeviceCommand.RaiseCanExecuteChanged();
        SendDebugCommand.RaiseCanExecuteChanged();

        if (SelectedDevice is null)
        {
            SupportsKeymap = false;
            IsLangtuKeyboard = false;
            IsLangtuWireless24g = false;
            RawConfigJson = "{}";
            RawEndpointsSummary = string.Empty;
            _selectedDeviceCapabilitySignature = string.Empty;
            OnPropertyChanged(nameof(HasSelectedDevicePluginWindows));
            return;
        }

        var dev = SelectedDevice.Model;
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
            SelectedDeviceControls.Add(new ControlItemViewModel(localizedCtrl, liveVal ?? cfgVal, ApplyControlAsync));
        }

        // Keymap / Macro state
        SupportsKeymap = dev.Capabilities.Any(c => c.Type.Equals("keymap", StringComparison.OrdinalIgnoreCase));
        IsLangtuKeyboard = dev.PluginId.Equals("langtu.l1", StringComparison.OrdinalIgnoreCase);
        IsLangtuWireless24g = IsLangtuKeyboard && dev.ActiveTransport != TransportKind.Wired;
        if (SupportsKeymap)
        {
            LoadKeymapPresetsForSelected();
        }

        // Raw Config + Endpoints
        LoadRawConfigForSelected();
        RebuildSelectedDeviceMetrics();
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

    private void SyncSelectedDeviceControlsFromTelemetry()
    {
        if (SelectedDevice is null) return;
        var dev = SelectedDevice.Model;
        foreach (var ctrl in SelectedDeviceControls)
        {
            var liveVal = ResolveControlValueFromTelemetry(dev, ctrl.ControlId);
            if (liveVal is not null)
            {
                ctrl.SyncFromHardware(liveVal);
            }
        }
    }

    private void RebuildSelectedDeviceMetrics()
    {
        SelectedDeviceMetrics.Clear();
        if (SelectedDevice?.Model.LastTelemetry is not { } tel) return;

        var dev = SelectedDevice.Model;
        _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);
        var descMap = tel.Descriptors.ToDictionary(d => d.Key, d => d, StringComparer.OrdinalIgnoreCase);

        foreach (var kv in tel.Metrics.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            descMap.TryGetValue(kv.Key, out var desc);
            var fallback = string.IsNullOrWhiteSpace(desc?.DisplayName) ? kv.Key : desc.DisplayName;
            var localizedName = L.GetPluginText(plugin, $"metric.{kv.Key}", fallback);

            SelectedDeviceMetrics.Add(new MetricRowViewModel
            {
                Key = kv.Key,
                DisplayName = localizedName,
                Value = kv.Value.AsString(),
                Unit = kv.Value.Unit ?? desc?.Unit ?? string.Empty,
                UpdatedText = kv.Value.UpdatedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            });
        }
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
            var payload = KeymapBindingViewModel.BuildKeymapCommandPayload(KeymapBindings);
            var res = await _engine.Scheduler.SendControlAsync(SelectedDevice.LogicalDeviceId, new ControlCommand
            {
                Capability = "keymap",
                ControlId = "keymap",
                Payload = payload,
            });
            DebugResponseJson = JsonSerializer.Serialize(res, PrettyJson);
            StatusMessage = $"已下发键位映射 ({KeymapBindings.Count} 条): {DebugResponseJson}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"下发键位失败: {ex.Message}";
        }
    }

    private void LoadRawConfigForSelected()
    {
        if (SelectedDevice is null) return;
        var dev = SelectedDevice.Model;
        RawConfigJson = JsonSerializer.Serialize(dev.Config, PrettyJson);
        RawEndpointsSummary = string.Join(
            Environment.NewLine,
            dev.Endpoints.Select(e =>
                $"[{e.State}] {e.Transport} | Key={e.EndpointKey} | VID={e.Vid ?? "-"} PID={e.Pid ?? "-"} BLE={e.BleAddress ?? "-"}"));
    }

    private void SaveRawConfigForSelected()
    {
        if (SelectedDevice is null) return;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(RawConfigJson) ? "{}" : RawConfigJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                StatusMessage = "配置 JSON 必须是对象 {}";
                return;
            }
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                dict[prop.Name] = AdapterValueHelpers.ConvertJsonElement(prop.Value);
            }
            _engine.Broker.UpdateDeviceConfig(SelectedDevice.LogicalDeviceId, dict, merge: false);
            RebuildSelectedDevicePanels();
            StatusMessage = "设备原始配置已持久化至 SQLite";
        }
        catch (Exception ex)
        {
            StatusMessage = $"保存原始配置失败: {ex.Message}";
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
                StatusMessage = "指令载荷必须是 JSON 对象 {}";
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
            StatusMessage = $"原始指令 {DebugCapability} 执行成功";
        }
        catch (Exception ex)
        {
            DebugResponseJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, PrettyJson);
            StatusMessage = $"原始指令执行失败: {ex.Message}";
        }
    }

    private async void ApplyControlAsync(ControlItemViewModel item)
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
            StatusMessage = $"已下发控制 {item.Label} = {item.Value}";
            _ = Task.Run(async () =>
            {
                await Task.Delay(400).ConfigureAwait(false);
                await _engine.RefreshDeviceAsync(devId).ConfigureAwait(false);
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"控制下发失败: {ex.Message}";
        }
    }

    public async Task PushRgbFrameAsync(int width, int height, ColorFormat fmt, byte[] bytes)
    {
        if (SelectedDevice is null) return;
        try
        {
            var seq = await _engine.Scheduler.PushFrameAsync(SelectedDevice.LogicalDeviceId, bytes, width, height, fmt);
            StatusMessage = $"已通过零拷贝 SHM 推送 RGB 帧 seq={seq} ({bytes.Length} B)";
        }
        catch (Exception ex)
        {
            StatusMessage = $"SHM 帧推送受限: {ex.Message}";
        }
    }

    private async Task RefreshSingleAsync(string logicalDeviceId)
    {
        StatusMessage = $"正在主动查询 {logicalDeviceId}...";
        var res = await _engine.RefreshDeviceAsync(logicalDeviceId);
        StatusMessage = res.Success
            ? $"已刷新 {logicalDeviceId} ({res.DurationMs} ms)"
            : $"刷新失败 ({logicalDeviceId}): {res.Error}";
    }

    private async Task RefreshAllAsync()
    {
        IsGlobalRefreshing = true;
        StatusMessage = "正在全局刷新所有在线设备...";
        try
        {
            var list = await _engine.RefreshAllDevicesAsync();
            var okCount = list.Count(r => r.Success);
            StatusMessage = $"全部刷新完成: {okCount}/{list.Count} 台设备成功";
        }
        finally
        {
            IsGlobalRefreshing = false;
        }
    }

    private void AddUpsPresets()
    {
        foreach (var preset in AutomationEngine.CreateUpsBatteryProtectionPresets("*"))
        {
            _engine.Automation.SaveRule(preset);
        }
        SyncAutomationRules();
        StatusMessage = "已导入 UPS 低电量预警与 60s 可取消关机保护预设";
    }

    private void AddCustomRule()
    {
        var rule = new AutomationRule
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(NewRuleName) ? "自定义规则" : NewRuleName.Trim(),
            Enabled = true,
            Trigger = new AutomationTrigger
            {
                Kind = TriggerKind.TelemetryThreshold,
                DeviceId = string.IsNullOrWhiteSpace(NewRuleDeviceId) ? "*" : NewRuleDeviceId.Trim(),
                MetricKey = string.IsNullOrWhiteSpace(NewRuleMetricKey) ? "battery_percent" : NewRuleMetricKey.Trim(),
                Operator = NewRuleOperator,
                Threshold = NewRuleThreshold,
            },
            SustainedSeconds = Math.Max(0, NewRuleSustained),
            Hysteresis = 5.0,
            CooldownSeconds = 300,
            Actions =
            [
                NewRulePowerAction == PowerActionKind.None || NewRulePowerAction == PowerActionKind.NotifyOnly
                    ? new AutomationAction
                    {
                        Kind = ActionKind.Notify,
                        NotificationTitle = NewRuleName,
                        NotificationMessage = $"{NewRuleMetricKey} {NewRuleOperator} {NewRuleThreshold}",
                        PlaySound = true,
                    }
                    : new AutomationAction
                    {
                        Kind = ActionKind.SystemPower,
                        PowerAction = NewRulePowerAction,
                        CountdownSeconds = Math.Clamp(NewRuleCountdownSec, 5, 3600),
                    },
            ],
        };
        _engine.Automation.SaveRule(rule);
        SyncAutomationRules();
        StatusMessage = $"已创建自动化规则: {rule.Name}";
    }

    private static void Dispatch(Action action)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null || disp.CheckAccess()) action();
        else disp.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        L.LocaleChanged -= OnLocaleChanged;
        _engine.DeviceUpdated -= OnDeviceUpdated;
        _engine.DeviceRemoved -= OnDeviceRemoved;
        _engine.InstanceChanged -= OnInstanceChanged;
        _engine.AutomationExecuted -= OnAutomationExecuted;
        Devices.Clear();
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
    }
}
