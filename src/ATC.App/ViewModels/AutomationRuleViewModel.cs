using ATC.Sdk.Models;

namespace ATC.App.ViewModels;

public sealed class AutomationRuleViewModel : ObservableObject
{
    private readonly Action<AutomationRule> _saveAction;
    private readonly Action<string> _deleteAction;
    private readonly Func<string, Task> _testAction;

    public AutomationRule Model { get; }

    public string Id => Model.Id;
    public string Name => Model.Name;

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                _saveAction(Model);
            }
        }
    }

    public string SummaryText
    {
        get
        {
            var trig = Model.Trigger.Kind == TriggerKind.TelemetryThreshold
                ? $"遥测 {Model.Trigger.MetricKey} {Model.Trigger.Operator} {Model.Trigger.Threshold}"
                : $"事件 {Model.Trigger.EventName}";
            var act = string.Join(" + ", Model.Actions.Select(a =>
                a.Kind == ActionKind.SystemPower
                    ? $"{a.PowerAction} ({a.CountdownSeconds}s 倒计时)"
                    : a.Kind == ActionKind.SetDeviceControl
                        ? $"控制 {a.TargetDeviceId}:{a.Capability}"
                        : a.Kind.ToString()));
            return $"{trig} | 持续 {Model.SustainedSeconds}s / 迟滞 {Model.Hysteresis} / 冷却 {Model.CooldownSeconds}s → {act}";
        }
    }

    public RelayCommand DeleteCommand { get; }
    public AsyncRelayCommand TestTriggerCommand { get; }

    public AutomationRuleViewModel(
        AutomationRule model,
        Action<AutomationRule> saveAction,
        Action<string> deleteAction,
        Func<string, Task> testAction)
    {
        Model = model;
        _saveAction = saveAction;
        _deleteAction = deleteAction;
        _testAction = testAction;

        DeleteCommand = new RelayCommand(() => _deleteAction(Id));
        TestTriggerCommand = new AsyncRelayCommand(() => _testAction(Id));
    }
}
