using System.Globalization;
using ATC.App.Services;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.ViewModels;

public sealed record ControlSelectOption(string Value, string Label);

public sealed class ControlItemViewModel : ObservableObject
{
    private readonly Action<ControlItemViewModel>? _onDirtyChanged;
    private object? _value;
    private object? _committedValue;
    private bool _isDirty;
    private bool _isSyncingFromHardware;

    public ControlDescriptor Descriptor { get; }

    public string ControlId => Descriptor.ControlId;
    public string Capability => Descriptor.Capability;
    public ControlKind Kind => Descriptor.Kind;
    public string Label => Descriptor.Label;
    public List<string> Options => Descriptor.Options ?? [];
    public List<ControlSelectOption> SelectOptions { get; }
    public double MinValue => Descriptor.MinValue ?? 0;
    public double MaxValue => Descriptor.MaxValue ?? 100;
    public double Step => Descriptor.Step is > 0 ? Descriptor.Step.Value : 1.0;
    public bool IsIntegerStep => Math.Abs(Step - Math.Round(Step)) < 1e-9;

    public double LargeStep
    {
        get
        {
            var span = Math.Max(Step, MaxValue - MinValue);
            var raw = span / 10.0;
            var snapped = Math.Max(Step, Math.Round(raw / Step) * Step);
            return IsIntegerStep ? Math.Round(snapped) : Math.Round(snapped, 2);
        }
    }

    public bool IsToggle => Kind == ControlKind.Toggle;
    public bool IsSlider => Kind == ControlKind.Slider;
    public bool IsSelect => Kind == ControlKind.Select;
    public bool IsButton => Kind == ControlKind.Button;

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetField(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(ApplyButtonAppearance));
                _onDirtyChanged?.Invoke(this);
            }
        }
    }

    public ControlAppearance ApplyButtonAppearance => IsDirty ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public object? Value
    {
        get => _value;
        set => SetValueInternal(value, fromHardware: false);
    }

    public bool BoolValue
    {
        get => AdapterValueHelpers.TryGetBool(_value, out var b) && b;
        set => SetValueInternal(value, fromHardware: false);
    }

    public double NumericValue
    {
        get => AdapterValueHelpers.TryGetDouble(_value, out var d) ? NormalizeNumeric(d) : MinValue;
        set
        {
            var snapped = NormalizeNumeric(value);
            object boxed = IsIntegerStep ? (long)Math.Round(snapped) : snapped;
            SetValueInternal(boxed, fromHardware: false);
        }
    }

    public string FormattedNumericValue => IsIntegerStep
        ? NumericValue.ToString("F0", CultureInfo.InvariantCulture)
        : NumericValue.ToString(Step >= 0.1 ? "F1" : "F2", CultureInfo.InvariantCulture);

    public string StringValue
    {
        get => AdapterValueHelpers.TryGetString(_value) ?? Options.FirstOrDefault() ?? string.Empty;
        set => SetValueInternal(value, fromHardware: false);
    }

    public RelayCommand ApplyCommand { get; }

    public ControlItemViewModel(
        ControlDescriptor descriptor,
        object? currentValue,
        Action<ControlItemViewModel> onApply,
        Action<ControlItemViewModel>? onDirtyChanged = null,
        List<ControlSelectOption>? selectOptions = null)
    {
        Descriptor = descriptor;
        _onDirtyChanged = onDirtyChanged;
        SelectOptions = selectOptions ?? Options.Select(o => new ControlSelectOption(o, o)).ToList();
        var initial = NormalizeForKind(AdapterValueHelpers.UnwrapValue(currentValue ?? descriptor.Value));
        _value = initial;
        _committedValue = initial;
        ApplyCommand = new RelayCommand(() => onApply(this));
    }

    public void SyncFromHardware(object? hardwareValue, bool force = false)
    {
        var unwrapped = AdapterValueHelpers.UnwrapValue(hardwareValue);
        if (unwrapped is null)
        {
            if (force)
            {
                MarkClean();
            }
            return;
        }

        var normalized = NormalizeForKind(unwrapped);
        _committedValue = normalized;

        if (_isDirty && !force)
        {
            return;
        }

        _isSyncingFromHardware = true;
        try
        {
            _value = normalized;
            IsDirty = false;
            NotifyValuePropertiesChanged();
        }
        finally
        {
            _isSyncingFromHardware = false;
        }
    }

    public void MarkClean()
    {
        _committedValue = _value;
        IsDirty = false;
    }

    private void SetValueInternal(object? rawValue, bool fromHardware)
    {
        var normalized = NormalizeForKind(rawValue);
        if (AreValuesEquivalent(_value, normalized))
        {
            return;
        }

        _value = normalized;
        if (!fromHardware && !_isSyncingFromHardware)
        {
            IsDirty = !AreValuesEquivalent(_committedValue, normalized);
        }
        NotifyValuePropertiesChanged();
    }

    private void NotifyValuePropertiesChanged()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(NumericValue));
        OnPropertyChanged(nameof(FormattedNumericValue));
        OnPropertyChanged(nameof(StringValue));
    }

    private double NormalizeNumeric(double raw)
    {
        var clamped = Math.Clamp(raw, MinValue, MaxValue);
        var step = Step;
        var snapped = MinValue + Math.Round((clamped - MinValue) / step) * step;
        snapped = Math.Clamp(snapped, MinValue, MaxValue);
        return IsIntegerStep ? Math.Round(snapped) : Math.Round(snapped, 2);
    }

    private object? NormalizeForKind(object? raw) => Kind switch
    {
        ControlKind.Toggle => AdapterValueHelpers.TryGetBool(raw, out var b) ? b : false,
        ControlKind.Slider => AdapterValueHelpers.TryGetDouble(raw, out var d)
            ? (IsIntegerStep ? (object)(long)Math.Round(NormalizeNumeric(d)) : NormalizeNumeric(d))
            : (IsIntegerStep ? (object)(long)Math.Round(MinValue) : MinValue),
        ControlKind.Select => AdapterValueHelpers.TryGetString(raw) ?? Options.FirstOrDefault() ?? string.Empty,
        _ => raw,
    };

    private bool AreValuesEquivalent(object? a, object? b) => Kind switch
    {
        ControlKind.Toggle =>
            AdapterValueHelpers.TryGetBool(a, out var ba) &&
            AdapterValueHelpers.TryGetBool(b, out var bb) &&
            ba == bb,
        ControlKind.Slider =>
            AdapterValueHelpers.TryGetDouble(a, out var da) &&
            AdapterValueHelpers.TryGetDouble(b, out var db) &&
            Math.Abs(da - db) < 1e-6,
        ControlKind.Select =>
            string.Equals(AdapterValueHelpers.TryGetString(a), AdapterValueHelpers.TryGetString(b), StringComparison.Ordinal),
        _ => Equals(a, b),
    };
}

