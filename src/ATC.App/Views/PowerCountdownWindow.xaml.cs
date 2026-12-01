using System.ComponentModel;
using System.Windows;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.Views;

public partial class PowerCountdownWindow : FluentWindow
{
    private readonly Func<string, bool> _cancelCallback;
    private string _requestId = string.Empty;
    private bool _isActiveCountdown;
    private bool _cancelDispatched;

    /// <summary>
    /// True when closing the window (e.g. top-right X or Alt+F4) safely cancelled an active countdown.
    /// </summary>
    public bool WasCancelledByClose { get; private set; }

    public PowerCountdownWindow(Func<string, bool> cancelCallback)
    {
        InitializeComponent();
        _cancelCallback = cancelCallback;
    }

    public void UpdateCountdown(PowerCountdownEvent evt)
    {
        _requestId = evt.RequestId;
        _isActiveCountdown = !evt.Cancelled && !evt.Executed;
        if (_isActiveCountdown)
        {
            _cancelDispatched = false;
            WasCancelledByClose = false;
        }

        var actLabel = evt.Action switch
        {
            PowerActionKind.Shutdown => "系统关机",
            PowerActionKind.Hibernate => "系统休眠",
            PowerActionKind.Sleep => "系统睡眠",
            _ => evt.Action.ToString(),
        };
        UrgentBanner.Title = $"⚠ 自动电源保护：{actLabel}";
        ReasonText.Text = $"规则「{evt.RuleName}」已满足：{evt.Reason}";
        CountdownText.Text = evt.DryRun
            ? $"{evt.RemainingSeconds} 秒后执行 (演练模式)"
            : $"{evt.RemainingSeconds} 秒后执行{actLabel}";
    }

    /// <summary>
    /// Closes the countdown window when the engine reports completion or external cancellation,
    /// without spuriously re-triggering the user cancel callback.
    /// </summary>
    public void CompleteAndClose()
    {
        _isActiveCountdown = false;
        Close();
    }

    private void DispatchCancelOnce()
    {
        if (_cancelDispatched || string.IsNullOrEmpty(_requestId))
        {
            return;
        }
        _cancelDispatched = true;
        _isActiveCountdown = false;
        _cancelCallback(_requestId);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isActiveCountdown && !_cancelDispatched && !string.IsNullOrEmpty(_requestId))
        {
            WasCancelledByClose = true;
            DispatchCancelOnce();
        }
        base.OnClosing(e);
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DispatchCancelOnce();
        Close();
    }
}
