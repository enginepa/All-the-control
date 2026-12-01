# AGENTS.md — All The Control (ATC)

## 1. 技术栈与目录结构

- **技术栈**：C# (`.NET 8`) + WPF + `WPF-UI 4.0.2`（Windows 11 深色/浅色 Mica）。
- **分发方式**：绿色便携（Framework-Dependent，依赖本机 .NET 8 Desktop Runtime，禁用 `PublishTrimmed`），输出目录 `publish/ATC-Portable/`，入口 [start.bat](start.bat)。
- **托盘常驻**：`System.Windows.Forms.NotifyIcon` + 深浅色自适应 `ContextMenuStrip` + 嵌入多分辨率图标 `src/ATC.App/Assets/atc.ico`（同时为 `<ApplicationIcon>`）。关闭主窗口时销毁 `MainWindow` 与 `MainViewModel`，后台仅保留 `ATC.Core` 与托盘；点击托盘按需重建窗口并 `SetForegroundWindow` 拉起前台。

```text
ATC.sln
├── src/ATC.Sdk/           # 公共契约、Manifest v2.0、[AtcPlugin] 注册表、Named Pipe JSON-RPC 2.0、Seqlock SHM
├── src/ATC.Core/          # AtcEngine、DeviceBroker（多模状态机）、HostProcessScheduler、AutomationEngine、TcpListener WebSocket + HTTP REST 网关、SQLite、EcoFlowCloudClient
├── src/ATC.Host.Common/   # 宿主公共 Runner
├── src/ATC.Host.x64/      # 64 位驱动宿主（EcoFlow WinRT BLE + Secp160r1/Protobuf；LANGTU Win32 HID + RGB/宏）
├── src/ATC.Host.x86/      # 32 位驱动宿主（INPHIC x86 原生 DLL P/Invoke）
├── src/ATC.App/           # WPF-UI 桌面控制台、TrayService、ThemeManager、LocalizationService、EcoFlowAccountWindow、PowerCountdownWindow
├── tests/ATC.Tests/       # 集成与 UI 测试、实机只读探测、UI 逐页截图与可视树审计
├── plugins/               # 3 插件声明式清单、13 型号配置、多语言与原生库（按私有库隔离）
├── locales/               # 主程序多语言字典（zh_CN.json / en_US.json）
├── docs/                  # 架构文档、PLUGIN_SPEC.md、插件开发与逆向 Prompt
└── scripts/publish-portable.ps1  # 便携包发布脚本（保留 publish/ATC-Portable/data/）
```

---

## 2. 执行规约

1. **直接结束运行中的 ATC 进程，无需询问**：编译、测试或发布前可直接强杀残留进程。
   ```powershell
   Get-Process -Name ATC.App, ATC.Host.x64, ATC.Host.x86 -ErrorAction SilentlyContinue | Stop-Process -Force
   ```
2. **修改 UI 必须看图验收**：凡修改 XAML、主题、布局或展示逻辑，交付前必须运行 `--capture-ui <dir>`，用 `read_file` 逐张检查导出的 PNG 与 `ui_audit.json` 后再汇报。
3. **测试隔离真实数据**：所有测试、`--real-hardware-probe`、`--capture-ui` 必须使用临时 `data` 目录，不修改或删除 `data/plugins/ecoflow.delta3/account.json`、`data/devices.db` 或 `publish/ATC-Portable/data/atc.db`。
4. **实机探测严格只读**：`--real-hardware-probe` 仅执行 `Init -> PollStatus -> RefreshAsync -> Shutdown`，禁止写入设备配置或触发系统电源动作。
5. **隐私与安全**：`data/`（仅保留 `data/.gitkeep`）、`**/account.json`、`*.db*`、`publish/` 均受 `.gitignore` 保护，严禁提交；不绕过 EcoFlow 登录 CAPTCHA。

---

## 3. 构建、测试与发布命令

> 受限环境下运行 MSBuild 需设置临时 `DOTNET_CLI_HOME` / `NUGET_PACKAGES` 并附加 `-m:1 --disable-build-servers`。

```powershell
# 编译 + 7 项集成测试（预期输出 DOTNET_ALL_TESTS_PASSED）
dotnet build d:\TAMP\control\ATC.sln --no-restore -m:1 --disable-build-servers
& 'C:\Program Files\dotnet\dotnet.exe' exec d:\TAMP\control\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll

# UI 逐页截图与可视树审计（14 张 PNG + ui_audit.json，预期输出 UI_CAPTURE_PASSED）
& 'C:\Program Files\dotnet\dotnet.exe' exec d:\TAMP\control\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --capture-ui <outputDir>

# 实机只读探测（本机参考设备：EcoFlow DELTA 3 / INPHIC IN9 PRO / LANGTU-L1 K600T）
& 'C:\Program Files\dotnet\dotnet.exe' exec d:\TAMP\control\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --real-hardware-probe

# 发布绿色便携包（自动保留 publish\ATC-Portable\data\）
powershell -ExecutionPolicy Bypass -File d:\TAMP\control\scripts\publish-portable.ps1 -Configuration Release -NoRestore
```

---

## 4. 关键技术注意点