public sealed class MetricRowViewModel : ObservableObject
{
    private string _displayName = string.Empty;
    private string _value = string.Empty;
    private string _unit = string.Empty;
    private string _updatedText = string.Empty;

    public string Key { get; init; } = string.Empty;

    public string DisplayName
    {
        get => _displayName;
        set => SetField(ref _displayName, value);
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetField(ref _value, value))
            {
                OnPropertyChanged(nameof(ValueWithUnit));
            }
        }
    }

    public string Unit
    {
        get => _unit;
        set
        {
            if (SetField(ref _unit, value))
            {
                OnPropertyChanged(nameof(ValueWithUnit));
            }
        }
    }

    public string ValueWithUnit => string.IsNullOrWhiteSpace(Unit) ? Value : $"{Value} {Unit}";

    public string UpdatedText
    {
        get => _updatedText;
        set => SetField(ref _updatedText, value);
    }

    public void Update(string displayName, string value, string unit, string updatedText)
    {
        DisplayName = displayName;
        Value = value;
        Unit = unit;
        UpdatedText = updatedText;
    }
}

public sealed class DeviceCardViewModel : ObservableObject
{
    private readonly Func<string, Task> _refreshAsync;
    private readonly Func<string, Task> _disconnectAsync;
    private readonly Func<string, Task> _reconnectAsync;
    private readonly Func<string, bool, Task> _deleteAsync;
    private readonly Func<string, TransportPreference, Task> _switchTransportAsync;
    private readonly Action<DeviceCardViewModel> _selectAction;
    private readonly LocalizationService? _loc;
    private readonly Func<string, PluginManifest?>? _pluginLookup;

