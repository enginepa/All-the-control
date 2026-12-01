using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using ATC.App.Services;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;
using Microsoft.Win32;

namespace ATC.App.ViewModels;

public sealed partial class MainViewModel
{
    // -----------------------------------------------------------------------
    // Settings: Gateway Enable, Window Backdrop, Desktop Preferences
    // -----------------------------------------------------------------------
    private bool _isGatewayEnabled;
    private string _selectedBackdropStyle = ThemeManager.BackdropMica;
    private string _backgroundImagePath = string.Empty;
    private double _backgroundImageOpacity = 0.35;
    private double _backgroundOverlayDim = 0.45;
    private bool _launchAtStartup;
    private bool _startMinimizedToTray;
    private string _selectedCloseBehavior = "tray";
    private double _selectedPollIntervalSec = 2.5;
    private bool _suppressSettingsSideEffects;
    private bool _isRebuildingAutomationOptions;
    private string _lastDefaultRuleName = string.Empty;

    // -----------------------------------------------------------------------
    // Automation Builder & Rule Editor (#10)
    // -----------------------------------------------------------------------
    private string? _editingRuleId;
    private bool _editingRuleOriginalEnabled = true;
    private double _newRuleHysteresis = 5.0;
    private int _newRuleCooldownSec = 300;
    private string _selectedRulePreconditionId = "none";
    private List<AutomationCondition>? _preservedCustomConditions;
    private ActionKind _selectedRuleActionKind = ActionKind.SystemPower;

    private string _selectedActionTargetDeviceId = string.Empty;
    private AutomationControlOption? _selectedActionTargetControl;
    private bool _actionControlBoolValue = true;
    private string _actionControlStringValue = string.Empty;
    private double _actionControlNumericValue;

    private string _newRuleNotifyTitle = string.Empty;
    private string _newRuleNotifyMessage = string.Empty;
    private bool _newRulePlaySound = true;

    public ObservableCollection<BackdropStyleOption> BackdropStyleOptions { get; } = [];
    public ObservableCollection<CloseBehaviorOption> CloseBehaviorOptions { get; } = [];
    public ObservableCollection<PollIntervalOption> PollIntervalOptions { get; } = [];

    public ObservableCollection<AutomationDeviceOption> AutomationTriggerDevices { get; } = [];
    public ObservableCollection<AutomationMetricOption> AutomationTriggerMetrics { get; } = [];
    public ObservableCollection<AutomationOperatorOption> AutomationOperatorOptions { get; } = [];
    public ObservableCollection<AutomationPreconditionOption> AutomationPreconditionOptions { get; } = [];
    public ObservableCollection<AutomationActionKindOption> AutomationActionKindOptions { get; } = [];
    public ObservableCollection<AutomationPowerActionOption> AutomationPowerActionOptions { get; } = [];
    public ObservableCollection<AutomationDeviceOption> AutomationActionDevices { get; } = [];
    public ObservableCollection<AutomationControlOption> AutomationActionControls { get; } = [];

    public RelayCommand BrowseBackgroundImageCommand { get; private set; } = null!;
    public RelayCommand ClearBackgroundImageCommand { get; private set; } = null!;
    public RelayCommand OpenDataDirectoryCommand { get; private set; } = null!;
    public RelayCommand OpenLogsDirectoryCommand { get; private set; } = null!;
    public RelayCommand CancelEditAutomationRuleCommand { get; private set; } = null!;

    public bool IsGatewayEnabled
    {
        get => _isGatewayEnabled;
        set
        {
            if (SetField(ref _isGatewayEnabled, value) && !_suppressSettingsSideEffects)
            {
                _ = SetGatewayEnabledAsync(value);
            }
        }
    }

    public string SelectedBackdropStyle
    {
        get => _selectedBackdropStyle;
        set
        {
            var normalized = ThemeManager.NormalizeBackdropStyle(value);
            if (SetField(ref _selectedBackdropStyle, normalized))
            {
                OnPropertyChanged(nameof(IsCustomImageBackdrop));
                if (!_suppressSettingsSideEffects)
                {
                    _themeManager.ApplyBackdropSettings(normalized, _backgroundImagePath, _backgroundImageOpacity, _backgroundOverlayDim, persist: true);
                    var label = BackdropStyleOptions.FirstOrDefault(o => o.Id == normalized)?.DisplayName ?? normalized;
                    StatusMessage = L.Format("status.backdrop_updated", ("style", label));
                }
            }
        }
    }

    public bool IsCustomImageBackdrop =>
        string.Equals(_selectedBackdropStyle, ThemeManager.BackdropCustomImage, StringComparison.OrdinalIgnoreCase);

    public string BackgroundImagePath
    {
        get => _backgroundImagePath;
        set
        {
            var cleaned = (value ?? string.Empty).Trim();
            if (SetField(ref _backgroundImagePath, cleaned))
            {
                OnPropertyChanged(nameof(BackgroundImageDisplayText));
                OnPropertyChanged(nameof(HasBackgroundImage));
                if (!_suppressSettingsSideEffects)
                {
                    _themeManager.ApplyBackdropSettings(_selectedBackdropStyle, cleaned, _backgroundImageOpacity, _backgroundOverlayDim, persist: true);
                }
            }
        }
    }

    public bool HasBackgroundImage => !string.IsNullOrWhiteSpace(_backgroundImagePath);

    public string BackgroundImageDisplayText => string.IsNullOrWhiteSpace(_backgroundImagePath)
        ? L["settings.bg_image_none"]
        : _backgroundImagePath;

