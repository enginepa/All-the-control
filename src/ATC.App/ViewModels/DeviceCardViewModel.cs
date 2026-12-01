using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

namespace ATC.App.ViewModels;

public sealed class ControlItemViewModel : ObservableObject
{
    private object? _value;
    public ControlDescriptor Descriptor { get; }

    public string ControlId => Descriptor.ControlId;
    public string Capability => Descriptor.Capability;
    public ControlKind Kind => Descriptor.Kind;
    public string Label => Descriptor.Label;
    public List<string> Options => Descriptor.Options ?? [];
    public double MinValue => Descriptor.MinValue ?? 0;
    public double MaxValue => Descriptor.MaxValue ?? 100;
    public double Step => Descriptor.Step ?? 1;

    public bool IsToggle => Kind == ControlKind.Toggle;
    public bool IsSlider => Kind == ControlKind.Slider;
    public bool IsSelect => Kind == ControlKind.Select;
    public bool IsButton => Kind == ControlKind.Button;

    public object? Value
    {
        get => _value;
        set
        {
            if (SetField(ref _value, value))
            {
                OnPropertyChanged(nameof(BoolValue));
                OnPropertyChanged(nameof(NumericValue));
                OnPropertyChanged(nameof(StringValue));
            }
        }
    }

    public bool BoolValue
    {
        get => AdapterValueHelpers.TryGetBool(_value, out var b) && b;
        set => Value = value;
    }

    public double NumericValue
    {
        get => AdapterValueHelpers.TryGetDouble(_value, out var d) ? Math.Clamp(d, MinValue, MaxValue) : MinValue;
        set => Value = Math.Round(Math.Clamp(value, MinValue, MaxValue), 2);
    }

    public string StringValue
    {
        get => AdapterValueHelpers.TryGetString(_value) ?? Options.FirstOrDefault() ?? string.Empty;
        set => Value = value;
    }

    public RelayCommand ApplyCommand { get; }

    public ControlItemViewModel(ControlDescriptor descriptor, object? currentValue, Action<ControlItemViewModel> onApply)
    {
        Descriptor = descriptor;
        _value = AdapterValueHelpers.UnwrapValue(currentValue ?? descriptor.Value);
        ApplyCommand = new RelayCommand(() => onApply(this));
    }

    public void SyncFromHardware(object? hardwareValue)
    {
        var unwrapped = AdapterValueHelpers.UnwrapValue(hardwareValue);
        if (unwrapped is null) return;
        _value = unwrapped;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(NumericValue));
        OnPropertyChanged(nameof(StringValue));
    }
}

public sealed class MetricRowViewModel
{
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public string ValueWithUnit => string.IsNullOrWhiteSpace(Unit) ? Value : $"{Value} {Unit}";
    public string UpdatedText { get; init; } = string.Empty;
}

public sealed class DeviceCardViewModel : ObservableObject
{
    private readonly Func<string, Task> _refreshAsync;
    private readonly Func<string, Task> _disconnectAsync;
    private readonly Func<string, Task> _reconnectAsync;
    private readonly Func<string, bool, Task> _deleteAsync;
    private readonly Func<string, TransportPreference, Task> _switchTransportAsync;
    private readonly Action<DeviceCardViewModel> _selectAction;

    private bool _isRefreshing;
    private string? _groupId;
    private string _groupName = string.Empty;

    public LogicalDevice Model { get; private set; }

    public string LogicalDeviceId => Model.LogicalDeviceId;
    public string DisplayName => Model.DisplayName;
    public string PluginId => Model.PluginId;
    public string ProfileId => Model.DeviceProfileId ?? "-";
    public string StatusText => Model.Status.ToString();
    public string ActiveTransportText => Model.ActiveTransport.ToProtocolString();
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
        ? $"{BatteryPercent}% {(Model.LastTelemetry?.Charging == true ? "⚡ 充电中" : "🔋 放电/供电")}"
        : "未报告电量";
    public string ChannelsSummary => Model.Endpoints.Count == 0
        ? "无物理通道"
        : string.Join(" / ", Model.Endpoints.Select(e => $"{e.Transport.ToProtocolString()}({e.State})").Distinct());
    public string LastRefreshedText => Model.LastRefreshedUtc.HasValue
        ? $"上次刷新: {Model.LastRefreshedUtc.Value.LocalDateTime:HH:mm:ss}"
        : "尚未主动刷新";
    public string ConflictsText => Model.RunningConflicts.Count > 0
        ? $"⚠ 冲突进程: {string.Join(", ", Model.RunningConflicts)}"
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

    public string RefreshButtonLabel => IsRefreshing ? "刷新中..." : "刷新";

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
        Action<DeviceCardViewModel> selectAction)
    {
        Model = model;
        _refreshAsync = refreshAsync;
        _disconnectAsync = disconnectAsync;
        _reconnectAsync = reconnectAsync;
        _deleteAsync = deleteAsync;
        _switchTransportAsync = switchTransportAsync;
        _selectAction = selectAction;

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