    private bool _isRefreshing;
    private string? _groupId;
    private string _groupName = string.Empty;

    public LogicalDevice Model { get; private set; }

    private PluginManifest? ResolvePlugin() => _pluginLookup?.Invoke(Model.PluginId);

    public string LogicalDeviceId => Model.LogicalDeviceId;
    public string DisplayName
    {
        get
        {
            var plugin = ResolvePlugin();
            if (_loc is not null && plugin is not null && !string.IsNullOrWhiteSpace(Model.DeviceProfileId))
            {
                return _loc.GetPluginText(plugin, $"device.{Model.DeviceProfileId}.name", Model.DisplayName);
            }
            return Model.DisplayName;
        }
    }
    public string PluginId => Model.PluginId;
    public string ProfileId => Model.DeviceProfileId ?? "-";
    public string PluginDisplayName
    {
        get
        {
            var plugin = ResolvePlugin();
            if (_loc is not null && plugin is not null)
            {
                return _loc.GetPluginText(plugin, "plugin.name", plugin.Name);
            }
            return PluginId;
        }
    }
    public string PluginProfileSummary => $"{PluginId} · {ProfileId}";
    public string SerialOrUidSummary => !string.IsNullOrWhiteSpace(Model.SerialNumber)
        ? Model.SerialNumber
        : (!string.IsNullOrWhiteSpace(Model.CanonicalUid) ? Model.CanonicalUid : "-");
    public string StatusText => Model.Status switch
    {
        DeviceStatus.Online => T("device.status.online", "Online"),
        DeviceStatus.Standby => T("device.status.standby", "Standby"),
        DeviceStatus.Offline => T("device.status.offline", "Offline"),
        DeviceStatus.Disconnected => T("device.status.disconnected", "Disconnected"),
        _ => Model.Status.ToString(),
    };
    public string ActiveTransportText => LocalizeTransport(Model.ActiveTransport);
    public bool IsOnline => Model.IsOnline && !Model.IsManuallyDisconnected;
    public bool IsDisconnected => Model.IsManuallyDisconnected;
    public int EndpointCount => Model.Endpoints.Count;
    public bool CanSplit => Model.Endpoints.Count > 1;
    public string? GroupId
    {
        get => _groupId;
        private set => SetField(ref _groupId, value);
    }
    public string GroupName
    {
        get => _groupName;
        private set
        {
            if (SetField(ref _groupName, value))
            {
                OnPropertyChanged(nameof(HasGroup));
            }
        }
    }
    public bool HasGroup => !string.IsNullOrWhiteSpace(_groupName);
    public int BatteryPercent => Model.LastTelemetry?.BatteryPercent ?? 0;
    public bool HasBattery => Model.LastTelemetry?.BatteryPercent.HasValue ?? false;
    public string BatterySummary => HasBattery
        ? $"{BatteryPercent}% {(Model.LastTelemetry?.Charging == true ? T("device.charging", "Charging") : T("device.discharging", "Discharging"))}"
        : T("device.battery_unknown", "No battery telemetry");
    public string ChannelsSummary => Model.Endpoints.Count == 0
        ? T("device.no_channels", "No physical channels")
        : string.Join(" / ", Model.Endpoints.Select(e => $"{LocalizeTransport(e.Transport)} ({LocalizeEndpointState(e.State)})").Distinct());
    public string LastRefreshedText => Model.LastRefreshedUtc.HasValue
        ? FormatT("device.last_refreshed", "Last refreshed: {time}", ("time", Model.LastRefreshedUtc.Value.LocalDateTime.ToString("HH:mm:ss")))
        : T("device.never_refreshed", "Not refreshed yet");
    public string ConflictsText => Model.RunningConflicts.Count > 0
        ? FormatT("device.conflicts_fmt", "Conflicting process: {list}", ("list", string.Join(", ", Model.RunningConflicts)))
        : string.Empty;
    public bool HasConflicts => Model.RunningConflicts.Count > 0;
    public bool SupportsRgbMatrix => Model.Capabilities.Any(c => c.Type.Equals("rgb_matrix", StringComparison.OrdinalIgnoreCase));

