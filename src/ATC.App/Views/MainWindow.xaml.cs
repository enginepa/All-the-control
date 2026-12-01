using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ATC.App.Services;
using ATC.App.ViewModels;
using ATC.App.Views.Pages;
using Wpf.Ui.Controls;

namespace ATC.App.Views;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _vm;
    private readonly ThemeManager _themeManager;

    private static readonly IReadOnlyDictionary<string, Type> PageMap =
        new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            ["devices"] = typeof(DevicesPage),
            ["control"] = typeof(ControlPage),
            ["catalog"] = typeof(SupportedDevicesPage),
            ["instances"] = typeof(InstancesPage),
            ["automation"] = typeof(AutomationPage),
            ["settings"] = typeof(SettingsPage),
        };

    public MainWindow(MainViewModel viewModel, ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        DataContext = _vm;

        _vm.ThemeChangeRequested += OnThemeChangeRequested;
        _vm.PageNavigationRequested += OnPageNavigationRequested;
        _themeManager.AppearanceChanged += OnAppearanceChanged;
        SourceInitialized += OnSourceInitialized;
        RootNavigation.Loaded += OnRootNavigationLoaded;
        Closed += OnWindowClosed;
    }

    public bool HasPrimaryNavItem(string pageTag) =>
        RootNavigation.MenuItems
            .OfType<NavigationViewItem>()
            .Any(item => string.Equals(item.TargetPageTag, pageTag, StringComparison.OrdinalIgnoreCase));

    public bool NavigateTo(string pageTag)
    {
        _vm.CurrentPageTag = pageTag;
        if (RootNavigation.SelectedItem is NavigationViewItem active &&
            string.Equals(active.TargetPageTag, pageTag, StringComparison.OrdinalIgnoreCase))
        {
            DisableOuterNavigationScrollViewer();
            return true;
        }
        bool ok = RootNavigation.Navigate(pageTag, _vm) ||
                  (PageMap.TryGetValue(pageTag, out var pageType) && RootNavigation.Navigate(pageType, _vm));
        DisableOuterNavigationScrollViewer();
        return ok;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyCurrentAppearance();
    }

    private void OnAppearanceChanged()
    {
        Dispatcher.BeginInvoke(ApplyCurrentAppearance);
    }

    public void ApplyCurrentAppearance()
    {
        _themeManager.ApplyWindowBackdrop(this);

        bool useCustomImg = string.Equals(_themeManager.BackdropStyle, ThemeManager.BackdropCustomImage, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(_themeManager.BackgroundImagePath) &&
                            File.Exists(_themeManager.BackgroundImagePath);

        if (useCustomImg)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(Path.GetFullPath(_themeManager.BackgroundImagePath), UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                CustomBgImage.Source = bmp;
                CustomBgImage.Opacity = _themeManager.BackgroundImageOpacity;
                CustomBgImage.Visibility = Visibility.Visible;

                byte alpha = (byte)Math.Round(Math.Clamp(_themeManager.BackgroundOverlayDim, 0.0, 0.9) * 255.0);
                var scrimColor = _themeManager.IsDark
                    ? System.Windows.Media.Color.FromArgb(alpha, 0x00, 0x00, 0x00)
                    : System.Windows.Media.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);
                CustomBgOverlay.Background = new SolidColorBrush(scrimColor);
                CustomBgOverlay.Visibility = Visibility.Visible;
            }
            catch
            {
                CustomBgImage.Source = null;
                CustomBgImage.Visibility = Visibility.Collapsed;
                CustomBgOverlay.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            CustomBgImage.Source = null;
            CustomBgImage.Visibility = Visibility.Collapsed;
            CustomBgOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void OnRootNavigationLoaded(object sender, RoutedEventArgs e)
    {
        DisableOuterNavigationScrollViewer();
        NavigateTo(string.IsNullOrWhiteSpace(_vm.CurrentPageTag) ? "devices" : _vm.CurrentPageTag);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, DisableOuterNavigationScrollViewer);
    }

    private void OnNavigationNavigated(NavigationView sender, NavigatedEventArgs args)
    {
        if (args.Page is FrameworkElement fe)
        {
            fe.DataContext = _vm;
        }
        DisableOuterNavigationScrollViewer();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, DisableOuterNavigationScrollViewer);
    }

    private void DisableOuterNavigationScrollViewer()
    {
        // Disable ONLY the outer DynamicScrollViewer wrapping the presenter so Pages receive bounded height
        // and manage their own ScrollViewers cleanly. Do NOT recurse inside the Page itself.
        var outerSv = FindOuterNavigationScrollViewer();
        if (outerSv is not null)
        {
            outerSv.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            outerSv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }
    }

    public bool IsOuterContentScrollDisabled()
    {
        var outerSv = FindOuterNavigationScrollViewer();
        return outerSv is null || outerSv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled;
    }

    private ScrollViewer? FindOuterNavigationScrollViewer()
    {
        var presenter = FindDescendant<NavigationViewContentPresenter>(RootNavigation, "PART_NavigationViewContentPresenter")
                        ?? FindDescendant<NavigationViewContentPresenter>(RootNavigation, null);
        if (presenter is null) return null;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(presenter); i++)
        {
            var child = VisualTreeHelper.GetChild(presenter, i);
            if (child is ScrollViewer outerSv) return outerSv;
            if (child is not Page)
            {
                var nestedSv = FindShallowScrollViewerBeforePage(child);
                if (nestedSv is not null) return nestedSv;
            }
        }
        return null;
    }

    private static ScrollViewer? FindShallowScrollViewerBeforePage(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        if (root is Page) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var hit = FindShallowScrollViewerBeforePage(VisualTreeHelper.GetChild(root, i));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && (name is null || fe.Name == name))
            {
                return fe;
            }
            var deeper = FindDescendant<T>(child, name);
            if (deeper is not null) return deeper;
        }
        return null;
    }

    private void OnPageNavigationRequested(string pageTag)
    {
        Dispatcher.BeginInvoke(() => NavigateTo(pageTag));
    }

    private void OnThemeChangeRequested(string themeId)
    {
        _themeManager.ApplyTheme(themeId, this, persist: true);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        SourceInitialized -= OnSourceInitialized;
        RootNavigation.Loaded -= OnRootNavigationLoaded;
        RootNavigation.Navigated -= OnNavigationNavigated;
        RootNavigation.ContentOverlay = null;
        _vm.ThemeChangeRequested -= OnThemeChangeRequested;
        _vm.PageNavigationRequested -= OnPageNavigationRequested;
        _themeManager.AppearanceChanged -= OnAppearanceChanged;
        Closed -= OnWindowClosed;
    }
}
