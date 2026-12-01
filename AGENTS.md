# AGENTS.md — All The Control (ATC) 基座主仓库 (`main\`)

> 顶层工作区职责边界详见 [../AGENTS.md](../AGENTS.md)；独立硬件插件工程规范详见 [../plugins/AGENTS.md](../plugins/AGENTS.md)。

## 1. 技术栈与目录结构

- **技术栈**：纯原生 C# (`.NET 8`) + WPF + `WPF-UI 4.0.2`（Windows 11 深色/浅色 Mica）。
- **架构设计**：软件即基座，驱动即实例。`main\` 仅保留通用基座、双架构宿主进程、桌面 UI 框架与测试用 `SimulatedDemoAdapter`，所有硬件驱动与厂商扩展界面均以独立插件工程存放在同级 `..\plugins\` 中，由运行时动态加载。
- **动态插件加载**：`ATC.Sdk` 提供 `PluginAssemblyLoadContext` 与 `PluginAssemblyLoader`；`ATC.Host.x64` / `ATC.Host.x86` 按 `manifest.json` 的 `entry_assembly` 动态加载外部驱动 `.dll`、扫描 `[AtcPlugin]` 并按架构解析 `native/x64` 或 `native/x86` 原生库；`ATC.App` 通过 `IPluginWindowHostContext` 与 `PluginWindowRegistry` 动态加载 `ui_windows[*].assembly` 中的 `[AtcPluginWindow]` 扩展窗口。
- **分发方式**：绿色便携（Framework-Dependent，依托本机 .NET 8 Desktop Runtime，完整保留反射元数据），本地发布脚本输出至 `publish/ATC-Portable/` 并可同步部署至 `D:\AppSuite\ATC-Portable`。
- **界面信息架构**：一级导航包含设备总览（自定义分组选项卡、精简双操作卡片、`···` 溢出菜单与手动合并/拆分）、设备控制（插件自管选项卡与外层默认折叠遥测抽屉）、支持设备（按品牌/按插件 Master-Detail 目录与插件统一扩展入口）、自动化（联动规则构建与编辑）与设置（5 种窗口背景样式、桌面行为偏好及默认折叠的高级网关）；驱动宿主实例监视器由开发者模式控制显隐。
- **托盘常驻与单实例唤醒**：基于原生 Win32 `Shell_NotifyIconW`（`NOTIFYICON_VERSION_4` + 确定性 `NIF_GUID`）+ 嵌入多分辨率标准 DIB32/PNG 图标 `src/ATC.App/Assets/atc.ico` + 自适应深浅色托盘菜单。关闭主窗口时释放 `MainWindow` 与 `MainViewModel`，后台常驻 `ATC.Core` 与托盘；二次启动通过命名事件 `EventWaitHandle` 直接唤醒并置顶已有主窗口。

```text
main/
├── ATC.sln
├── src/
│   ├── ATC.Sdk/           # 公共契约、Manifest v2.0、[AtcPlugin]/[AtcPluginWindow]、PluginAssemblyLoadContext、Named Pipe JSON-RPC 2.0、Seqlock SHM
│   ├── ATC.Core/          # AtcEngine、DeviceBroker（多模状态机）、HostProcessScheduler、AutomationEngine、HTTP REST + WebSocket 网关、SQLite
│   ├── ATC.Host.Common/   # 宿主公共 Runner 与测试用 SimulatedDemoAdapter
│   ├── ATC.Host.x64/      # 64 位通用驱动宿主（动态加载 x64 外部插件程序集）
│   ├── ATC.Host.x86/      # 32 位通用驱动宿主（动态加载 x86 外部插件程序集与 32 位原生 DLL）
│   └── ATC.App/           # WPF-UI 桌面控制台、PluginWindowRegistry、TrayService、ThemeManager、LocalizationService、PowerCountdownWindow
├── tests/ATC.Tests/       # 集成与 UI 测试、实机只读探测、UI 逐页截图与可视树审计
├── locales/               # 主程序多语言字典（zh_CN.json / en_US.json）
└── docs/                  # 架构文档、PLUGIN_SPEC.md 与插件开发指南
```

---

## 2. 执行规约

1. **构建前清理残留进程**：编译、测试或发布前直接结束运行中的 ATC 进程，确保输出目录畅通无锁。
   ```powershell
   Get-Process -Name ATC.App, ATC.Host.x64, ATC.Host.x86 -ErrorAction SilentlyContinue | Stop-Process -Force
   ```
2. **界面变更看图验收**：凡调整 XAML、主题、布局或展示逻辑，交付前均运行 `--capture-ui <dir>`，使用 `read_file` 逐张核对导出的 PNG 截图与 `ui_audit.json`。
3. **测试使用独立临时数据目录与隔离注册表**：集成测试、`--real-hardware-probe` 与 `--capture-ui` 统一使用临时 `data` 目录并设置 `DesktopPreferencesService.AllowRegistryWrites = false`，保护真实用户的 `data/`、`publish/ATC-Portable/data/` 与本机开机自启注册表项完整稳定。
4. **实机探测保持只读查询**：`--real-hardware-probe` 严格执行 `Init -> PollStatus -> RefreshAsync -> Shutdown`，安全验证真实硬件发现与遥测链路。
5. **仓库内容保持纯净**：`.gitignore` 清晰隔离 `data/`、`/plugins/`、`/scripts/`、`*.ps1`、`/start.bat`、`publish/`、`*.db*` 与 `**/account.json`，确保 Git 仓库专注追踪基座代码与文档。

---

## 3. 构建、测试与验证命令

> 受限环境下运行 MSBuild 时，设置临时 `DOTNET_CLI_HOME` / `NUGET_PACKAGES` 并附加 `-m:1 --disable-build-servers`。

```powershell
# 1. 编译纯净基座解决方案
dotnet build D:\Project\allthecontrol\main\ATC.sln --no-restore -m:1 --disable-build-servers

