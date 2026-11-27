using System.Windows;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.Views;

public partial class PowerCountdownWindow : FluentWindow
{
    private readonly Func<string, bool> _cancelCallback;
    private string _requestId = string.Empty;

    public PowerCountdownWindow(Func<string, bool> cancelCallback)
    {
        InitializeComponent();
        _cancelCallback = cancelCallback;
    }

    public void UpdateCountdown(PowerCountdownEvent evt)
    {
        _requestId = evt.RequestId;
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

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_requestId))
        {
            _cancelCallback(_requestId);
        }
        Close();
    }
}
