using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ATC.App.ViewModels;
using ATC.App.Views.Controls;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.Views.Pages;

public partial class ControlPage : Page
{
    private const double DrawerExpandedWidth = 358.0;
    private MainViewModel? _subscribedVm;
    private int _drawerAnimGeneration;

    public ControlPage()
    {
        InitializeComponent();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        DataContextChanged += OnPageDataContextChanged;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as MainViewModel);
        SyncTelemetryDrawerVisual(animate: false);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
    }

    private void OnPageDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as MainViewModel);
        if (IsLoaded)
        {
            SyncTelemetryDrawerVisual(animate: false);
        }
    }

    private void AttachViewModel(MainViewModel? vm)
    {
        if (ReferenceEquals(_subscribedVm, vm)) return;
        DetachViewModel();
        _subscribedVm = vm;
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void DetachViewModel()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsTelemetryDrawerExpanded))
        {
            Dispatcher.BeginInvoke(() => SyncTelemetryDrawerVisual(animate: true));
        }
    }

    private void SyncTelemetryDrawerVisual(bool animate)
    {
        bool expanded = _subscribedVm?.IsTelemetryDrawerExpanded == true;
        int gen = ++_drawerAnimGeneration;

        TelemetryDrawerHost.BeginAnimation(WidthProperty, null);

        if (!animate)
        {
            TelemetryDrawerHost.Width = expanded ? DrawerExpandedWidth : 0;
            TelemetryDrawerHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        double fromWidth = TelemetryDrawerHost.Visibility == Visibility.Visible
            ? (double.IsNaN(TelemetryDrawerHost.Width) ? TelemetryDrawerHost.ActualWidth : TelemetryDrawerHost.Width)
            : 0;
        double toWidth = expanded ? DrawerExpandedWidth : 0;

        if (expanded)
        {
            TelemetryDrawerHost.Visibility = Visibility.Visible;
        }

        var anim = new DoubleAnimation
        {
            From = fromWidth,
            To = toWidth,
            Duration = TimeSpan.FromMilliseconds(expanded ? 220 : 190),
            EasingFunction = new CubicEase { EasingMode = expanded ? EasingMode.EaseOut : EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop,
        };

        anim.Completed += (_, _) =>
        {
            if (gen != _drawerAnimGeneration) return;
            TelemetryDrawerHost.Width = toWidth;
            TelemetryDrawerHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        };

        TelemetryDrawerHost.BeginAnimation(WidthProperty, anim);
    }

    private async void OnPushRgbFrameClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var canvas = FindRgbMatrixControl(sender as DependencyObject);
        if (canvas is null) return;

        var bytes = canvas.BuildRgb888Bytes();
        await vm.PushRgbFrameAsync(canvas.Columns, canvas.Rows, ColorFormat.Rgb888, bytes);
    }

    private RgbMatrixControl? FindRgbMatrixControl(DependencyObject? origin)
    {
        DependencyObject? cur = origin;
        while (cur is not null)
        {
            if (cur is CardExpander expander)
            {
                if (expander.Content is RgbMatrixControl direct)
                {
                    return direct;
                }
                return FindVisualDescendant<RgbMatrixControl>(expander);
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return FindVisualDescendant<RgbMatrixControl>(this);
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
