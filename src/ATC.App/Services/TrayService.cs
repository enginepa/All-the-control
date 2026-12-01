using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ATC.App.ViewModels;
using ATC.App.Views;
using ATC.Core;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace ATC.App.Services;

/// <summary>
/// Windows 11 native Shell_NotifyIconW tray service using NOTIFYICON_VERSION_4,
/// deterministic per-path NIF_GUID, NIF_SHOWTIP, standard multi-frame DIB/PNG icon (Assets/atc.ico),
/// Win32 NativeWindow message sink (TaskbarCreated auto-recovery), and WinUI-themed ContextMenuStrip.
/// </summary>
public sealed class TrayService : IDisposable
{
    private const int WmNull = 0x0000;
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 0x101;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinSelect = 0x0400;
    private const int NinKeySelect = 0x0401;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;

    private const uint NotifyIconVersion4 = 4;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NifGuid = 0x00000020;
    private const uint NifShowTip = 0x00000080;

    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;

    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private const int SwRestore = 9;
    private const uint TrayIconId = 1001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconDataW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private sealed class TrayMessageWindow : WinForms.NativeWindow, IDisposable
    {
        private readonly Func<WinForms.Message, bool> _handler;
        private bool _disposed;

        public TrayMessageWindow(Func<WinForms.Message, bool> handler)
        {
            _handler = handler;
            CreateHandle(new WinForms.CreateParams
            {
                Caption = "ATC_TrayMessageWindow",
                Style = unchecked((int)0x80000000), // WS_POPUP (hidden)
                ExStyle = 0x00000080,               // WS_EX_TOOLWINDOW (no Alt-Tab)
            });
        }

        protected override void WndProc(ref WinForms.Message m)
        {
            if (!_disposed && _handler(m))
            {
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }

    private readonly AtcEngine _engine;
    private readonly ThemeManager _themeManager;
    private readonly LocalizationService _localization;
    private readonly Action _exitApplication;
    private readonly string? _logsDirectory;

    private readonly TrayMessageWindow _msgWindow;
    private readonly uint _taskbarCreatedMsg;
    private readonly Guid _trayGuid;
    private readonly WinForms.ContextMenuStrip _contextMenu;
    private readonly Drawing.Font _regularMenuFont;
    private readonly Drawing.Font _boldMenuFont;

    private Drawing.Icon _trayIcon;
    private bool _ownsIcon;
    private DispatcherTimer? _retryTimer;
    private int _retryAttempts;

    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private bool _shownTrayHintOnce;
    private DateTime _lastActivateUtc = DateTime.MinValue;
    private bool _disposed;

    public bool IconLoaded { get; private set; }
    public string IconSource { get; private set; } = "unknown";
    public bool IsRegistered { get; private set; }
    public bool UsedGuid { get; private set; }
    public bool IsVersion4 { get; private set; }
    public uint ProcessIntegrityRid { get; }
    public bool IsLowIntegrity => ProcessIntegrityRid is > 0 and < 0x2000;
    public Guid TrayGuid => _trayGuid;
    public string? LastError { get; private set; }

    public TrayService(
        AtcEngine engine,
        ThemeManager themeManager,
        LocalizationService localization,
        Action exitApplication,
        string? logsDirectory = null)
    {
        _engine = engine;
        _themeManager = themeManager;
        _localization = localization;
        _exitApplication = exitApplication;
        _logsDirectory = logsDirectory;

        _trayGuid = ComputeDeterministicTrayGuid();
        ProcessIntegrityRid = QueryCurrentProcessIntegrityRid();
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        _msgWindow = new TrayMessageWindow(HandleWindowMessage);

        (_trayIcon, _ownsIcon, bool loadedCustom, string iconSource) = LoadTrayIcon();
        IconLoaded = loadedCustom;
        IconSource = iconSource;

        _regularMenuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular);
        _boldMenuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold);

        _contextMenu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Font = _regularMenuFont,
            Renderer = new AtcMenuRenderer(() => _themeManager.IsDark),
        };
        _contextMenu.Opening += OnContextMenuOpening;
        RebuildContextMenu();

