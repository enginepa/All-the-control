using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ATC.App.ViewModels;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;

namespace ATC.App.Views.Pages;

public partial class DevicesPage : Page
{
    public DevicesPage()
    {
        InitializeComponent();
    }

    private void OnCardMoreClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor ||
            anchor.Tag is not DeviceCardViewModel card ||
            DataContext is not MainViewModel vm)
        {
            return;
        }

        var menu = new ContextMenu();

        // 1. Assign to Custom Group submenu
        var groupMenu = new System.Windows.Controls.MenuItem { Header = vm.L["devices.menu_group"] };
        var noneItem = new System.Windows.Controls.MenuItem
        {
            Header = vm.L["devices.menu_group_none"],
            IsCheckable = true,
            IsChecked = string.IsNullOrWhiteSpace(card.GroupId),
        };
        noneItem.Click += (_, _) => vm.AssignDeviceToGroup(card.LogicalDeviceId, null);
        groupMenu.Items.Add(noneItem);

        foreach (var grp in vm.DeviceGroups.Where(g => !g.IsAllTab))
        {
            var gId = grp.Id;
            var gItem = new System.Windows.Controls.MenuItem
            {
                Header = grp.Name,
                IsCheckable = true,
                IsChecked = string.Equals(card.GroupId, gId, StringComparison.OrdinalIgnoreCase),
            };
            gItem.Click += (_, _) => vm.AssignDeviceToGroup(card.LogicalDeviceId, gId);
            groupMenu.Items.Add(gItem);
        }
        menu.Items.Add(groupMenu);

        // 2. Preferred Transport submenu
        var transportMenu = new System.Windows.Controls.MenuItem { Header = vm.L["devices.menu_transport"] };
        foreach (TransportPreference pref in Enum.GetValues(typeof(TransportPreference)))
        {
            var p = pref;
            var prefKey = p switch
            {
                TransportPreference.Auto => "transport.pref.auto",
                TransportPreference.Wired => "transport.pref.wired",
                TransportPreference.UsbHid => "transport.pref.usb_hid",
                TransportPreference.Dongle24G => "transport.pref.dongle_24g",
                TransportPreference.BluetoothHid => "transport.pref.bluetooth_hid",
                TransportPreference.Ble => "transport.pref.ble",
                _ => p.ToString(),
            };
            var tItem = new System.Windows.Controls.MenuItem
            {
                Header = vm.L[prefKey],
                IsCheckable = true,
                IsChecked = card.PreferredTransport == p,
            };
            tItem.Click += (_, _) => card.PreferredTransport = p;
            transportMenu.Items.Add(tItem);
        }
        menu.Items.Add(transportMenu);

        menu.Items.Add(new Separator());

        // 3. Manual Merge / Split Logical Device
        var mergeMenu = new System.Windows.Controls.MenuItem { Header = vm.L["devices.menu_merge"] };
        var candidates = vm.GetMergeCandidatesFor(card);
        if (candidates.Count == 0)
        {
            mergeMenu.Items.Add(new System.Windows.Controls.MenuItem
            {
                Header = vm.L["devices.menu_merge_empty"],
                IsEnabled = false,
            });
        }
        else
        {
            foreach (var target in candidates)
            {
                var targetId = target.LogicalDeviceId;
                var mItem = new System.Windows.Controls.MenuItem
                {
                    Header = $"{target.DisplayName} ({target.ActiveTransportText})",
                };
                mItem.Click += async (_, _) => await vm.MergeDevicesAsync(card.LogicalDeviceId, targetId);
                mergeMenu.Items.Add(mItem);
            }
        }
        menu.Items.Add(mergeMenu);

        var splitItem = new System.Windows.Controls.MenuItem
        {
            Header = vm.L["devices.menu_split"],
            IsEnabled = card.CanSplit,
        };
        splitItem.Click += async (_, _) => await vm.SplitDeviceAsync(card.LogicalDeviceId);
        menu.Items.Add(splitItem);

        menu.Items.Add(new Separator());

        // 4. Disconnect / Reconnect
        if (card.IsDisconnected)
        {
            var reconnectItem = new System.Windows.Controls.MenuItem { Header = vm.L["devices.btn_reconnect"] };
            reconnectItem.Click += async (_, _) => await card.ReconnectCommand.ExecuteAsync();
            menu.Items.Add(reconnectItem);
        }
        else
        {
            var disconnectItem = new System.Windows.Controls.MenuItem { Header = vm.L["devices.btn_disconnect"] };
            disconnectItem.Click += async (_, _) => await card.DisconnectCommand.ExecuteAsync();
            menu.Items.Add(disconnectItem);
        }

        menu.Items.Add(new Separator());

        // 5. Delete & Delete+Ignore with confirmation dialogs
        var deleteItem = new System.Windows.Controls.MenuItem { Header = vm.L["devices.btn_delete"] + "..." };
        deleteItem.Click += async (_, _) =>
        {
            var msg = vm.L["devices.confirm_delete_msg"].Replace("{name}", card.DisplayName, StringComparison.Ordinal);
            var confirm = System.Windows.MessageBox.Show(
                Window.GetWindow(this),
                msg,
                vm.L["devices.confirm_delete_title"],
                System.Windows.MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm == System.Windows.MessageBoxResult.Yes)
            {
                await card.DeleteCommand.ExecuteAsync();
            }
        };
        menu.Items.Add(deleteItem);

        var deleteIgnoreItem = new System.Windows.Controls.MenuItem { Header = vm.L["devices.btn_delete_ignore"] + "..." };
        deleteIgnoreItem.Click += async (_, _) =>
        {
            var msg = vm.L["devices.confirm_delete_ignore_msg"].Replace("{name}", card.DisplayName, StringComparison.Ordinal);
            var confirm = System.Windows.MessageBox.Show(
                Window.GetWindow(this),
                msg,
                vm.L["devices.confirm_delete_ignore_title"],
                System.Windows.MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm == System.Windows.MessageBoxResult.Yes)
            {
                await card.DeleteAndIgnoreCommand.ExecuteAsync();
            }
        };
        menu.Items.Add(deleteIgnoreItem);

        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnCreateGroupClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var name = PromptGroupName(vm.L["devices.group_new"], string.Empty);
        if (!string.IsNullOrWhiteSpace(name))
        {
            vm.CreateDeviceGroup(name);
        }
    }

    private void OnRenameGroupClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedDeviceGroup is not { IsAllTab: false } grp) return;
        var name = PromptGroupName(vm.L["devices.group_rename"], grp.Name);
        if (!string.IsNullOrWhiteSpace(name))
        {
            vm.RenameDeviceGroup(grp.Id, name);
        }
    }

    private void OnDeleteGroupClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedDeviceGroup is not { IsAllTab: false } grp) return;
        var confirm = System.Windows.MessageBox.Show(
            Window.GetWindow(this),
            $"确定要删除分组「{grp.Name}」吗？\n\n分组内设备不会被删除，仍可在「{vm.L["devices.group_all"]}」中查看。",
            vm.L["devices.group_delete"],
            System.Windows.MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm == System.Windows.MessageBoxResult.Yes)
        {
            vm.DeleteDeviceGroup(grp.Id);
        }
    }

    private string? PromptGroupName(string title, string initialValue)
    {
        var box = new Wpf.Ui.Controls.TextBox
        {
            Text = initialValue,
            PlaceholderText = "例如：桌面外设 / 储能电源 / 客厅设备",
            Margin = new Thickness(0, 8, 0, 14),
        };
        string? result = null;

        var dialog = new FluentWindow
        {
            Title = title,
            Width = 380,
            Height = 190,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            WindowBackdropType = WindowBackdropType.Mica,
            WindowCornerPreference = WindowCornerPreference.Round,
        };

        var okBtn = new Wpf.Ui.Controls.Button
        {
            Content = "确定",
            Appearance = ControlAppearance.Primary,
            IsDefault = true,
            MinWidth = 84,
            Margin = new Thickness(8, 0, 0, 0),
        };
        okBtn.Click += (_, _) =>
        {
            result = box.Text.Trim();
            dialog.DialogResult = true;
            dialog.Close();
        };

        var cancelBtn = new Wpf.Ui.Controls.Button
        {
            Content = "取消",
            Appearance = ControlAppearance.Secondary,
            IsCancel = true,
            MinWidth = 84,
        };
        cancelBtn.Click += (_, _) =>
        {
            dialog.DialogResult = false;
            dialog.Close();
        };

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(okBtn);

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
        });
        root.Children.Add(box);
        root.Children.Add(btnPanel);

        dialog.Content = root;
        dialog.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };

        return dialog.ShowDialog() == true ? result : null;
    }
}