- **WinForms 共存**：`ATC.App.csproj` 与 `ATC.Tests.csproj` 启用 `<UseWindowsForms>true</UseWindowsForms>` 时保留 `<Using Remove="System.Windows.Forms" />` 和 `<Using Remove="System.Drawing" />`；托盘图标从嵌入资源 `MemoryStream` 构造 `System.Drawing.Icon`，不要用 `Bitmap.GetHicon()`。
- **跨程序集图标 URI**：XAML 引用图标必须写 `pack://application:,,,/ATC.App;component/Assets/atc.ico`，确保 `ATC.Tests` 加载 `ATC.App` 窗口时不报资源缺失。
- **WPF-UI 主题与滚动**：主题切换仅调用全局 `ApplicationThemeManager.Apply(appTheme, WindowBackdropType.Mica, ...)`，不对单个 `Window` 调用以免覆盖全局字典；`MainWindow.DisableOuterNavigationScrollViewer()` 仅禁用外层 `DynamicScrollViewer`，由各 Page 内部 `ScrollViewer` 负责滚动。
- **回环代理与测试隔离**：本机系统代理会拦截 `localhost`，HTTP/WS 测试客户端需设置 `UseProxy = false` / `ws.Options.Proxy = null`；UI 截图模式需在临时 `data/plugins/ecoflow.delta3/account.json` 写入脱敏 mock，防止 `EcoFlowAccountStore.Load` 回退读取仓库 `data/`。
- **托盘诊断**：Windows 11 新应用托盘图标默认收纳在 `^` 溢出区，启动注册状态记录在 `data/logs/app.log`。

---


**Git 状态**：本地 `main` 分支（`87409af`），未关联远端；工作区待提交 `tests/ATC.Tests/UiCaptureRunner.cs`、`tests/ATC.Tests/Program.cs` 与本文件。

### 功能与稳定性
- **[P0 #1] 网关配置校验与崩溃**：`AsyncRelayCommand.Execute` 为无 `catch` 的 `async void`，非法 IP/占用端口会直接闪退，且 `AtcEngine.UpdateGatewaySettingsAsync` 在重启成功前就写入 SQLite。
- **[P0 #2] UPS 预设通配误触发**：`AddUpsPresets()` 默认 `DeviceId="*"`，无线鼠标低电量会触发电脑休眠/关机；应绑定到电源类设备或让用户选择目标。
- **[P0 #3] BLE 失联误判**：`AtcEngine` 未给 `Broker.IsHostActiveChecker` 接线，BLE 连接态停止广播后会循环重连。
- **[P1 #4] 遥测覆盖原始配置编辑**：`OnDeviceUpdated` 每次调用 `LoadRawConfigForSelected()`，打断 Tab 3 编辑。
- **[P1 #5] 遥测弹回未应用控件**：`ControlItemViewModel.SyncFromHardware` 缺 `IsDirty` 保护。
- **[P1 #6] 滑块未按步进吸附**：`ControlPage.xaml` 滑块缺 `TickFrequency` / `IsSnapToTickEnabled`。
- **[P1 #7] 遥测列表重建抖动**：`RebuildSelectedDeviceMetrics` 每次 `Clear()` 导致长列表滚动跳动，应按 `Key` 就地更新。
- **[P1 #8] 自动化构建器能力缺失**：前端未暴露后端已支持的 `ActionKind.SetDeviceControl` 与 `Conditions`，且日志直接显示 UTC 时间。
- **[P1 #9] 键位与宏未回显已保存项**：切换设备总是重置回默认预设。
- **[P2 #10] 单实例二次启动**：应唤醒托盘中的已有主窗口，而非仅弹 `MessageBox`。
- **[P2 #11] 英文硬编码与托盘主题同步**：`DeviceCardViewModel` / `MainViewModel` 残留中文硬编码；`ThemeManager` 缺 `ThemeChanged` 事件同步设置页开关。
- **[P2 #12] 细节缺陷**：状态栏 `WS: 0` 无实时更新；`DeviceBroker` 在 `Catalog.Scan` 之前加载导致离线设备缺 `Controls`；删除/忽略缺二次确认；`PowerCountdownWindow` 点 `X` 关闭未取消倒计时。

### 视觉验收（`--capture-ui` 核对）
- **[V1]** `ControlPage` Tab 3 左右卡片与狼途右侧遥测卡缺 `VerticalContentAlignment="Stretch"`，内容垂直居中悬空且 JSON 框被压扁。
- **[V2]** `InstancesPage` 默认 `ListBoxItem` 选中蓝底叠浅蓝字（`running / Online`），对比度极差。
- **[V3]** 键位映射下拉框列宽 `165` 导致 `BTN_BACKWARD` 截断为 `BTN_BACKWAR`。
- **[V4]** 浅色模式 `Danger` 红色按钮为黑字配亮红，应与深色模式白字统一。
- **[V5]** 自动化构建区 8 个输入框缺少字段标签，有默认值时无法分辨含义。
- **[V6]** `DevicesPage` 卡片宽 `365` 在 1280px 窗口下 2+1 换行右侧空洞，且无电池设备仍显示空 `ProgressBar`。
- **[V7]** 英菲克鼠标遥测含未汉化重复项 `dpi`（与 `active_dpi` 重复），滑块数值列宽 `46` 显示 5 位 DPI 偏挤。
- **[V8]** 设置页“应用监听配置”按钮未与输入框对齐；`PowerCountdownWindow` 存在红叉+`⚠`双图标且缺标题栏图标。
