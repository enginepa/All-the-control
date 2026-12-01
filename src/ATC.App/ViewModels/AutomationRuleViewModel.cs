using ATC.App.Services;
using ATC.Sdk.Models;

namespace ATC.App.ViewModels;

public sealed record AutomationDeviceOption(string DeviceId, string DisplayName);

public sealed record AutomationMetricOption(
    string MetricKey,
    string DisplayLabel,
    string FullDisplayLabel,
    string? Unit = null);

public sealed record AutomationOperatorOption(ComparisonOp Operator, string DisplayName);

public sealed record AutomationPreconditionOption(string Id, string DisplayName);

public sealed record AutomationActionKindOption(ActionKind Kind, string DisplayName);

public sealed record AutomationPowerActionOption(PowerActionKind Kind, string DisplayName);

public sealed record AutomationControlOption(
    string ControlId,
    string Capability,
    ControlKind Kind,
    string DisplayLabel,
    List<ControlSelectOption>? SelectOptions,
    double? MinValue,
    double? MaxValue,
    double? Step,
    object? DefaultValue);

public sealed record BackdropStyleOption(string Id, string DisplayName);

public sealed record CloseBehaviorOption(string Id, string DisplayName);

public sealed record PollIntervalOption(double Seconds, string DisplayName);

public sealed class AutomationRuleViewModel : ObservableObject
{
    private readonly Action<AutomationRule> _saveAction;
    private readonly Action<string> _deleteAction;
    private readonly Func<string, Task> _testAction;
    private readonly Action<AutomationRule>? _editAction;
    private readonly Func<AutomationRule, string> _summaryFormatter;

    public AutomationRule Model { get; }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public bool RequiresDeviceBinding =>
        AutomationTrigger.IsWildcardOrEmptyDevice(Model.Trigger?.DeviceId) ||
        Model.Actions.Any(a =>
            a.Kind is ActionKind.SetDeviceControl or ActionKind.RefreshDevice &&
            AutomationTrigger.IsWildcardOrEmptyDevice(a.TargetDeviceId));
    public bool CanToggleEnabled => !RequiresDeviceBinding;

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (value && RequiresDeviceBinding)
            {
                OnPropertyChanged();
                _editAction?.Invoke(Model);
                return;
            }
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                _saveAction(Model);
            }
        }
    }

    public string SummaryText => _summaryFormatter(Model);

    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public AsyncRelayCommand TestTriggerCommand { get; }

    public AutomationRuleViewModel(
        AutomationRule model,
        Action<AutomationRule> saveAction,
        Action<string> deleteAction,
        Func<string, Task> testAction,
        Action<AutomationRule>? editAction = null,
        Func<AutomationRule, string>? summaryFormatter = null)
    {
        Model = model;
        _saveAction = saveAction;
        _deleteAction = deleteAction;
        _testAction = testAction;
        _editAction = editAction;
        _summaryFormatter = summaryFormatter ?? DefaultFormatSummary;

        EditCommand = new RelayCommand(() => _editAction?.Invoke(Model), () => _editAction is not null);
        DeleteCommand = new RelayCommand(() => _deleteAction(Id));
        TestTriggerCommand = new AsyncRelayCommand(() => _testAction(Id));
    }

    public void NotifyLocaleChanged()
    {
        OnPropertyChanged(nameof(SummaryText));
    }

    private static string DefaultFormatSummary(AutomationRule rule)
    {
        var trig = rule.Trigger.Kind == TriggerKind.TelemetryThreshold
            ? $"{rule.Trigger.MetricKey} {rule.Trigger.Operator} {rule.Trigger.Threshold}"
            : $"Event {rule.Trigger.EventName}";
        var act = string.Join(" + ", rule.Actions.Select(a =>
            a.Kind == ActionKind.SystemPower
                ? $"{a.PowerAction} ({a.CountdownSeconds}s)"
                : a.Kind == ActionKind.SetDeviceControl
                    ? $"{a.TargetDeviceId}:{a.ControlId ?? a.Capability}"
                    : a.Kind.ToString()));
        return $"{trig} | {rule.SustainedSeconds}s / {rule.Hysteresis} / {rule.CooldownSeconds}s → {act}";
    }
}
