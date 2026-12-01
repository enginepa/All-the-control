using System.Collections.Concurrent;
using ATC.Core.Storage;
using ATC.Sdk.Models;

namespace ATC.Core.Automation;

public sealed record AutomationNotification(
    string RuleId,
    string RuleName,
    string Title,
    string Message,
    bool PlaySound,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Generic metadata-driven automation engine:
/// ANY exported telemetry MetricValue -&gt; Trigger/Condition -&gt; ANY ControlCommand / Notify / Cancelable SystemPower.
/// Implements Hysteresis deadband, SustainedSeconds confirmation, CooldownSeconds, and anti-loop guards.
/// </summary>
public sealed class AutomationEngine : IDisposable
{
    private sealed class RuleRuntimeState
    {
        public bool IsArmed { get; set; } = true;
        public DateTimeOffset? ConditionMetSinceUtc { get; set; }
        public DateTimeOffset? LastFiredUtc { get; set; }
    }

    private readonly AtcDatabase _db;
    private readonly SystemPowerExecutor _power;
    private readonly ConcurrentDictionary<string, AutomationRule> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RuleRuntimeState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LogicalDevice> _latestDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly AsyncLocal<int> _recursionDepth = new();
    private readonly SemaphoreSlim _evalLock = new(1, 1);

    private CancellationTokenSource? _tickCts;
    private Task? _tickTask;

    public Func<string, ControlCommand, CancellationToken, Task>? ExecuteControlAsync { get; set; }
    public Func<string, CancellationToken, Task>? RefreshDeviceAsync { get; set; }
    public event Action<AutomationNotification>? NotificationRaised;
    public event Action<AutomationExecutionRecord>? RuleExecuted;
    public event Action<IReadOnlyList<AutomationRule>>? RulesChanged;

    public AutomationEngine(AtcDatabase db, SystemPowerExecutor power)
    {
        _db = db;
        _power = power;
        foreach (var rule in _db.LoadAutomationRules())
        {
            if (IsLegacyWildcardRule(rule))
            {
                if (rule.Enabled)
                {
                    rule.Enabled = false;
                    _db.UpsertAutomationRule(rule);
                }
            }
            _rules[rule.Id] = rule;
        }
    }

    public static bool IsLegacyWildcardRule(AutomationRule? rule)
    {
        if (rule?.Trigger is null) return true;
        if (AutomationTrigger.IsWildcardOrEmptyDevice(rule.Trigger.DeviceId))
        {
            return true;
        }
        return rule.Actions.Any(a =>
            a.Kind is ActionKind.SetDeviceControl or ActionKind.RefreshDevice &&
            AutomationTrigger.IsWildcardOrEmptyDevice(a.TargetDeviceId));
    }

    public void Start()
    {
        if (_tickTask is not null)
        {
            return;
        }
        _tickCts = new CancellationTokenSource();
        _tickTask = Task.Run(() => SustainedTickLoopAsync(_tickCts.Token));
    }

    public async Task StopAsync()
    {
        _tickCts?.Cancel();
        if (_tickTask is not null)
        {
            try { await _tickTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            _tickTask = null;
        }
        _tickCts?.Dispose();
        _tickCts = null;
    }

    public IReadOnlyList<AutomationRule> GetRules() =>
        _rules.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public void SaveRule(AutomationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(rule.Trigger);

        // Allow resolving DeviceId from "DeviceName:MetricKey" binding if caller provided MetricBinding
        if (AutomationTrigger.IsWildcardOrEmptyDevice(rule.Trigger.DeviceId) &&
            AutomationTrigger.TryParseMetricBinding(rule.Trigger.MetricBinding, out var parsedDevName, out var parsedMetric))
        {
            var matched = _latestDevices.Values.FirstOrDefault(d =>
                string.Equals(d.DisplayName, parsedDevName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.LogicalDeviceId, parsedDevName, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                rule.Trigger.DeviceId = matched.LogicalDeviceId;
                rule.Trigger.DeviceName = matched.DisplayName;
                if (string.IsNullOrWhiteSpace(rule.Trigger.MetricKey))
                {
                    rule.Trigger.MetricKey = parsedMetric;
                }
            }
        }

        if (AutomationTrigger.IsWildcardOrEmptyDevice(rule.Trigger.DeviceId))
        {
            throw new ArgumentException("自动化规则必须绑定到具体设备，禁止使用 \"*\" 通配设备。", nameof(rule));
        }

        rule.Trigger.DeviceId = rule.Trigger.DeviceId.Trim();

        if (rule.Trigger.Kind == TriggerKind.TelemetryThreshold)
        {
            if (string.IsNullOrWhiteSpace(rule.Trigger.MetricKey) &&
                AutomationTrigger.TryParseMetricBinding(rule.Trigger.MetricBinding, out _, out var extractedMetric))
            {
                rule.Trigger.MetricKey = extractedMetric;
            }
            if (string.IsNullOrWhiteSpace(rule.Trigger.MetricKey))
            {
                throw new ArgumentException("遥测触发规则必须指定有效的遥测指标键。", nameof(rule));
            }
            rule.Trigger.MetricKey = rule.Trigger.MetricKey.Trim();

            if (string.IsNullOrWhiteSpace(rule.Trigger.DeviceName))
            {
                if (_latestDevices.TryGetValue(rule.Trigger.DeviceId, out var knownDev) &&
                    !string.IsNullOrWhiteSpace(knownDev.DisplayName))
                {
                    rule.Trigger.DeviceName = knownDev.DisplayName;
                }
                else if (AutomationTrigger.TryParseMetricBinding(rule.Trigger.MetricBinding, out var bindingDevName, out _))
                {
                    rule.Trigger.DeviceName = bindingDevName;
                }
                else
                {
                    rule.Trigger.DeviceName = rule.Trigger.DeviceId;
                }
            }
            rule.Trigger.MetricBinding = AutomationTrigger.FormatMetricBinding(rule.Trigger.DeviceName, rule.Trigger.MetricKey);
        }

        foreach (var act in rule.Actions)
        {
            if (act.Kind is ActionKind.SetDeviceControl or ActionKind.RefreshDevice)
            {
                if (AutomationTrigger.IsWildcardOrEmptyDevice(act.TargetDeviceId))
                {
                    throw new ArgumentException("设备控制动作必须指定具体的目标设备，禁止使用 \"*\" 通配目标。", nameof(rule));
                }
                act.TargetDeviceId = act.TargetDeviceId!.Trim();
            }
        }

        _rules[rule.Id] = rule;
        ResetRuleState(rule.Id);
        _db.UpsertAutomationRule(rule);
        RulesChanged?.Invoke(GetRules());
    }

    public void ResetRuleState(string ruleId)
    {
        foreach (var k in _states.Keys.Where(k => k.StartsWith(ruleId + "::", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _states.TryRemove(k, out _);
        }
    }

    public bool DeleteRule(string ruleId)
    {
        var ok = _rules.TryRemove(ruleId, out _);
        ResetRuleState(ruleId);
        _db.DeleteAutomationRule(ruleId);
        RulesChanged?.Invoke(GetRules());
        return ok;
    }

    public void UpdateDeviceSnapshot(LogicalDevice device)
    {
        _latestDevices[device.LogicalDeviceId] = device;
    }

    public Task OnTelemetryUpdatedAsync(LogicalDevice device, TelemetrySnapshot telemetry, CancellationToken ct = default)
    {
        _latestDevices[device.LogicalDeviceId] = device;
        return EvaluateThresholdRulesForDeviceAsync(device, telemetry, ct);
    }

    public async Task OnDeviceEventAsync(LogicalDevice device, string eventName, CancellationToken ct = default)
    {
        _latestDevices[device.LogicalDeviceId] = device;
        if (_recursionDepth.Value >= 2)
        {
            return;
        }

        _recursionDepth.Value++;
        await _evalLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var rule in _rules.Values.Where(r => r.Enabled && r.Trigger.Kind == TriggerKind.DeviceEvent))
            {
                if (!MatchesTargetDevice(rule.Trigger, device))
                {
                    continue;
                }
                if (!string.Equals(rule.Trigger.EventName, eventName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!EvaluateConditions(rule.Conditions, device))
                {
                    continue;
                }

                var stateKey = $"{rule.Id}::{device.LogicalDeviceId}";
                var rt = _states.GetOrAdd(stateKey, _ => new RuleRuntimeState());
                if (rt.LastFiredUtc.HasValue && (now - rt.LastFiredUtc.Value).TotalSeconds < rule.CooldownSeconds)
                {
                    continue;
                }

                await ExecuteRuleActionsAsync(rule, device, $"event:{eventName}", now, ct).ConfigureAwait(false);
                rt.LastFiredUtc = now;
            }
        }
        finally
        {
            _evalLock.Release();
            _recursionDepth.Value--;
        }
    }

    public async Task EvaluateThresholdRulesForDeviceAsync(
        LogicalDevice device,
        TelemetrySnapshot telemetry,
        CancellationToken ct = default)
    {
        if (_recursionDepth.Value >= 2)
        {
            return;
        }

        _recursionDepth.Value++;
        await _evalLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var rule in _rules.Values.Where(r => r.Enabled && r.Trigger.Kind == TriggerKind.TelemetryThreshold))
            {
                if (!MatchesTargetDevice(rule.Trigger, device))
                {
                    continue;
                }

                var effectiveMetricKey = ResolveEffectiveMetricKey(rule.Trigger);
                var metric = telemetry.TryGetMetric(effectiveMetricKey);
                var val = metric?.AsDouble();
                if (!val.HasValue)
                {
                    continue;
                }

                var stateKey = $"{rule.Id}::{device.LogicalDeviceId}";
                var rt = _states.GetOrAdd(stateKey, _ => new RuleRuntimeState());

                bool triggerMet = CompareNumeric(val.Value, rule.Trigger.Operator, rule.Trigger.Threshold);
                bool conditionsMet = triggerMet && EvaluateConditions(rule.Conditions, device);

                // Hysteresis re-arm logic
                if (!rt.IsArmed)
                {
                    if (IsRearmed(val.Value, rule.Trigger.Operator, rule.Trigger.Threshold, rule.Hysteresis))
                    {
                        rt.IsArmed = true;
                    }
                    else
                    {
                        rt.ConditionMetSinceUtc = null;
                        continue;
                    }
                }

                if (!conditionsMet)
                {
                    rt.ConditionMetSinceUtc = null;
                    continue;
                }

                // Sustained duration confirmation
                rt.ConditionMetSinceUtc ??= now;
                if ((now - rt.ConditionMetSinceUtc.Value).TotalSeconds < rule.SustainedSeconds)
                {
                    continue;
                }

                // Cooldown check
                if (rt.LastFiredUtc.HasValue && (now - rt.LastFiredUtc.Value).TotalSeconds < rule.CooldownSeconds)
                {
                    continue;
                }

                var bindingLabel = AutomationTrigger.FormatMetricBinding(
                    string.IsNullOrWhiteSpace(device.DisplayName) ? device.LogicalDeviceId : device.DisplayName,
                    effectiveMetricKey);
                await ExecuteRuleActionsAsync(
                    rule,
                    device,
                    $"{bindingLabel}={val.Value} ({rule.Trigger.Operator} {rule.Trigger.Threshold})",
                    now,
                    ct).ConfigureAwait(false);

                rt.IsArmed = false;
                rt.LastFiredUtc = now;
                rt.ConditionMetSinceUtc = null;
            }
        }
        finally
        {
            _evalLock.Release();
            _recursionDepth.Value--;
        }
    }

    public async Task<bool> TriggerRuleManuallyAsync(string ruleId, string? targetDeviceId = null, CancellationToken ct = default)
    {
        if (!_rules.TryGetValue(ruleId, out var rule))
        {
            return false;
        }
        if (IsLegacyWildcardRule(rule))
        {
            return false;
        }
        var dev = (!string.IsNullOrWhiteSpace(targetDeviceId) && _latestDevices.TryGetValue(targetDeviceId, out var explicitDev))
            ? explicitDev
            : _latestDevices.Values.FirstOrDefault(d => MatchesTargetDevice(rule.Trigger, d))
              ?? new LogicalDevice
              {
                  LogicalDeviceId = targetDeviceId ?? rule.Trigger.DeviceId,
                  DisplayName = string.IsNullOrWhiteSpace(rule.Trigger.DeviceName) ? rule.Trigger.DeviceId : rule.Trigger.DeviceName,
              };

        await ExecuteRuleActionsAsync(rule, dev, "manual_test", DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        return true;
    }

    private async Task ExecuteRuleActionsAsync(
        AutomationRule rule,
        LogicalDevice triggerDevice,
        string reasonSummary,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var actionSummaries = new List<string>();
        foreach (var act in rule.Actions)
        {
            switch (act.Kind)
            {
                case ActionKind.Notify:
                {
                    var title = string.IsNullOrWhiteSpace(act.NotificationTitle) ? rule.Name : act.NotificationTitle!;
                    var msg = string.IsNullOrWhiteSpace(act.NotificationMessage)
                        ? $"{triggerDevice.DisplayName}: {reasonSummary}"
                        : act.NotificationMessage!;
                    NotificationRaised?.Invoke(new AutomationNotification(rule.Id, rule.Name, title, msg, act.PlaySound, now));
                    actionSummaries.Add($"Notify({title})");
                    break;
                }
                case ActionKind.SystemPower:
                {
                    var reqId = _power.StartCountdown(
                        rule.Id,
                        rule.Name,
                        act.PowerAction,
                        act.CountdownSeconds,
                        $"{triggerDevice.DisplayName}: {reasonSummary}");
                    actionSummaries.Add($"SystemPower({act.PowerAction}, {act.CountdownSeconds}s, id={reqId})");
                    break;
                }
                case ActionKind.SetDeviceControl:
                {
                    var destId = string.IsNullOrWhiteSpace(act.TargetDeviceId) || act.TargetDeviceId == "*"
                        ? triggerDevice.LogicalDeviceId
                        : act.TargetDeviceId!;
                    if (ExecuteControlAsync is not null && !string.IsNullOrWhiteSpace(act.Capability))
                    {
                        var cmd = new ControlCommand
                        {
                            Capability = act.Capability,
                            ControlId = act.ControlId,
                            TargetDeviceId = destId,
                            Payload = new Dictionary<string, object?>(act.Payload),
                        };
                        await ExecuteControlAsync(destId, cmd, ct).ConfigureAwait(false);
                        actionSummaries.Add($"Control({destId}:{act.Capability})");
                    }
                    break;
                }
                case ActionKind.RefreshDevice:
                {
                    var destId = string.IsNullOrWhiteSpace(act.TargetDeviceId) || act.TargetDeviceId == "*"
                        ? triggerDevice.LogicalDeviceId
                        : act.TargetDeviceId!;
                    if (RefreshDeviceAsync is not null)
                    {
                        await RefreshDeviceAsync(destId, ct).ConfigureAwait(false);
                        actionSummaries.Add($"Refresh({destId})");
                    }
                    break;
                }
            }
        }

        rule.LastTriggeredUtc = now;
        _db.UpsertAutomationRule(rule);

        var rec = new AutomationExecutionRecord
        {
            RuleId = rule.Id,
            RuleName = rule.Name,
            TriggerDeviceId = triggerDevice.LogicalDeviceId,
            Summary = $"{reasonSummary} -> {string.Join(", ", actionSummaries)}",
            ExecutedAtUtc = now,
        };
        _db.AppendAutomationLog(rec);
        RuleExecuted?.Invoke(rec);
    }

    private async Task SustainedTickLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                foreach (var dev in _latestDevices.Values.ToList())
                {
                    if (dev.IsOnline && !dev.IsManuallyDisconnected && dev.LastTelemetry is not null)
                    {
                        await EvaluateThresholdRulesForDeviceAsync(dev, dev.LastTelemetry, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep periodic sustained evaluation resilient.
            }
        }
    }

    private bool EvaluateConditions(List<AutomationCondition> conditions, LogicalDevice triggerDevice)
    {
        foreach (var cond in conditions)
        {
            var dev = (!string.IsNullOrWhiteSpace(cond.DeviceId) && _latestDevices.TryGetValue(cond.DeviceId, out var found))
                ? found
                : triggerDevice;

            string? actual = null;
            if (cond.Field.Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                actual = dev.Status.ToString();
            }
            else if (cond.Field.Equals("active_transport", StringComparison.OrdinalIgnoreCase))
            {
                actual = dev.ActiveTransport.ToProtocolString();
            }
            else if (dev.LastTelemetry?.TryGetMetric(cond.Field) is { } mv)
            {
                actual = mv.AsString();
            }

            if (actual is null)
            {
                return false;
            }

            if (double.TryParse(actual, out var actualNum) && double.TryParse(cond.ExpectedValue, out var expNum))
            {
                if (!CompareNumeric(actualNum, cond.Operator, expNum))
                {
                    return false;
                }
            }
            else
            {
                bool eq = string.Equals(actual.Trim(), cond.ExpectedValue.Trim(), StringComparison.OrdinalIgnoreCase);
                if (cond.Operator == ComparisonOp.Eq && !eq) return false;
                if (cond.Operator == ComparisonOp.Neq && eq) return false;
            }
        }
        return true;
    }

    private static string ResolveEffectiveMetricKey(AutomationTrigger trigger)
    {
        if (!string.IsNullOrWhiteSpace(trigger.MetricKey))
        {
            return trigger.MetricKey.Trim();
        }
        if (AutomationTrigger.TryParseMetricBinding(trigger.MetricBinding, out _, out var parsedMetric))
        {
            return parsedMetric;
        }
        return string.Empty;
    }

    private static bool MatchesTargetDevice(AutomationTrigger trigger, LogicalDevice device)
    {
        if (AutomationTrigger.IsWildcardOrEmptyDevice(trigger.DeviceId))
        {
            return false;
        }
        if (!string.Equals(trigger.DeviceId.Trim(), device.LogicalDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (trigger.Kind == TriggerKind.TelemetryThreshold &&
            AutomationTrigger.TryParseMetricBinding(trigger.MetricBinding, out _, out var boundMetric) &&
            !string.IsNullOrWhiteSpace(trigger.MetricKey) &&
            !string.Equals(boundMetric, trigger.MetricKey.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    private static bool CompareNumeric(double val, ComparisonOp op, double threshold) => op switch
    {
        ComparisonOp.Lt => val < threshold,
        ComparisonOp.Lte => val <= threshold,
        ComparisonOp.Gt => val > threshold,
        ComparisonOp.Gte => val >= threshold,
        ComparisonOp.Eq => Math.Abs(val - threshold) < 1e-6,
        ComparisonOp.Neq => Math.Abs(val - threshold) >= 1e-6,
        _ => false,
    };

    private static bool IsRearmed(double val, ComparisonOp op, double threshold, double hysteresis)
    {
        var h = Math.Max(0.0, hysteresis);
        return op switch
        {
            ComparisonOp.Lt or ComparisonOp.Lte => val > threshold + h,
            ComparisonOp.Gt or ComparisonOp.Gte => val < threshold - h,
            _ => !CompareNumeric(val, op, threshold),
        };
    }

    public void Dispose()
    {
        _tickCts?.Cancel();
        _tickCts?.Dispose();
        _evalLock.Dispose();
    }
}
