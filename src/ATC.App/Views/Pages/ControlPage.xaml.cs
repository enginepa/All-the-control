using System.Windows;
using System.Windows.Controls;
using ATC.App.ViewModels;
using ATC.Sdk.Models;

namespace ATC.App.Views.Pages;

public partial class ControlPage : Page
{
    public ControlPage()
    {
        InitializeComponent();
    }

    private async void OnPushRgbFrameClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var bytes = RgbMatrixCanvas.BuildRgb888Bytes();
            await vm.PushRgbFrameAsync(RgbMatrixCanvas.Columns, RgbMatrixCanvas.Rows, ColorFormat.Rgb888, bytes);
        }
    }
}