        RegisterTrayIcon("init");

        if (!IsRegistered && FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero)
        {
            StartRetryRegistrationTimer();
        }

        _localization.LocaleChanged += OnLocaleChanged;
    }

    public string GetDiagnosticSummary()
    {
        var iconDim = $"{_trayIcon.Width}x{_trayIcon.Height}";
        var status = IsRegistered ? "Registered" : "NotRegistered";
        var mode = UsedGuid ? $"GUID:{_trayGuid:D}" : $"uID:{TrayIconId}";
        var v4 = IsVersion4 ? "v4" : "legacy";
        var il = FormatIntegrityLabel(ProcessIntegrityRid);
        var err = string.IsNullOrWhiteSpace(LastError) ? "none" : LastError;
        return $"{status} ({v4}, {mode}, Icon={iconDim}/{IconSource}, IL={il}, Err={err})";
    }

    public string GetTrayWarningMessage()
    {
        if (IsRegistered) return string.Empty;

        bool en = string.Equals(_localization.CurrentLocale, "en_US", StringComparison.OrdinalIgnoreCase);
        if (IsLowIntegrity)
        {
            return en
                ? "Current process is running at Low Integrity Level (IL=0x1000). Windows UIPI blocks taskbar tray registration (Error 5). Copy ATC-Portable to a normal folder outside the sandboxed workspace, or set Medium integrity on ATC.App.exe. Closing the main window will exit ATC cleanly."
                : "检测到当前进程处于低完整性级别 (Low IL=0x1000)，Windows UIPI 禁止向任务栏注册托盘图标（Error 5）。请将便携包复制到普通目录运行，或对 ATC.App.exe 恢复 Medium 完整性标签；当前托盘未注册，关闭主窗口将直接退出程序，避免后台残留。";
        }

        return en
            ? "System tray icon is not currently registered. Closing the main window will exit ATC cleanly instead of staying hidden."
            : "当前系统托盘图标未注册，关闭主窗口将直接退出程序与驱动宿主，避免无法从托盘找回。";
    }

    /// <summary>
    /// Deletes any stale taskbar icon entry, reloads the DIB/PNG icon resource,
    /// re-registers with NIF_GUID + NOTIFYICON_VERSION_4, and triggers a test notification.
    /// </summary>
    public string RebuildAndTestTray()
    {
        if (_disposed) return "Disposed";

        var oldIcon = _trayIcon;
        var oldOwns = _ownsIcon;

        (_trayIcon, _ownsIcon, bool loadedCustom, string iconSource) = LoadTrayIcon();
        IconLoaded = loadedCustom;
        IconSource = iconSource;

        if (oldOwns && !ReferenceEquals(oldIcon, _trayIcon))
        {
            oldIcon.Dispose();
        }

        RegisterTrayIcon("manual_rebuild");
        if (IsRegistered)
        {
            ShowBalloon(
                "All The Control (ATC)",
                _localization.CurrentLocale == "en_US"
                    ? "System tray icon rebuilt. Click to open console or right-click for menu."
                    : "托盘图标已重建，点击可唤起主窗口，右键可打开菜单（若未外显请检查 Win11 右下角 ^ 溢出区）。",
                isWarning: false);
        }

        return GetDiagnosticSummary();
    }

    private void RegisterTrayIcon(string phase)
    {
        if (_disposed) return;

        IntPtr trayWnd = FindWindowW("Shell_TrayWnd", null);

        // Clean any stale registration left by a force-terminated previous process.
        DeleteTrayIconInternal(useGuid: true);
        DeleteTrayIconInternal(useGuid: false);

        var nid = CreateBaseNotifyIconData(useGuid: true);
        nid.uFlags = NifMessage | NifIcon | NifTip | NifGuid | NifShowTip;
        nid.uCallbackMessage = WmTrayCallback;
        nid.hIcon = _trayIcon.Handle;
        nid.szTip = "All The Control (ATC)";

        bool ok = Shell_NotifyIconW(NimAdd, ref nid);
        int guidErr = ok ? 0 : Marshal.GetLastWin32Error();
        bool usedGuid = ok;

        // Fallback without NIF_GUID if Windows 11 rejects GUID due to path binding conflict
        if (!ok)
        {
            var fallbackNid = CreateBaseNotifyIconData(useGuid: false);
            fallbackNid.uFlags = NifMessage | NifIcon | NifTip | NifShowTip;
            fallbackNid.uCallbackMessage = WmTrayCallback;
            fallbackNid.hIcon = _trayIcon.Handle;
            fallbackNid.szTip = "All The Control (ATC)";

            ok = Shell_NotifyIconW(NimAdd, ref fallbackNid);
            usedGuid = false;
            if (!ok)
            {
                int fallbackErr = Marshal.GetLastWin32Error();
                LastError = $"NIM_ADD failed (guidErr={guidErr}, fallbackErr={fallbackErr})";
            }
            else
            {
                LastError = null;
            }
        }
        else
        {
            LastError = null;
        }

        IsRegistered = ok;
        UsedGuid = usedGuid;
        IsVersion4 = false;

        if (ok)
        {
            var verNid = CreateBaseNotifyIconData(useGuid: usedGuid);
            verNid.uFlags = usedGuid ? NifGuid : 0;
            verNid.uTimeoutOrVersion = NotifyIconVersion4;
            IsVersion4 = Shell_NotifyIconW(NimSetVersion, ref verNid);
        }

        WriteDiagnosticLog(
            $"Tray[{phase}] IconLoaded={IconLoaded}({_trayIcon.Width}x{_trayIcon.Height}/{IconSource}) " +
            $"IL={FormatIntegrityLabel(ProcessIntegrityRid)} IsRegistered={IsRegistered} UsedGuid={UsedGuid} Version4={IsVersion4} " +
            $"Guid={_trayGuid:D} Shell_TrayWnd=0x{trayWnd.ToInt64():X} LastError={LastError ?? "none"}");
    }

    private void DeleteTrayIconInternal(bool useGuid)
    {
        try
        {
            var nid = CreateBaseNotifyIconData(useGuid);
            if (useGuid) nid.uFlags = NifGuid;
            Shell_NotifyIconW(NimDelete, ref nid);
        }
        catch { }
    }

    private NotifyIconDataW CreateBaseNotifyIconData(bool useGuid) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
        hWnd = _msgWindow.Handle,
        uID = TrayIconId,
        guidItem = useGuid ? _trayGuid : Guid.Empty,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private bool HandleWindowMessage(WinForms.Message m)
    {
        if (_disposed) return false;

        if (_taskbarCreatedMsg != 0 && (uint)m.Msg == _taskbarCreatedMsg)
        {
            RegisterTrayIcon("taskbar_recreated");
            return true;
        }

        if (m.Msg == WmTrayCallback)
        {
            long raw = m.LParam.ToInt64();
            int evt = unchecked((int)(raw & 0xFFFF));

            if (evt is NinSelect or NinKeySelect or WmLButtonUp or WmLButtonDblClk)
            {
                RequestShowFromTray();
                return true;
            }

            if (evt is WmContextMenu or WmRButtonUp)
            {
                ShowTrayContextMenu();
                return true;
            }
        }

        return false;
    }

    private void StartRetryRegistrationTimer()
    {
        if (System.Windows.Application.Current?.Dispatcher is null) return;
        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _retryTimer.Tick += (_, _) =>
        {
            if (_disposed || IsRegistered || _retryAttempts >= 3)
            {
                _retryTimer?.Stop();
                return;
            }
            _retryAttempts++;
            RegisterTrayIcon($"retry#{_retryAttempts}");
            if (IsRegistered)
            {
                _retryTimer?.Stop();
            }
        };
        _retryTimer.Start();
    }

    private void RequestShowFromTray()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastActivateUtc).TotalMilliseconds < 350) return;
        _lastActivateUtc = now;
        DispatchOnUi(ShowOrCreateMainWindow);
    }

    private void ShowTrayContextMenu()
    {
        if (_disposed) return;
        RebuildContextMenu();
        SetForegroundWindow(_msgWindow.Handle);
        _contextMenu.Show(WinForms.Cursor.Position);
        PostMessageW(_msgWindow.Handle, WmNull, IntPtr.Zero, IntPtr.Zero);
    }

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_disposed)
        {
            e.Cancel = true;
            return;
        }
        RebuildContextMenu();
    }

    private void OnLocaleChanged(string _)
    {
        DispatchOnUi(() =>
        {
            if (!_disposed && !_contextMenu.Visible)
            {
                RebuildContextMenu();
            }
        });
    }

    private void RebuildContextMenu()
    {
        if (_disposed) return;

        bool isDark = _themeManager.IsDark;
        Drawing.Color bg = isDark ? Drawing.Color.FromArgb(32, 32, 32) : Drawing.Color.FromArgb(249, 249, 249);
        Drawing.Color fg = isDark ? Drawing.Color.FromArgb(243, 243, 243) : Drawing.Color.FromArgb(26, 26, 26);

        _contextMenu.SuspendLayout();
        _contextMenu.Items.Clear();
        _contextMenu.BackColor = bg;
        _contextMenu.ForeColor = fg;

        var openItem = new WinForms.ToolStripMenuItem(_localization["tray.open_console"])
        {
            Font = _boldMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        openItem.Click += (_, _) => DispatchOnUi(ShowOrCreateMainWindow);
        _contextMenu.Items.Add(openItem);

        var refreshItem = new WinForms.ToolStripMenuItem(_localization["tray.refresh_all"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        refreshItem.Click += (_, _) => _ = _engine.RefreshAllDevicesAsync();
        _contextMenu.Items.Add(refreshItem);

        _contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        var themeMenu = new WinForms.ToolStripMenuItem(_localization["tray.theme"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        themeMenu.DropDown.BackColor = bg;
        themeMenu.DropDown.ForeColor = fg;
        foreach (var theme in _themeManager.AvailableThemes)
        {
            var tid = theme.Id;
            var item = new WinForms.ToolStripMenuItem(theme.DisplayName)
            {
                Checked = string.Equals(_themeManager.ActiveThemeId, tid, StringComparison.OrdinalIgnoreCase),
                Font = _regularMenuFont,
                BackColor = bg,
                ForeColor = fg,
            };
            item.Click += (_, _) => DispatchOnUi(() => _themeManager.ApplyTheme(tid, _window, persist: true));
            themeMenu.DropDownItems.Add(item);
        }
        _contextMenu.Items.Add(themeMenu);

        var langMenu = new WinForms.ToolStripMenuItem(_localization["tray.language"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        langMenu.DropDown.BackColor = bg;
        langMenu.DropDown.ForeColor = fg;
        foreach (var loc in _localization.AvailableLocales)
        {
            var code = loc.Code;
            var item = new WinForms.ToolStripMenuItem(loc.DisplayName)
            {
                Checked = string.Equals(_localization.CurrentLocale, code, StringComparison.OrdinalIgnoreCase),
                Font = _regularMenuFont,
                BackColor = bg,
                ForeColor = fg,
            };
            item.Click += (_, _) => DispatchOnUi(() => _localization.SetLocale(code, persist: true));
            langMenu.DropDownItems.Add(item);
        }
        _contextMenu.Items.Add(langMenu);

        _contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        var exitItem = new WinForms.ToolStripMenuItem(_localization["tray.exit"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        exitItem.Click += (_, _) => DispatchOnUi(_exitApplication);
        _contextMenu.Items.Add(exitItem);

        _contextMenu.ResumeLayout();
    }

    public void ShowOrCreateMainWindow()
    {
        if (_disposed) return;

        if (_window is null)
        {
            _viewModel = new MainViewModel(
                _engine,
                _themeManager,
                _localization,
                _exitApplication,
                RebuildAndTestTray,
                GetDiagnosticSummary,
                GetTrayWarningMessage);
            _window = new MainWindow(_viewModel, _themeManager);
            _window.Closed += OnMainWindowClosed;
            _themeManager.ApplyTheme(_themeManager.ActiveThemeId, _window, persist: false);
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Show();
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SwRestore);
        }

        _window.Topmost = true;
        _window.Topmost = false;
        _window.Activate();

        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    public void ShowBalloon(string title, string message, bool isWarning = false)
    {
        if (_disposed || !IsRegistered) return;
        DispatchOnUi(() =>
        {
            if (_disposed || !IsRegistered) return;
            try
            {
                var nid = CreateBaseNotifyIconData(UsedGuid);
                nid.uFlags = NifInfo | (UsedGuid ? NifGuid : 0);
                nid.szInfoTitle = Truncate(string.IsNullOrEmpty(title) ? "All The Control (ATC)" : title, 63);
                nid.szInfo = Truncate(message ?? string.Empty, 255);
                nid.dwInfoFlags = isWarning ? NiifWarning : NiifInfo;
                Shell_NotifyIconW(NimModify, ref nid);
            }
            catch { }
        });
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (_window is not null)
        {
            _window.Closed -= OnMainWindowClosed;
            _window.DataContext = null;
            _window.Content = null;
            _window = null;
        }

        _viewModel?.Dispose();
        _viewModel = null;

        bool exitOnClose = string.Equals(
            _engine.Database.GetSetting("close_window_behavior"),
            "exit",
            StringComparison.OrdinalIgnoreCase);

        if (!_disposed && (!IsRegistered || exitOnClose))
        {
            WriteDiagnosticLog(exitOnClose
                ? "Tray[close_action] User configured close_window_behavior=exit; exiting ATC cleanly."
                : "Tray[close_guard] Tray icon is not registered; exiting ATC cleanly on MainWindow close.");
            DispatchOnUi(_exitApplication);
            return;
        }

        if (!_disposed && !_shownTrayHintOnce)
        {
            _shownTrayHintOnce = true;
            ShowBalloon("All The Control (ATC)", "已最小化到系统托盘后台守护；右键托盘图标可彻底退出。", isWarning: false);
        }

        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _retryTimer?.Stop();
        _retryTimer = null;
        _localization.LocaleChanged -= OnLocaleChanged;

        if (_window is not null)
        {
            _window.Closed -= OnMainWindowClosed;
            _window.Close();
            _window = null;
        }
        _viewModel?.Dispose();
        _viewModel = null;

        if (IsRegistered)
        {
            DeleteTrayIconInternal(UsedGuid);
            IsRegistered = false;
        }

        _contextMenu.Opening -= OnContextMenuOpening;
        _contextMenu.Dispose();
        _regularMenuFont.Dispose();
        _boldMenuFont.Dispose();
        _msgWindow.Dispose();

        if (_ownsIcon)
        {
            _trayIcon.Dispose();
        }
    }

    private static Guid ComputeDeterministicTrayGuid()
    {
        var identity = Environment.ProcessPath ?? AppContext.BaseDirectory;
        try
        {
            identity = Path.GetFullPath(identity).ToLowerInvariant();
        }
        catch { }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("ATC.TrayIcon.v4|" + identity));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static (Drawing.Icon Icon, bool Owns, bool LoadedCustom, string Source) LoadTrayIcon()
    {
        int targetW = Math.Max(16, GetSystemMetrics(SmCxSmIcon));
        int targetH = Math.Max(16, GetSystemMetrics(SmCySmIcon));
        var targetSize = new Drawing.Size(targetW, targetH);

        try
        {
            using var embeddedStream = typeof(TrayService).Assembly.GetManifestResourceStream("ATC.App.Assets.atc.ico");
            if (embeddedStream is not null)
            {
                using var ms = new MemoryStream();
                embeddedStream.CopyTo(ms);
                ms.Position = 0;
                return (new Drawing.Icon(ms, targetSize), true, true, "embedded");
            }
        }
        catch { }

        foreach (var uriString in new[]
        {
            "pack://application:,,,/ATC.App;component/Assets/atc.ico",
            "pack://application:,,,/Assets/atc.ico",
        })
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri(uriString, UriKind.Absolute));
                if (info?.Stream is not null)
                {
                    using var resStream = info.Stream;
                    using var ms = new MemoryStream();
                    resStream.CopyTo(ms);
                    ms.Position = 0;
                    return (new Drawing.Icon(ms, targetSize), true, true, "pack");
                }
            }
            catch { }
        }

        try
        {
            var diskIco = Path.Combine(AppContext.BaseDirectory, "Assets", "atc.ico");
            if (File.Exists(diskIco))
            {
                return (new Drawing.Icon(diskIco, targetSize), true, true, "disk");
            }
        }
        catch { }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var extracted = Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return (extracted, true, true, "exe");
                }
            }
        }
        catch { }

        return (Drawing.SystemIcons.Application, false, false, "system");
    }

    private static string Truncate(string s, int maxLen) =>
        string.IsNullOrEmpty(s) ? string.Empty : (s.Length <= maxLen ? s : s[..maxLen]);

    private static uint QueryCurrentProcessIntegrityRid()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        IntPtr hToken = IntPtr.Zero;
        try
        {
            const uint TokenQuery = 0x0008;
            const int TokenIntegrityLevel = 25;
            if (!OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle, TokenQuery, out hToken))
            {
                return 0;
            }
            GetTokenInformation(hToken, TokenIntegrityLevel, IntPtr.Zero, 0, out int len);
            if (len <= 0) return 0;
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetTokenInformation(hToken, TokenIntegrityLevel, buf, len, out _))
                {
                    return 0;
                }
                IntPtr pSid = Marshal.ReadIntPtr(buf);
                if (pSid == IntPtr.Zero) return 0;
                byte subCount = Marshal.ReadByte(GetSidSubAuthorityCount(pSid));
                if (subCount == 0) return 0;
                return unchecked((uint)Marshal.ReadInt32(GetSidSubAuthority(pSid, (uint)(subCount - 1))));
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
        }
    }

    private static string FormatIntegrityLabel(uint rid) => rid switch
    {
        0 => "Unknown",
        < 0x1000 => $"Untrusted(0x{rid:X})",
        < 0x2000 => $"Low(0x{rid:X})",
        < 0x3000 => $"Medium(0x{rid:X})",
        < 0x4000 => $"High(0x{rid:X})",
        _ => $"System(0x{rid:X})",
    };

    private static void DispatchOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void WriteDiagnosticLog(string line)
    {
        if (string.IsNullOrWhiteSpace(_logsDirectory)) return;
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            var logPath = Path.Combine(_logsDirectory, "app.log");
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private sealed class AtcMenuColorTable(Func<bool> isDark) : WinForms.ProfessionalColorTable
    {
        private bool Dark => isDark();
        private Drawing.Color Bg => Dark ? Drawing.Color.FromArgb(32, 32, 32) : Drawing.Color.FromArgb(249, 249, 249);
        private Drawing.Color Hover => Dark ? Drawing.Color.FromArgb(46, 46, 46) : Drawing.Color.FromArgb(232, 232, 232);
        private Drawing.Color Border => Dark ? Drawing.Color.FromArgb(56, 56, 56) : Drawing.Color.FromArgb(212, 212, 212);

        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Border;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => Bg;
        public override Drawing.Color CheckBackground => Hover;
        public override Drawing.Color CheckSelectedBackground => Hover;
        public override Drawing.Color CheckPressedBackground => Hover;
    }

    private sealed class AtcMenuRenderer(Func<bool> isDark)
        : WinForms.ToolStripProfessionalRenderer(new AtcMenuColorTable(isDark))
    {
        private Drawing.Color ForegroundColor =>
            isDark() ? Drawing.Color.FromArgb(243, 243, 243) : Drawing.Color.FromArgb(26, 26, 26);

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = ForegroundColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = ForegroundColor;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var rect = e.ImageRectangle;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Drawing.Pen(ForegroundColor, 1.8f);
            float cx = rect.Left + rect.Width * 0.5f;
            float cy = rect.Top + rect.Height * 0.52f;
            g.DrawLines(pen, [
                new Drawing.PointF(cx - 4f, cy),
                new Drawing.PointF(cx - 1.2f, cy + 3.2f),
                new Drawing.PointF(cx + 4.5f, cy - 3.2f),
            ]);
        }
    }
}