# 2. 编译同级独立插件解决方案（产出各插件 bin/*.dll 与 ui/*.dll）
dotnet build D:\Project\allthecontrol\plugins\ATC.Plugins.sln --no-restore -m:1 --disable-build-servers

# 3. 运行全量 11 项集成测试（预期输出 DOTNET_ALL_TESTS_PASSED）
& 'C:\Program Files\dotnet\dotnet.exe' exec D:\Project\allthecontrol\main\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll

# 4. UI 逐页截图与可视树审计（28 张 PNG + ui_audit.json，预期输出 UI_CAPTURE_PASSED）
& 'C:\Program Files\dotnet\dotnet.exe' exec D:\Project\allthecontrol\main\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --capture-ui <outputDir>

# 5. 实机只读探测（自动向上探测同级 ..\plugins\ 并动态加载外部插件程序集）
& 'C:\Program Files\dotnet\dotnet.exe' exec D:\Project\allthecontrol\main\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --real-hardware-probe

# 6. 发布最新绿色便携包并同步部署至日常运行目录（自动保留原 data/）
& 'D:\Project\allthecontrol\main\scripts\publish-portable.ps1' -Configuration Release -NoRestore -DeployDir 'D:\AppSuite\ATC-Portable'
```

---

## 4. 关键技术注意点

- **同级插件自动探测与 ALC 共享**：`PortablePaths` 向上探测包含有效 `manifest.json` 的 `plugins` 目录（兼容同级 `..\plugins\` 与便携包内 `plugins\`）；`PluginAssemblyLoadContext` 将 `ATC.Sdk`、`Wpf.Ui`、WinRT 与 WPF 框架程序集统一共享至 `AssemblyLoadContext.Default`，保证跨上下文类型标识与主题字典完全一致。
- **WinForms 共存与图标加载**：`ATC.App.csproj` 与 `ATC.Tests.csproj` 启用 `<UseWindowsForms>true</UseWindowsForms>` 时保留 `<Using Remove="System.Windows.Forms" />` 与 `<Using Remove="System.Drawing" />`；托盘图标直接从嵌入资源 `MemoryStream` 构造标准 `System.Drawing.Icon` 并通过 `LoadImage` / `Shell_NotifyIconW` 注册。
- **跨程序集图标 URI**：XAML 引用主程序图标统一使用 `pack://application:,,,/ATC.App;component/Assets/atc.ico`，保证在主程序、外部 UI 插件与 `ATC.Tests` 中均能稳定解析。
- **WPF-UI 主题、背景材质与滚动**：主题与 5 种窗口背景样式（Mica / Mica Alt / Acrylic / 纯色 / 自定义背景图）通过 `ThemeManager` 统一管理并经 `ThemeChanged` / `AppearanceChanged` 同步至设置页与主窗口；`MainWindow.DisableOuterNavigationScrollViewer()` 专注交由各 Page 内部 `ScrollViewer` 管理滚动。
- **本地回环测试配置**：HTTP/WS 测试客户端显式配置 `UseProxy = false` / `ws.Options.Proxy = null` 以直连本机回环端口；`--capture-ui` 在临时 `data` 目录中预置脱敏示例配置，保障界面验证可重复、零泄露。
- **托盘与权限诊断**：托盘状态与进程完整性级别记录在 `data/logs/app.log`，并在设置页提供一键诊断与重建托盘图标功能。