    public double BackgroundImageOpacity
    {
        get => _backgroundImageOpacity;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, 0.0, 1.0), 2);
            if (SetField(ref _backgroundImageOpacity, clamped))
            {
                OnPropertyChanged(nameof(BackgroundImageOpacityText));
                if (!_suppressSettingsSideEffects)
                {
                    _themeManager.ApplyBackdropSettings(_selectedBackdropStyle, _backgroundImagePath, clamped, _backgroundOverlayDim, persist: true);
                }
            }
        }
    }

    public string BackgroundImageOpacityText => $"{Math.Round(_backgroundImageOpacity * 100):F0}%";

    public double BackgroundOverlayDim
    {
        get => _backgroundOverlayDim;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, 0.0, 0.9), 2);
            if (SetField(ref _backgroundOverlayDim, clamped))
            {
                OnPropertyChanged(nameof(BackgroundOverlayDimText));
                if (!_suppressSettingsSideEffects)
                {
                    _themeManager.ApplyBackdropSettings(_selectedBackdropStyle, _backgroundImagePath, _backgroundImageOpacity, clamped, persist: true);
                }
            }
        }
    }

    public string BackgroundOverlayDimText => $"{Math.Round(_backgroundOverlayDim * 100):F0}%";

    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (SetField(ref _launchAtStartup, value) && !_suppressSettingsSideEffects)
            {
                _engine.Database.SetSetting("launch_at_startup", value ? "true" : "false");
                if (DesktopPreferencesService.TrySetLaunchAtStartup(value, _startMinimizedToTray, out var err))
                {
                    StatusMessage = L["status.startup_updated"];
                }
                else
                {
                    StatusMessage = L.Format("status.startup_failed", ("err", err));
                }
            }
        }
    }

    public bool StartMinimizedToTray
    {
        get => _startMinimizedToTray;
        set
        {
            if (SetField(ref _startMinimizedToTray, value) && !_suppressSettingsSideEffects)
            {
                _engine.Database.SetSetting("start_minimized_to_tray", value ? "true" : "false");
                if (_launchAtStartup)
                {
                    DesktopPreferencesService.TrySetLaunchAtStartup(true, value, out _);
                }
            }
        }
    }

    public string SelectedCloseBehavior
    {
        get => _selectedCloseBehavior;
        set
        {
            var normalized = string.Equals(value, "exit", StringComparison.OrdinalIgnoreCase) ? "exit" : "tray";
            if (SetField(ref _selectedCloseBehavior, normalized) && !_suppressSettingsSideEffects)
            {
                _engine.Database.SetSetting("close_window_behavior", normalized);
            }
        }
    }

    public double SelectedPollIntervalSec
    {
        get => _selectedPollIntervalSec;
        set
        {
            var clamped = Math.Clamp(value, 0.5, 60.0);
            if (SetField(ref _selectedPollIntervalSec, clamped) && !_suppressSettingsSideEffects)
            {
                _engine.UpdateBackgroundPollInterval(clamped);
                StatusMessage = L.Format("status.poll_updated", ("sec", clamped.ToString("0.#", CultureInfo.InvariantCulture)));
            }
        }
    }

    // -----------------------------------------------------------------------
    // Automation Builder Properties
    // -----------------------------------------------------------------------

    public string? EditingRuleId
    {
        get => _editingRuleId;
        private set
        {
            if (SetField(ref _editingRuleId, value))
            {
                OnPropertyChanged(nameof(IsEditingRule));
                OnPropertyChanged(nameof(AutomationBuilderHeaderTitle));
                OnPropertyChanged(nameof(AutomationBuilderSubmitLabel));
            }
        }
    }

    public bool IsEditingRule => !string.IsNullOrWhiteSpace(_editingRuleId);

    public string AutomationBuilderHeaderTitle => IsEditingRule
        ? L.Format("automation.builder_edit_title_fmt", ("name", string.IsNullOrWhiteSpace(NewRuleName) ? EditingRuleId : NewRuleName))
        : L["automation.builder_title"];

    public string AutomationBuilderSubmitLabel => IsEditingRule
        ? L["automation.save_rule"]
        : L["automation.add_rule"];

    public double NewRuleHysteresis
    {
        get => _newRuleHysteresis;
        set => SetField(ref _newRuleHysteresis, Math.Max(0.0, value));
    }

    public int NewRuleCooldownSec
    {
        get => _newRuleCooldownSec;
        set => SetField(ref _newRuleCooldownSec, Math.Clamp(value, 0, 86400));
    }

    public string SelectedRulePreconditionId
    {
        get => _selectedRulePreconditionId;
        set
        {
            if (_isRebuildingAutomationOptions) return;
            var normalized = string.IsNullOrWhiteSpace(value) ? "none" : value;
            if (SetField(ref _selectedRulePreconditionId, normalized))
            {
                _preservedCustomConditions = null;
            }
        }
    }

    public ActionKind SelectedRuleActionKind
    {
        get => _selectedRuleActionKind;
        set
        {
            if (_isRebuildingAutomationOptions) return;
            if (SetField(ref _selectedRuleActionKind, value))
            {
                OnPropertyChanged(nameof(IsControlActionSelected));
                OnPropertyChanged(nameof(IsNotifyActionSelected));
                OnPropertyChanged(nameof(IsPowerActionSelected));
                if (value == ActionKind.SetDeviceControl)
                {
                    RefreshAutomationActionDevices();
                }
            }
        }
    }

    public bool IsControlActionSelected => _selectedRuleActionKind == ActionKind.SetDeviceControl;
    public bool IsNotifyActionSelected => _selectedRuleActionKind == ActionKind.Notify;
    public bool IsPowerActionSelected => _selectedRuleActionKind == ActionKind.SystemPower;

    public string SelectedActionTargetDeviceId
    {
        get => _selectedActionTargetDeviceId;
        set
        {
            if (_isRebuildingAutomationOptions) return;
            var val = value ?? string.Empty;
            if (SetField(ref _selectedActionTargetDeviceId, val))
            {
                RefreshAutomationActionControls();
            }
        }
    }

    public AutomationControlOption? SelectedActionTargetControl
    {
        get => _selectedActionTargetControl;
        set
        {
            if (SetField(ref _selectedActionTargetControl, value))
            {
                OnPropertyChanged(nameof(IsActionControlToggle));
                OnPropertyChanged(nameof(IsActionControlSelect));
                OnPropertyChanged(nameof(IsActionControlSlider));
                OnPropertyChanged(nameof(ActionControlOptions));
                OnPropertyChanged(nameof(ActionControlMin));
                OnPropertyChanged(nameof(ActionControlMax));
                OnPropertyChanged(nameof(ActionControlStep));

                if (value is not null)
                {
                    if (value.Kind == ControlKind.Toggle)
                    {
                        ActionControlBoolValue = AdapterValueHelpers.TryGetBool(value.DefaultValue, out var b) && b;
                    }
                    else if (value.Kind == ControlKind.Select)
                    {
                        ActionControlStringValue = AdapterValueHelpers.TryGetString(value.DefaultValue) ?? value.SelectOptions?.FirstOrDefault()?.Value ?? string.Empty;
                    }
                    else if (value.Kind == ControlKind.Slider)
                    {
                        ActionControlNumericValue = AdapterValueHelpers.TryGetDouble(value.DefaultValue, out var d) ? d : (value.MinValue ?? 0);
                    }
                }
            }
        }
    }

    public bool IsActionControlToggle => _selectedActionTargetControl?.Kind == ControlKind.Toggle;
    public bool IsActionControlSelect => _selectedActionTargetControl?.Kind == ControlKind.Select;
    public bool IsActionControlSlider => _selectedActionTargetControl?.Kind == ControlKind.Slider;
    public List<ControlSelectOption> ActionControlOptions => _selectedActionTargetControl?.SelectOptions ?? [];
    public double ActionControlMin => _selectedActionTargetControl?.MinValue ?? 0;
    public double ActionControlMax => _selectedActionTargetControl?.MaxValue ?? 100;
    public double ActionControlStep => _selectedActionTargetControl?.Step is > 0 ? _selectedActionTargetControl.Step.Value : 1.0;

    public bool ActionControlBoolValue { get => _actionControlBoolValue; set => SetField(ref _actionControlBoolValue, value); }
    public string ActionControlStringValue { get => _actionControlStringValue; set => SetField(ref _actionControlStringValue, value); }
    public double ActionControlNumericValue { get => _actionControlNumericValue; set => SetField(ref _actionControlNumericValue, value); }

    public string NewRuleNotifyTitle { get => _newRuleNotifyTitle; set => SetField(ref _newRuleNotifyTitle, value); }
    public string NewRuleNotifyMessage { get => _newRuleNotifyMessage; set => SetField(ref _newRuleNotifyMessage, value); }
    public bool NewRulePlaySound { get => _newRulePlaySound; set => SetField(ref _newRulePlaySound, value); }

    // -----------------------------------------------------------------------
    // Initialization & Event Handlers
    // -----------------------------------------------------------------------

    private void InitializeAutomationAndSettings()
    {
        _suppressSettingsSideEffects = true;
        try
        {
            _isGatewayEnabled = _engine.GatewayOptions.Enabled;
            _selectedBackdropStyle = _themeManager.BackdropStyle;
            _backgroundImagePath = _themeManager.BackgroundImagePath;
            _backgroundImageOpacity = _themeManager.BackgroundImageOpacity;
            _backgroundOverlayDim = _themeManager.BackgroundOverlayDim;
            _launchAtStartup = string.Equals(_engine.Database.GetSetting("launch_at_startup"), "true", StringComparison.OrdinalIgnoreCase);
            _startMinimizedToTray = string.Equals(_engine.Database.GetSetting("start_minimized_to_tray"), "true", StringComparison.OrdinalIgnoreCase);
            _selectedCloseBehavior = string.Equals(_engine.Database.GetSetting("close_window_behavior"), "exit", StringComparison.OrdinalIgnoreCase)
                ? "exit"
                : "tray";
            _selectedPollIntervalSec = _engine.Broker.PollInterval.TotalSeconds;
            _lastDefaultRuleName = L["automation.default_rule_name"];
            if (string.IsNullOrWhiteSpace(_newRuleName))
            {
                _newRuleName = _lastDefaultRuleName;
            }
        }
        finally
        {
            _suppressSettingsSideEffects = false;
        }

        BrowseBackgroundImageCommand = new RelayCommand(BrowseBackgroundImage);
        ClearBackgroundImageCommand = new RelayCommand(() => BackgroundImagePath = string.Empty);
        OpenDataDirectoryCommand = new RelayCommand(() => OpenFolder(_engine.Paths.DataDirectory));
        OpenLogsDirectoryCommand = new RelayCommand(() => OpenFolder(_engine.Paths.LogsDirectory));
        CancelEditAutomationRuleCommand = new RelayCommand(CancelEditAutomationRule);

        RefreshLocalizedSettingsOptions();
        RefreshAutomationLocalizedOptions();
        RefreshAutomationDeviceOptions();
    }

    public async Task SetGatewayEnabledAsync(bool enabled)
    {
        try
        {
            await _engine.SetGatewayEnabledAsync(enabled);
            _suppressSettingsSideEffects = true;
            try
            {
                _isGatewayEnabled = _engine.GatewayOptions.Enabled;
                OnPropertyChanged(nameof(IsGatewayEnabled));
                if (_engine.Gateway.ActualPort > 0)
                {
                    GatewayPort = _engine.Gateway.ActualPort;
                }
            }
            finally
            {
                _suppressSettingsSideEffects = false;
            }
            GatewayErrorMessage = string.Empty;
            OnPropertyChanged(nameof(GatewayClientSummary));
            StatusMessage = enabled
                ? L.Format("status.gateway_enabled", ("port", _engine.Gateway.ActualPort))
                : L["status.gateway_disabled_done"];
        }
        catch (Exception ex)
        {
            _suppressSettingsSideEffects = true;
            try
            {
                _isGatewayEnabled = _engine.GatewayOptions.Enabled;
                OnPropertyChanged(nameof(IsGatewayEnabled));
            }
            finally
            {
                _suppressSettingsSideEffects = false;
            }
            GatewayErrorMessage = ex.Message;
            StatusMessage = L.Format("status.gateway_apply_failed", ("err", ex.Message));
            OnPropertyChanged(nameof(GatewayClientSummary));
        }
    }

    private void BrowseBackgroundImage()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L["settings.bg_image_choose"],
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files (*.*)|*.*",
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            _selectedBackdropStyle = ThemeManager.BackdropCustomImage;
            OnPropertyChanged(nameof(SelectedBackdropStyle));
            OnPropertyChanged(nameof(IsCustomImageBackdrop));
            BackgroundImagePath = dlg.FileName;
        }
    }

    private void OpenFolder(string path)
    {
        if (DesktopPreferencesService.OpenDirectoryInExplorer(path, out var err))
        {
            StatusMessage = L.Format("status.folder_opened", ("path", path));
        }
        else
        {
            StatusMessage = L.Format("status.folder_open_failed", ("err", err));
        }
    }

    private void RestoreStringSelection(ref string field, string targetValue, string propertyName)
    {
        field = string.Empty;
        OnPropertyChanged(propertyName);
        field = targetValue;
        OnPropertyChanged(propertyName);
    }

    private void RefreshLocalizedSettingsOptions()
    {
        var prevSuppress = _suppressSettingsSideEffects;
        _suppressSettingsSideEffects = true;
        try
        {
            var prevBackdrop = _selectedBackdropStyle;
            BackdropStyleOptions.Clear();
            BackdropStyleOptions.Add(new(ThemeManager.BackdropMica, L["settings.backdrop_mica"]));
            BackdropStyleOptions.Add(new(ThemeManager.BackdropMicaAlt, L["settings.backdrop_mica_alt"]));
            BackdropStyleOptions.Add(new(ThemeManager.BackdropAcrylic, L["settings.backdrop_acrylic"]));
            BackdropStyleOptions.Add(new(ThemeManager.BackdropSolid, L["settings.backdrop_solid"]));
            BackdropStyleOptions.Add(new(ThemeManager.BackdropCustomImage, L["settings.backdrop_custom_image"]));
            RestoreStringSelection(ref _selectedBackdropStyle, prevBackdrop, nameof(SelectedBackdropStyle));
            OnPropertyChanged(nameof(IsCustomImageBackdrop));
            OnPropertyChanged(nameof(BackgroundImageDisplayText));

            var prevClose = _selectedCloseBehavior;
            CloseBehaviorOptions.Clear();
            CloseBehaviorOptions.Add(new("tray", L["settings.close_to_tray"]));
            CloseBehaviorOptions.Add(new("exit", L["settings.close_to_exit"]));
            RestoreStringSelection(ref _selectedCloseBehavior, prevClose, nameof(SelectedCloseBehavior));

            var prevPoll = _selectedPollIntervalSec;
            PollIntervalOptions.Clear();
            PollIntervalOptions.Add(new(1.0, L["settings.poll_1s"]));
            PollIntervalOptions.Add(new(2.5, L["settings.poll_2_5s"]));
            PollIntervalOptions.Add(new(5.0, L["settings.poll_5s"]));
            PollIntervalOptions.Add(new(10.0, L["settings.poll_10s"]));
            PollIntervalOptions.Add(new(30.0, L["settings.poll_30s"]));
            if (!PollIntervalOptions.Any(o => Math.Abs(o.Seconds - prevPoll) < 0.05))
            {
                PollIntervalOptions.Add(new(prevPoll, $"{prevPoll:0.#}s"));
            }
            var targetPoll = PollIntervalOptions.OrderBy(o => Math.Abs(o.Seconds - prevPoll)).First().Seconds;
            _selectedPollIntervalSec = -1;
            OnPropertyChanged(nameof(SelectedPollIntervalSec));
            _selectedPollIntervalSec = targetPoll;
            OnPropertyChanged(nameof(SelectedPollIntervalSec));
        }
        finally
        {
            _suppressSettingsSideEffects = prevSuppress;
        }
    }

    private void RefreshAutomationLocalizedOptions()
    {
        var prevRebuilding = _isRebuildingAutomationOptions;
        _isRebuildingAutomationOptions = true;
        try
        {
            var prevOp = _newRuleOperator;
            AutomationOperatorOptions.Clear();
            AutomationOperatorOptions.Add(new(ComparisonOp.Lt, L["automation.op_lt"]));
            AutomationOperatorOptions.Add(new(ComparisonOp.Lte, L["automation.op_lte"]));
            AutomationOperatorOptions.Add(new(ComparisonOp.Gt, L["automation.op_gt"]));
            AutomationOperatorOptions.Add(new(ComparisonOp.Gte, L["automation.op_gte"]));
            AutomationOperatorOptions.Add(new(ComparisonOp.Eq, L["automation.op_eq"]));
            AutomationOperatorOptions.Add(new(ComparisonOp.Neq, L["automation.op_neq"]));
            _newRuleOperator = (ComparisonOp)(-1);
            OnPropertyChanged(nameof(NewRuleOperator));
            _newRuleOperator = prevOp;
            OnPropertyChanged(nameof(NewRuleOperator));

            var prevPre = _selectedRulePreconditionId;
            AutomationPreconditionOptions.Clear();
            AutomationPreconditionOptions.Add(new("none", L["automation.pre_none"]));
            AutomationPreconditionOptions.Add(new("not_charging", L["automation.pre_not_charging"]));
            AutomationPreconditionOptions.Add(new("charging", L["automation.pre_charging"]));
            AutomationPreconditionOptions.Add(new("online", L["automation.pre_online"]));
            RestoreStringSelection(ref _selectedRulePreconditionId, prevPre, nameof(SelectedRulePreconditionId));

            var prevAct = _selectedRuleActionKind;
            AutomationActionKindOptions.Clear();
            AutomationActionKindOptions.Add(new(ActionKind.SetDeviceControl, L["automation.action_control"]));
            AutomationActionKindOptions.Add(new(ActionKind.Notify, L["automation.action_notify"]));
            AutomationActionKindOptions.Add(new(ActionKind.SystemPower, L["automation.action_power"]));
            _selectedRuleActionKind = (ActionKind)(-1);
            OnPropertyChanged(nameof(SelectedRuleActionKind));
            _selectedRuleActionKind = prevAct;
            OnPropertyChanged(nameof(SelectedRuleActionKind));

            var prevPow = _newRulePowerAction;
            AutomationPowerActionOptions.Clear();
            AutomationPowerActionOptions.Add(new(PowerActionKind.Sleep, L["automation.power_sleep"]));
            AutomationPowerActionOptions.Add(new(PowerActionKind.Hibernate, L["automation.power_hibernate"]));
            AutomationPowerActionOptions.Add(new(PowerActionKind.Shutdown, L["automation.power_shutdown"]));
            var targetPow = prevPow is PowerActionKind.None or PowerActionKind.NotifyOnly
                ? PowerActionKind.Hibernate
                : prevPow;
            _newRulePowerAction = PowerActionKind.None;
            OnPropertyChanged(nameof(NewRulePowerAction));
            _newRulePowerAction = targetPow;
            OnPropertyChanged(nameof(NewRulePowerAction));
            OnPropertyChanged(nameof(AutomationBuilderHeaderTitle));
            OnPropertyChanged(nameof(AutomationBuilderSubmitLabel));
        }
        finally
        {
            _isRebuildingAutomationOptions = prevRebuilding;
        }
    }

    public bool HasNoAutomationTriggerDevices => AutomationTriggerDevices.Count == 0;

    public void RefreshAutomationDeviceOptions()
    {
        var prevRebuilding = _isRebuildingAutomationOptions;
        _isRebuildingAutomationOptions = true;
        try
        {
            var prevTrigDev = AutomationTrigger.IsWildcardOrEmptyDevice(_newRuleDeviceId)
                ? string.Empty
                : _newRuleDeviceId.Trim();
            AutomationTriggerDevices.Clear();
            foreach (var d in Devices)
            {
                AutomationTriggerDevices.Add(new(d.LogicalDeviceId, d.DisplayName));
            }
            if (!string.IsNullOrWhiteSpace(prevTrigDev) &&
                !AutomationTriggerDevices.Any(o => o.DeviceId.Equals(prevTrigDev, StringComparison.OrdinalIgnoreCase)))
            {
                AutomationTriggerDevices.Add(new(prevTrigDev, prevTrigDev));
            }

            var targetTrigDev = AutomationTriggerDevices
                .FirstOrDefault(o => o.DeviceId.Equals(prevTrigDev, StringComparison.OrdinalIgnoreCase))?.DeviceId
                ?? AutomationTriggerDevices.FirstOrDefault()?.DeviceId
                ?? string.Empty;
            RestoreStringSelection(ref _newRuleDeviceId, targetTrigDev, nameof(NewRuleDeviceId));
            OnPropertyChanged(nameof(HasNoAutomationTriggerDevices));
        }
        finally
        {
            _isRebuildingAutomationOptions = prevRebuilding;
        }

        RefreshAutomationTriggerMetrics();
        RefreshAutomationActionDevices();
    }

    private void RefreshAutomationTriggerMetrics()
    {
        var prevRebuilding = _isRebuildingAutomationOptions;
        _isRebuildingAutomationOptions = true;
        try
        {
            var prevKey = _newRuleMetricKey;
            AutomationTriggerMetrics.Clear();

            var devCard = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(_newRuleDeviceId, StringComparison.OrdinalIgnoreCase));
            var metricsMap = new Dictionary<string, (string Label, string? Unit)>(StringComparer.OrdinalIgnoreCase);

            if (devCard is not null)
            {
                CollectDeviceMetrics(devCard.Model, metricsMap);
            }
            else if (!string.IsNullOrWhiteSpace(_newRuleDeviceId))
            {
                if (!string.IsNullOrWhiteSpace(prevKey))
                {
                    metricsMap[prevKey] = (prevKey, null);
                }
            }

            string prefix = devCard?.DisplayName ?? _newRuleDeviceId;
            foreach (var kv in metricsMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var unitSuffix = string.IsNullOrWhiteSpace(kv.Value.Unit) ? string.Empty : $" ({kv.Value.Unit})";
                var label = $"{kv.Value.Label}{unitSuffix}";
                var full = string.IsNullOrWhiteSpace(prefix) ? label : $"{prefix}:{label}";
                AutomationTriggerMetrics.Add(new AutomationMetricOption(kv.Key, label, full, kv.Value.Unit));
            }

            if (!string.IsNullOrWhiteSpace(prefix) &&
                !string.IsNullOrWhiteSpace(prevKey) &&
                !AutomationTriggerMetrics.Any(m => m.MetricKey.Equals(prevKey, StringComparison.OrdinalIgnoreCase)))
            {
                var full = $"{prefix}:{prevKey}";
                AutomationTriggerMetrics.Add(new AutomationMetricOption(prevKey, prevKey, full));
            }

            var targetKey = AutomationTriggerMetrics
                .FirstOrDefault(m => m.MetricKey.Equals(prevKey, StringComparison.OrdinalIgnoreCase))?.MetricKey
                ?? AutomationTriggerMetrics.FirstOrDefault()?.MetricKey
                ?? string.Empty;
            RestoreStringSelection(ref _newRuleMetricKey, targetKey, nameof(NewRuleMetricKey));
        }
        finally
        {
            _isRebuildingAutomationOptions = prevRebuilding;
        }
    }

    private void CollectDeviceMetrics(LogicalDevice dev, Dictionary<string, (string Label, string? Unit)> target)
    {
        _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);

        if (dev.LastTelemetry is { } tel)
        {
            var descMap = tel.Descriptors.ToDictionary(d => d.Key, d => d, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in tel.Metrics)
            {
                descMap.TryGetValue(kv.Key, out var desc);
                var fallback = string.IsNullOrWhiteSpace(desc?.DisplayName) ? kv.Key : desc.DisplayName;
                var localized = L.GetPluginText(plugin, $"metric.{kv.Key}", fallback);
                target[kv.Key] = (localized, kv.Value.Unit ?? desc?.Unit);
            }
        }

        foreach (var cap in dev.Capabilities)
        {
            if (!cap.Type.Equals("telemetry", StringComparison.OrdinalIgnoreCase)) continue;
            if (cap.Schema.TryGetValue("metrics", out var metricsEl) && metricsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in metricsEl.EnumerateArray())
                {
                    var key = item.GetString();
                    if (string.IsNullOrWhiteSpace(key) || target.ContainsKey(key)) continue;
                    var localized = L.GetPluginText(plugin, $"metric.{key}", key);
                    target[key] = (localized, null);
                }
            }
        }
    }

    private void RefreshAutomationActionDevices()
    {
        var prevRebuilding = _isRebuildingAutomationOptions;
        _isRebuildingAutomationOptions = true;
        try
        {
            var prevId = _selectedActionTargetDeviceId;
            AutomationActionDevices.Clear();
            foreach (var d in Devices)
            {
                AutomationActionDevices.Add(new(d.LogicalDeviceId, d.DisplayName));
            }
            if (!string.IsNullOrWhiteSpace(prevId) &&
                !AutomationActionDevices.Any(o => o.DeviceId.Equals(prevId, StringComparison.OrdinalIgnoreCase)))
            {
                AutomationActionDevices.Add(new(prevId, prevId));
            }

            var targetId = AutomationActionDevices
                .FirstOrDefault(o => o.DeviceId.Equals(prevId, StringComparison.OrdinalIgnoreCase))?.DeviceId
                ?? AutomationActionDevices.FirstOrDefault()?.DeviceId
                ?? string.Empty;
            RestoreStringSelection(ref _selectedActionTargetDeviceId, targetId, nameof(SelectedActionTargetDeviceId));
        }
        finally
        {
            _isRebuildingAutomationOptions = prevRebuilding;
        }
        RefreshAutomationActionControls();
    }

    private void RefreshAutomationActionControls()
    {
        var prevCtrlId = _selectedActionTargetControl?.ControlId;
        AutomationActionControls.Clear();

        var devCard = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(_selectedActionTargetDeviceId, StringComparison.OrdinalIgnoreCase));
        if (devCard is not null)
        {
            var dev = devCard.Model;
            _engine.Catalog.Plugins.TryGetValue(dev.PluginId, out var plugin);
            foreach (var ctrl in GetDisplayableControls(dev))
            {
                var localized = L.GetPluginText(plugin, $"switch.{ctrl.ControlId}.label", ctrl.Label);
                var selectOpts = BuildLocalizedSelectOptions(plugin, ctrl.ControlId, ctrl.Options);
                AutomationActionControls.Add(new AutomationControlOption(
                    ctrl.ControlId,
                    ctrl.Capability,
                    ctrl.Kind,
                    localized,
                    selectOpts,
                    ctrl.MinValue,
                    ctrl.MaxValue,
                    ctrl.Step,
                    ctrl.Value));
            }
        }

        SelectedActionTargetControl = AutomationActionControls
            .FirstOrDefault(c => c.ControlId.Equals(prevCtrlId, StringComparison.OrdinalIgnoreCase))
            ?? AutomationActionControls.FirstOrDefault();
    }

    public void BeginEditAutomationRule(AutomationRule rule)
    {
        bool wasLegacyWildcard = ATC.Core.Automation.AutomationEngine.IsLegacyWildcardRule(rule);
        EditingRuleId = rule.Id;
        _editingRuleOriginalEnabled = wasLegacyWildcard ? true : rule.Enabled;
        NewRuleName = rule.Name;
        var resolvedDevId = AutomationTrigger.IsWildcardOrEmptyDevice(rule.Trigger.DeviceId)
            ? (AutomationTriggerDevices.FirstOrDefault()?.DeviceId ?? string.Empty)
            : rule.Trigger.DeviceId.Trim();
        if (!string.IsNullOrWhiteSpace(resolvedDevId) &&
            !AutomationTriggerDevices.Any(o => o.DeviceId.Equals(resolvedDevId, StringComparison.OrdinalIgnoreCase)))
        {
            AutomationTriggerDevices.Add(new(resolvedDevId, rule.Trigger.DeviceName ?? resolvedDevId));
            OnPropertyChanged(nameof(HasNoAutomationTriggerDevices));
        }
        NewRuleDeviceId = resolvedDevId;
        NewRuleMetricKey = string.IsNullOrWhiteSpace(rule.Trigger.MetricKey) ? "battery_percent" : rule.Trigger.MetricKey;
        if (wasLegacyWildcard)
        {
            StatusMessage = L["status.rule_legacy_wildcard_blocked"];
        }
        NewRuleOperator = rule.Trigger.Operator;
        NewRuleThreshold = rule.Trigger.Threshold;
        NewRuleSustained = rule.SustainedSeconds;
        NewRuleHysteresis = rule.Hysteresis;
        NewRuleCooldownSec = rule.CooldownSeconds;

        // Map precondition
        if (rule.Conditions.Count == 0)
        {
            _selectedRulePreconditionId = "none";
            _preservedCustomConditions = null;
        }
        else if (rule.Conditions.Count == 1 &&
                 rule.Conditions[0].Field.Equals("charging", StringComparison.OrdinalIgnoreCase) &&
                 rule.Conditions[0].Operator == ComparisonOp.Eq &&
                 rule.Conditions[0].ExpectedValue.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            _selectedRulePreconditionId = "not_charging";
            _preservedCustomConditions = null;
        }
        else if (rule.Conditions.Count == 1 &&
                 rule.Conditions[0].Field.Equals("charging", StringComparison.OrdinalIgnoreCase) &&
                 rule.Conditions[0].Operator == ComparisonOp.Eq &&
                 rule.Conditions[0].ExpectedValue.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            _selectedRulePreconditionId = "charging";
            _preservedCustomConditions = null;
        }
        else if (rule.Conditions.Count == 1 &&
                 rule.Conditions[0].Field.Equals("status", StringComparison.OrdinalIgnoreCase) &&
                 rule.Conditions[0].Operator == ComparisonOp.Eq &&
                 rule.Conditions[0].ExpectedValue.Equals("Online", StringComparison.OrdinalIgnoreCase))
        {
            _selectedRulePreconditionId = "online";
            _preservedCustomConditions = null;
        }
        else
        {
            _selectedRulePreconditionId = "none";
            _preservedCustomConditions = rule.Conditions.ToList();
        }
        OnPropertyChanged(nameof(SelectedRulePreconditionId));

        // Map primary action
        var primary = rule.Actions.FirstOrDefault();
        if (primary is null || primary.Kind == ActionKind.Notify)
        {
            SelectedRuleActionKind = ActionKind.Notify;
            NewRuleNotifyTitle = primary?.NotificationTitle ?? rule.Name;
            NewRuleNotifyMessage = primary?.NotificationMessage ?? string.Empty;
            NewRulePlaySound = primary?.PlaySound ?? true;
        }
        else if (primary.Kind == ActionKind.SetDeviceControl)
        {
            SelectedRuleActionKind = ActionKind.SetDeviceControl;
            var targetDevId = string.IsNullOrWhiteSpace(primary.TargetDeviceId) || primary.TargetDeviceId == "*"
                ? (AutomationActionDevices.FirstOrDefault()?.DeviceId ?? string.Empty)
                : primary.TargetDeviceId;
            SelectedActionTargetDeviceId = targetDevId;

            var ctrlId = primary.ControlId ?? primary.Payload.Keys.FirstOrDefault();
            var matchedCtrl = AutomationActionControls.FirstOrDefault(c => c.ControlId.Equals(ctrlId, StringComparison.OrdinalIgnoreCase));
            if (matchedCtrl is not null)
            {
                SelectedActionTargetControl = matchedCtrl;
                object? rawVal = null;
                if (!string.IsNullOrWhiteSpace(ctrlId) && primary.Payload.TryGetValue(ctrlId, out var pv))
                {
                    rawVal = AdapterValueHelpers.UnwrapValue(pv);
                }
                if (matchedCtrl.Kind == ControlKind.Toggle)
                {
                    ActionControlBoolValue = AdapterValueHelpers.TryGetBool(rawVal, out var b) && b;
                }
                else if (matchedCtrl.Kind == ControlKind.Select)
                {
                    ActionControlStringValue = AdapterValueHelpers.TryGetString(rawVal) ?? matchedCtrl.SelectOptions?.FirstOrDefault()?.Value ?? string.Empty;
                }
                else if (matchedCtrl.Kind == ControlKind.Slider)
                {
                    ActionControlNumericValue = AdapterValueHelpers.TryGetDouble(rawVal, out var d) ? d : (matchedCtrl.MinValue ?? 0);
                }
            }
        }
        else
        {
            SelectedRuleActionKind = ActionKind.SystemPower;
            NewRulePowerAction = primary.PowerAction is PowerActionKind.None or PowerActionKind.NotifyOnly
                ? PowerActionKind.Hibernate
                : primary.PowerAction;
            NewRuleCountdownSec = Math.Clamp(primary.CountdownSeconds, 5, 3600);
        }

        OnPropertyChanged(nameof(AutomationBuilderHeaderTitle));
    }

    public void CancelEditAutomationRule()
    {
        EditingRuleId = null;
        _preservedCustomConditions = null;
        NewRuleName = L["automation.default_rule_name"];
        StatusMessage = L["status.rule_edit_cancelled"];
    }

    public void SaveAutomationRule()
    {
        if (AutomationTrigger.IsWildcardOrEmptyDevice(NewRuleDeviceId))
        {
            StatusMessage = L["status.rule_device_required"];
            return;
        }

        var concreteDeviceId = NewRuleDeviceId.Trim();
        var concreteDeviceName = ResolveDeviceDisplayName(concreteDeviceId);
        var concreteMetricKey = string.IsNullOrWhiteSpace(NewRuleMetricKey) ? "battery_percent" : NewRuleMetricKey.Trim();

        bool isUpdate = IsEditingRule;
        var ruleId = isUpdate ? EditingRuleId! : Guid.NewGuid().ToString("N")[..10];
        var ruleName = string.IsNullOrWhiteSpace(NewRuleName) ? L["automation.default_rule_fallback"] : NewRuleName.Trim();

        List<AutomationCondition> conditions = _preservedCustomConditions is not null
            ? [.. _preservedCustomConditions]
            : _selectedRulePreconditionId switch
            {
                "not_charging" => [new AutomationCondition { Field = "charging", Operator = ComparisonOp.Eq, ExpectedValue = "false" }],
                "charging" => [new AutomationCondition { Field = "charging", Operator = ComparisonOp.Eq, ExpectedValue = "true" }],
                "online" => [new AutomationCondition { Field = "status", Operator = ComparisonOp.Eq, ExpectedValue = "Online" }],
                _ => [],
            };

        AutomationAction action;
        if (_selectedRuleActionKind == ActionKind.SetDeviceControl && _selectedActionTargetControl is { } ctrl)
        {
            if (AutomationTrigger.IsWildcardOrEmptyDevice(SelectedActionTargetDeviceId))
            {
                StatusMessage = L["status.rule_target_device_required"];
                return;
            }
            object? val = ctrl.Kind switch
            {
                ControlKind.Toggle => ActionControlBoolValue,
                ControlKind.Select => ActionControlStringValue,
                ControlKind.Slider => Math.Abs(ActionControlStep - Math.Round(ActionControlStep)) < 1e-9
                    ? (object)(long)Math.Round(ActionControlNumericValue)
                    : Math.Round(ActionControlNumericValue, 2),
                _ => true,
            };
            action = new AutomationAction
            {
                Kind = ActionKind.SetDeviceControl,
                TargetDeviceId = SelectedActionTargetDeviceId.Trim(),
                Capability = ctrl.Capability,
                ControlId = ctrl.ControlId,
                Payload = new Dictionary<string, object?> { [ctrl.ControlId] = val },
            };
        }
        else if (_selectedRuleActionKind == ActionKind.Notify ||
                 (_selectedRuleActionKind == ActionKind.SystemPower &&
                  NewRulePowerAction is PowerActionKind.None or PowerActionKind.NotifyOnly))
        {
            action = new AutomationAction
            {
                Kind = ActionKind.Notify,
                NotificationTitle = string.IsNullOrWhiteSpace(NewRuleNotifyTitle) ? ruleName : NewRuleNotifyTitle.Trim(),
                NotificationMessage = string.IsNullOrWhiteSpace(NewRuleNotifyMessage)
                    ? $"{concreteDeviceName}:{concreteMetricKey} {FormatOperatorSymbol(NewRuleOperator)} {NewRuleThreshold}"
                    : NewRuleNotifyMessage.Trim(),
                PlaySound = NewRulePlaySound,
            };
        }
        else
        {
            action = new AutomationAction
            {
                Kind = ActionKind.SystemPower,
                PowerAction = NewRulePowerAction is PowerActionKind.None or PowerActionKind.NotifyOnly
                    ? PowerActionKind.Hibernate
                    : NewRulePowerAction,
                CountdownSeconds = Math.Clamp(NewRuleCountdownSec, 5, 3600),
            };
        }

        var rule = new AutomationRule
        {
            Id = ruleId,
            Name = ruleName,
            Enabled = isUpdate ? _editingRuleOriginalEnabled : true,
            Trigger = new AutomationTrigger
            {
                Kind = TriggerKind.TelemetryThreshold,
                DeviceId = concreteDeviceId,
                DeviceName = concreteDeviceName,
                MetricKey = concreteMetricKey,
                MetricBinding = AutomationTrigger.FormatMetricBinding(concreteDeviceName, concreteMetricKey),
                Operator = NewRuleOperator,
                Threshold = NewRuleThreshold,
            },
            Conditions = conditions,
            SustainedSeconds = Math.Max(0, NewRuleSustained),
            Hysteresis = Math.Max(0.0, NewRuleHysteresis),
            CooldownSeconds = Math.Max(0, NewRuleCooldownSec),
            Actions = [action],
        };

        _engine.Automation.SaveRule(rule);
        EditingRuleId = null;
        _preservedCustomConditions = null;
        SyncAutomationRules();
        StatusMessage = isUpdate
            ? L.Format("status.rule_updated", ("name", rule.Name))
            : L.Format("status.rule_created", ("name", rule.Name));
    }

    private string FormatAutomationRuleSummary(AutomationRule rule)
    {
        string trig;
        if (rule.Trigger.Kind == TriggerKind.TelemetryThreshold)
        {
            var devName = ResolveDeviceDisplayName(rule.Trigger.DeviceId, rule.Trigger.DeviceName);
            var metricLabel = ResolveLocalizedMetricName(rule.Trigger.DeviceId, rule.Trigger.MetricKey);
            var target = $"{devName}:{metricLabel}";
            trig = L.Format("automation.summary_telemetry_fmt",
                ("target", target),
                ("op", FormatOperatorSymbol(rule.Trigger.Operator)),
                ("threshold", rule.Trigger.Threshold));
        }
        else
        {
            trig = L.Format("automation.summary_event_fmt", ("evt", rule.Trigger.EventName ?? "-"));
        }

        string condSuffix = string.Empty;
        if (rule.Conditions.Count > 0)
        {
            var condTexts = rule.Conditions.Select(c =>
            {
                if (c.Field.Equals("charging", StringComparison.OrdinalIgnoreCase) && c.ExpectedValue.Equals("false", StringComparison.OrdinalIgnoreCase))
                    return L["automation.pre_not_charging"];
                if (c.Field.Equals("charging", StringComparison.OrdinalIgnoreCase) && c.ExpectedValue.Equals("true", StringComparison.OrdinalIgnoreCase))
                    return L["automation.pre_charging"];
                if (c.Field.Equals("status", StringComparison.OrdinalIgnoreCase) && c.ExpectedValue.Equals("Online", StringComparison.OrdinalIgnoreCase))
                    return L["automation.pre_online"];
                return $"{c.Field} {FormatOperatorSymbol(c.Operator)} {c.ExpectedValue}";
            });
            condSuffix = $" [{string.Join(", ", condTexts)}]";
        }

        var act = string.Join(" + ", rule.Actions.Select(a => a.Kind switch
        {
            ActionKind.SystemPower => L.Format("automation.summary_power_fmt",
                ("action", FormatPowerActionLabel(a.PowerAction)),
                ("sec", a.CountdownSeconds)),
            ActionKind.SetDeviceControl => FormatControlActionSummary(a),
            ActionKind.Notify => L.Format("automation.summary_notify_fmt",
                ("title", string.IsNullOrWhiteSpace(a.NotificationTitle) ? rule.Name : a.NotificationTitle)),
            _ => a.Kind.ToString(),
        }));

        return L.Format("automation.summary_meta_fmt",
            ("trig", trig),
            ("cond", condSuffix),
            ("sustained", rule.SustainedSeconds),
            ("hysteresis", rule.Hysteresis),
            ("cooldown", rule.CooldownSeconds),
            ("act", act));
    }

    private string FormatControlActionSummary(AutomationAction a)
    {
        var devName = ResolveDeviceDisplayName(a.TargetDeviceId);
        var ctrlId = a.ControlId ?? a.Payload.Keys.FirstOrDefault() ?? a.Capability ?? "-";
        var ctrlLabel = ResolveLocalizedControlName(a.TargetDeviceId, ctrlId);
        var valStr = a.Payload.TryGetValue(ctrlId, out var v) ? (AdapterValueHelpers.UnwrapValue(v)?.ToString() ?? "-") : "-";
        return L.Format("automation.summary_control_fmt", ("target", $"{devName}:{ctrlLabel}"), ("val", valStr));
    }

    private string ResolveDeviceDisplayName(string? deviceId, string? fallbackName = null)
    {
        if (AutomationTrigger.IsWildcardOrEmptyDevice(deviceId)) return L["automation.unbound_device_label"];
        var card = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
        if (card is not null) return card.DisplayName;
        return !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName : deviceId!;
    }

    private string ResolveLocalizedMetricName(string? deviceId, string metricKey)
    {
        var card = !string.IsNullOrWhiteSpace(deviceId) && deviceId != "*"
            ? Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase))
            : Devices.FirstOrDefault(d => d.Model.LastTelemetry?.Metrics.ContainsKey(metricKey) == true);
        if (card is not null && _engine.Catalog.Plugins.TryGetValue(card.PluginId, out var plugin))
        {
            return L.GetPluginText(plugin, $"metric.{metricKey}", metricKey);
        }
        return metricKey;
    }

    private string ResolveLocalizedControlName(string? deviceId, string controlId)
    {
        var card = Devices.FirstOrDefault(d => d.LogicalDeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
        if (card is not null && _engine.Catalog.Plugins.TryGetValue(card.PluginId, out var plugin))
        {
            return L.GetPluginText(plugin, $"switch.{controlId}.label", controlId);
        }
        return controlId;
    }

    private static string FormatOperatorSymbol(ComparisonOp op) => op switch
    {
        ComparisonOp.Lt => "<",
        ComparisonOp.Lte => "≤",
        ComparisonOp.Gt => ">",
        ComparisonOp.Gte => "≥",
        ComparisonOp.Eq => "=",
        ComparisonOp.Neq => "≠",
        _ => op.ToString(),
    };

    private string FormatPowerActionLabel(PowerActionKind kind) => kind switch
    {
        PowerActionKind.Sleep => L["automation.power_sleep"],
        PowerActionKind.Hibernate => L["automation.power_hibernate"],
        PowerActionKind.Shutdown => L["automation.power_shutdown"],
        _ => kind.ToString(),
    };
}