    public TransportPreference PreferredTransport
    {
        get => Model.PreferredTransport;
        set
        {
            if (Model.PreferredTransport != value)
            {
                _ = _switchTransportAsync(LogicalDeviceId, value);
            }
        }
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetField(ref _isRefreshing, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(RefreshButtonLabel));
            }
        }
    }

    public string RefreshButtonLabel => IsRefreshing
        ? T("device.refreshing", "Refreshing...")
        : T("devices.btn_refresh", "Refresh");

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand DisconnectCommand { get; }
    public AsyncRelayCommand ReconnectCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand DeleteAndIgnoreCommand { get; }
    public RelayCommand SelectCommand { get; }

    public DeviceCardViewModel(
        LogicalDevice model,
        Func<string, Task> refreshAsync,
        Func<string, Task> disconnectAsync,
        Func<string, Task> reconnectAsync,
        Func<string, bool, Task> deleteAsync,
        Func<string, TransportPreference, Task> switchTransportAsync,
        Action<DeviceCardViewModel> selectAction,
        LocalizationService? localization = null,
        Func<string, PluginManifest?>? pluginLookup = null)
    {
        Model = model;
        _refreshAsync = refreshAsync;
        _disconnectAsync = disconnectAsync;
        _reconnectAsync = reconnectAsync;
        _deleteAsync = deleteAsync;
        _switchTransportAsync = switchTransportAsync;
        _selectAction = selectAction;
        _loc = localization;
        _pluginLookup = pluginLookup;

        RefreshCommand = new AsyncRelayCommand(async () =>
        {
            IsRefreshing = true;
            try { await _refreshAsync(LogicalDeviceId); }
            finally { IsRefreshing = false; }
        }, () => IsOnline);

        DisconnectCommand = new AsyncRelayCommand(() => _disconnectAsync(LogicalDeviceId), () => !IsDisconnected);
        ReconnectCommand = new AsyncRelayCommand(() => _reconnectAsync(LogicalDeviceId), () => IsDisconnected);
        DeleteCommand = new AsyncRelayCommand(() => _deleteAsync(LogicalDeviceId, false));
        DeleteAndIgnoreCommand = new AsyncRelayCommand(() => _deleteAsync(LogicalDeviceId, true));
        SelectCommand = new RelayCommand(() => _selectAction(this));
    }

    public void NotifyLocaleChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(PluginDisplayName));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActiveTransportText));
        OnPropertyChanged(nameof(BatterySummary));
        OnPropertyChanged(nameof(ChannelsSummary));
        OnPropertyChanged(nameof(LastRefreshedText));
        OnPropertyChanged(nameof(ConflictsText));
        OnPropertyChanged(nameof(RefreshButtonLabel));
    }

    private string LocalizeTransport(TransportKind kind) => kind switch
    {
        TransportKind.Wired => T("transport.wired", "Wired USB"),
        TransportKind.UsbHid => T("transport.usb_hid", "USB HID"),
        TransportKind.Dongle24G => T("transport.dongle_24g", "2.4G Wireless"),
        TransportKind.BluetoothHid => T("transport.bluetooth_hid", "Bluetooth HID"),
        TransportKind.Ble => T("transport.ble", "Bluetooth BLE"),
        _ => kind.ToProtocolString(),
    };

    private string LocalizeEndpointState(EndpointState state) => state switch
    {
        EndpointState.Active => T("endpoint.state.active", "Active"),
        EndpointState.Available => T("endpoint.state.available", "Available"),
        EndpointState.Disconnected => T("endpoint.state.disconnected", "Disconnected"),
        EndpointState.Lost => T("endpoint.state.lost", "Offline"),
        _ => state.ToString(),
    };

    private string T(string key, string fallback) => _loc is not null ? _loc[key] : fallback;

    private string FormatT(string key, string fallback, params (string Name, object? Value)[] args)
    {
        if (_loc is not null) return _loc.Format(key, args);
        var text = fallback;
        foreach (var (name, val) in args)
        {
            text = text.Replace($"{{{name}}}", val?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
        return text;
    }

    public void SetGroupInfo(string? groupId, string? groupName)
    {
        GroupId = string.IsNullOrWhiteSpace(groupId) ? null : groupId;
        GroupName = groupName ?? string.Empty;
    }

    public void UpdateModel(LogicalDevice model)
    {
        Model = model;
        OnPropertyChanged(string.Empty);
        RefreshCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        ReconnectCommand.RaiseCanExecuteChanged();
    }
}
