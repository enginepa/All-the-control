using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ATC.Sdk.Models;

namespace ATC.Core.Automation;

/// <summary>
/// Executes OS power transitions (Shutdown / Hibernate / Sleep) ONLY after a cancelable
/// countdown completes, broadcasting 1-second tick updates to UI and WebSocket clients.
/// </summary>
public sealed class SystemPowerExecutor : IDisposable
{
    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private sealed class ActiveCountdown(
        string requestId,
        string ruleId,
        string ruleName,
        PowerActionKind action,
        int totalSeconds,
        string reason,
        CancellationTokenSource cts)
    {
        public string RequestId { get; } = requestId;
        public string RuleId { get; } = ruleId;
        public string RuleName { get; } = ruleName;
        public PowerActionKind Action { get; } = action;
        public int TotalSeconds { get; } = totalSeconds;
        public string Reason { get; } = reason;
        public CancellationTokenSource Cts { get; } = cts;
    }

    private readonly ConcurrentDictionary<string, ActiveCountdown> _active = new(StringComparer.OrdinalIgnoreCase);

    public bool DryRun { get; set; }
    public event Action<PowerCountdownEvent>? CountdownChanged;

    public string StartCountdown(
        string ruleId,
        string ruleName,
        PowerActionKind action,
        int countdownSeconds,
        string reason)
    {
        if (action is PowerActionKind.None or PowerActionKind.NotifyOnly)
        {
            return string.Empty;
        }

        // Prevent duplicate concurrent countdowns for the same rule.
        var existing = _active.Values.FirstOrDefault(a =>
            a.RuleId.Equals(ruleId, StringComparison.OrdinalIgnoreCase) && !a.Cts.IsCancellationRequested);
        if (existing is not null)
        {
            return existing.RequestId;
        }

        var total = Math.Clamp(countdownSeconds, 3, 3600);
        var requestId = Guid.NewGuid().ToString("N")[..12];
        var cts = new CancellationTokenSource();
        var item = new ActiveCountdown(requestId, ruleId, ruleName, action, total, reason, cts);
        _active[requestId] = item;

        _ = Task.Run(() => RunCountdownLoopAsync(item));
        return requestId;
    }

    public bool CancelCountdown(string requestId)
    {
        if (!_active.TryRemove(requestId, out var item))
        {
            return false;
        }
        item.Cts.Cancel();
        CountdownChanged?.Invoke(new PowerCountdownEvent
        {
            RequestId = item.RequestId,
            RuleId = item.RuleId,
            RuleName = item.RuleName,
            Action = item.Action,
            TotalSeconds = item.TotalSeconds,
            RemainingSeconds = 0,
            Reason = item.Reason,
            Cancelled = true,
            Executed = false,
            DryRun = DryRun,
        });
        item.Cts.Dispose();
        return true;
    }

    public void CancelAll()
    {
        foreach (var id in _active.Keys.ToList())
        {
            CancelCountdown(id);
        }
    }

    private async Task RunCountdownLoopAsync(ActiveCountdown item)
    {
        try
        {
            for (int remaining = item.TotalSeconds; remaining > 0; remaining--)
            {
                if (item.Cts.IsCancellationRequested)
                {
                    return;
                }

                CountdownChanged?.Invoke(new PowerCountdownEvent
                {
                    RequestId = item.RequestId,
                    RuleId = item.RuleId,
                    RuleName = item.RuleName,
                    Action = item.Action,
                    TotalSeconds = item.TotalSeconds,
                    RemainingSeconds = remaining,
                    Reason = item.Reason,
                    Cancelled = false,
                    Executed = false,
                    DryRun = DryRun,
                });

                await Task.Delay(1000, item.Cts.Token).ConfigureAwait(false);
            }

            if (item.Cts.IsCancellationRequested)
            {
                return;
            }

            _active.TryRemove(item.RequestId, out _);
            ExecutePowerAction(item.Action);

            CountdownChanged?.Invoke(new PowerCountdownEvent
            {
                RequestId = item.RequestId,
                RuleId = item.RuleId,
                RuleName = item.RuleName,
                Action = item.Action,
                TotalSeconds = item.TotalSeconds,
                RemainingSeconds = 0,
                Reason = item.Reason,
                Cancelled = false,
                Executed = true,
                DryRun = DryRun,
            });
        }
        catch (OperationCanceledException)
        {
            // Normal cancellation via CancelCountdown.
        }
        finally
        {
            _active.TryRemove(item.RequestId, out _);
        }
    }

    private void ExecutePowerAction(PowerActionKind action)
    {
        if (DryRun)
        {
            return;
        }

        switch (action)
        {
            case PowerActionKind.Shutdown:
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown.exe",
                    Arguments = "/s /t 0",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                break;
            case PowerActionKind.Hibernate:
                SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false);
                break;
            case PowerActionKind.Sleep:
                SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                break;
        }
    }

    public void Dispose()
    {
        CancelAll();
    }
}
