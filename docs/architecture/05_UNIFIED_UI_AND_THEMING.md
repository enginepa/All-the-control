# 05. 统一 UI 框架评估与可扩展主题体系架构设计（R5）

> **文档定位**：本文档对应平台顶层架构规划中的 **R5（UI 框架评估与统一 UI 可扩展主题体系规划）**，面向 `d:\TAMP\control` 本地硬件控制基座制定下一代桌面端 UI 技术选型、语义化统一界面骨架、三大内置设计语言深度定义（WinUI 3 默认 / MD3 / MIUIX）、插件 UI 隔离方案（SDUI + `runtime/ui_sdk.py`）以及第三方自定义主题文件体系与安全沙箱规范。
>
> **状态边界**：本文档为纯架构规划与契约设计蓝图，不修改任何现有源码（`core/*`、`runtime/*`、`ui/*`、`plugins/*`、`locales/*`、`data/*`、`start.bat`、`requirements*.txt`）或当前目录结构。

---

## 1. 现有 Qt (PySide6) UI 现状与缺陷诊断

### 1.1 已核验的当前代码与运行时基线

通过对工作区 `d:\TAMP\control` 的实证检查，当前桌面 UI 层呈如下精确状态：

| 维度 | 实证现状 | 代码与环境依据 |
|---|---|---|
| **UI 代码规模** | 共 7 个 Python 文件，总计 **4,723 行**，无任何 `.qml` / `.qss` / `.ui` / `.html` / `.css` 资源文件 | `ui/__init__.py` (1 行)、`ui/app.py` (151 行)、`ui/api_client.py` (331 行)、`ui/theme.py` (1,130 行)、`ui/widgets.py` (932 行)、`ui/plugin_windows.py` (375 行)、`ui/main_window.py` (1,803 行) |
| **Qt 与 Python 绑定** | 运行于便携式 64 位 Python `3.11.9` (`runtime/python64/` 312.69 MB)，内置 **`PySide6_Essentials 6.12.0` / Qt `6.12.0`**（仅 `PySide6` 目录占 208.89 MB）；`runtime/python32/`（64.71 MB）不含任何 Qt 组件 | `requirements.txt:11`、`runtime/python64/python311._pth`（含 `..\..` 挂载工作区根目录） |
| **隐藏可用的 Qt 6.12 能力** | `PySide6_Essentials 6.12.0` **已预装** `QtQuick`、`QtQml`、`QtQuickControls2`（含 `Qt6QuickControls2FluentWinUI3.dll`、`Qt6QuickControls2Material.dll`、`Qt6QuickControls2Fusion.dll`、`Qt6QuickControls2Universal.dll`、`Qt6QuickControls2Windows.dll`）、`QtQuickWidgets`、`QtLabsStyleKit`（`Qt6LabsStyleKit.dll`）、`QtQuickEffects`（`Qt6QuickEffects.dll`）、`QtQuickShapes`、`QtQuickVectorImage` | `runtime/python64/Lib/site-packages/PySide6/` 实测 DLL 清单与 `import PySide6.QtQuick, PySide6.QtQml` 验证 |
| **未安装的外部 UI 栈** | 未安装 `PySide6-Addons` / `QtWebEngine*`、`QFluentWidgets`、`pywebview`、`cefpython`、`Tauri`、`Electron`、`Flutter` | `runtime/python64/python.exe -m pip list` |
| **通信解耦边界** | UI 主体已通过 `LocalApiClient`（带 `ProxyHandler({})` 绕过系统 VPN/HTTP 代理）与 `WsEventWorker` 消费 `http://127.0.0.1:17650` REST + `/ws`，不直接调用 `hidapi` / `bleak` / 32 位 DLL | `ui/api_client.py:27-331`、`core/main.py:230-525` |
| **插件窗口与目录耦合** | 1. `plugins/ecoflow.delta3/ui_window.py`（1,125 行）直接 `import ui.*`（`V1a`）；<br>2. `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 硬编码 `workspace_root / "plugins"`，且 `core/discovery.py:225, 268-281` 将 `plugin_dir` 排除出 `/api/v1/plugins`（`V1b`）。 | `ui/plugin_windows.py:215-230`、`ui/main_window.py:591`、`plugins/ecoflow.delta3/ui_window.py:36-37`、`core/discovery.py:225, 268-281` |

### 1.2 导致“界面简陋”与“仅停留在配色切换”的根因诊断

当前界面虽然具备基础可用性，但存在五项结构性缺陷，直接阻碍 R3、R4、R5 平台能力落地：

1. **单一刚性 `QtWidgets` 控件树（无布局策略切换）**
   - `MainWindow._build_ui()`（`ui/main_window.py:155-277`）在初始化时硬编码构建唯一的 Widget 层级：左侧固定 `216px` 宽度 `QFrame#Sidebar`（`line 165`）+ 右侧 5 页 `QStackedWidget`（`Dashboard` / `Devices` / `Instances` / `Plugins` / `Events`）。
   - 页面边距、控件间距、分割比例全数写死（如 `setContentsMargins(22, 20, 22, 20)`、`setSpacing(16)`、`QSplitter` 1:3 比例）。无论切换何种主题，导航形态、页面骨架、信息密度、弹窗形式均完全不变。

2. **`ui/theme.py` 仅实现静态 Token 替换 + 3 处局部边框 QSS 分支**
   - `THEME_STYLES` 与 `_THEME_TABLE`（`ui/theme.py:15-464`）硬编码 `3 × 2` 个 `ThemeTokens` 实例，仅包含 **45 个颜色 Hex 值** 和 **8 个基础几何数值**（`card_radius`、`button_radius`、`input_radius`、`nav_radius`、`pill_radius`、`tab_radius`、`slider_height`、`handle_size`）。
   - `build_stylesheet()`（`ui/theme.py:482-1035`）生成同一份全局 QSS 模板，全局字体锁死为 `"Microsoft YaHei UI", "Segoe UI", sans-serif; font-size: 13px`（`lines 644, 650`）。各设计语言之间**唯三的结构差异**仅是 `lines 487-623` 的 3 段 QSS 微调：
     - `nav_checked_rule`：WinUI 3 多一条 `border-left: 3px solid`；MD3 改 `font-weight: 700`；MIUIX 无左竖条。
     - `input_focus_rule`：WinUI 3 底部 2px 线；MD3 四周 2px 框；MIUIX 四周 1.5px 框。
     - `tab_rules`：WinUI 3 带框加 2px 底线；MD3 无框加 3px 底线；MIUIX 为药丸状 `bg_elevated` 标签页。
   - 控件自身完全依赖原生 `QtWidgets` QSS 盒模型绘制——无 WinUI 3 Mica/Acrylic 亚克力材质与 `NavigationView` 折叠动效、无 MD3 表面色调层级（Tonal Elevation）与水波纹（Ripple）/FAB/Chip、无 MIUIX 连续曲率胶囊分组与阻尼弹簧物理动效，甚至 `QCheckBox` 连对勾矢量图标样式都未在 QSS 中定制。

3. **内联十六进制颜色泄漏与局部主题割裂**
   - `MetricCard`（`ui/widgets.py:109, 128`）硬编码 `self._dot.setStyleSheet(f"color: {accent}; font-size: 11px;")`；`MainWindow._build_dashboard_page()`（`ui/main_window.py:311-314`）向 KPI 卡片传入硬编码常量 `#38BDF8`、`#22C55E`、`#A855F7`、`#F59E0B`，绕过语义角色 Token。
   - `MainWindow.apply_theme()`（`ui/main_window.py:1710-1772`）仅调用 `app.setStyleSheet(qss)` 与 DWM 标题栏暗亮切换（`apply_windows_titlebar_mode` `dwmapi` 属性 `20`/`19`），无法动态替换布局容器或控件代理。

4. **缺失外部自定义主题文件加载、且 CLI/校验强行锁死三选一**
   - `normalize_theme()`（`ui/theme.py:467-474`）与启动参数 `--theme`（`core/main.py:629` 与 `ui/app.py:131` 的 `choices=["winui3", "md3", "miuix"]`）直接将主题 ID 强行钳位到 3 个内置名称，不存在文件系统扫描、Manifest 解析、Token 回退合并或热重载管线。

5. **跨模块架构缺陷（R2 / R3 / R4 在 UI 层的映射缺口）**
   - **R2 隔离违规（`V1a` + `V1b`）**：`plugins/ecoflow.delta3/ui_window.py:36-37` 直接执行 `from ui.plugin_windows import PluginWindowHost` 与 `from ui.theme import ThemeTokens`（`V1a`），并继承 `QDialog` 自行拼装 `QGroupBox`/`QTabWidget`；同时 `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 硬编码 `(workspace_root / "plugins").resolve()`（`V1b`），一旦 R2 将插件移入 `TAMP_PLUGINS_DIR`，`ui/` 侧插件窗体与“打开插件目录”按钮即全部失效。
   - **R3 多连接与生命周期缺失**：`_populate_device_list()`（`ui/main_window.py:1021-1063`）仅用多行纯文本渲染设备列表，`available_transports` 仅作只读字符串展示，没有**多通道状态徽章/通道切换器**，也没有调用 `DeviceRegistry.set_device_enabled()` / `delete_device()`（`core/registry.py:415-432` 当前零调用者）的**断连、重连、删除设备**操作入口。
   - **R4 控件与数据原语混杂**：`StatefulSwitchPanel`（`ui/widgets.py:453-681`）将单次触发动作（如 `request_full_upload`、`factory_reset`）伪装为 `bool` 复选框并捆绑在整页批量 `Apply` 按钮后；`TelemetryPanel`（`812-932`）每 2 秒清空重建 `QTableWidget`，既无类型化 `MetricDescriptor` 视图，也没有自动化规则编辑器与安全关机倒计时弹窗。

---

## 2. UI 技术栈对比评估与选型推荐

### 2.1 四套候选技术方案全维度对比矩阵

结合本基座**“Windows 便携式目录分发（`start.bat` + `runtime/python64/`，无独立安装包与编译工具链）、后端已完成 REST+WS 网关解耦、已内置 `PySide6_Essentials 6.12.0`、需同时支撑 WinUI 3 / MD3 / MIUIX 布局级差异与第三方声明式主题、且存在存量 `ui_window.py` `QDialog` 插件窗体”**的客观约束，对四类方案进行系统评估：

| 评估维度 | 方案 A：PySide6 `QtWidgets` 深度重构 | **方案 B：PySide6 `QtQuick / QML` 统一声明式渲染层（+ 过渡桥）** | 方案 C：迁移至 Web 栈（`Tauri / WebView2` 或 `Electron`） | 方案 D：迁移至 `Flutter` 或原生 `WinUI 3 (C#)` |
|---|---|---|---|---|
| **跨设计语言布局/组件/动效表达力** | 中偏低：需大量手写 `QStyle` / `QPainter` / `QLayout` 策略类与 `QPropertyAnimation`，实现弹簧物理、连续圆角、毛玻璃与波纹成本极高 | **高**：QML 原生声明式 Loader + 状态机 + `SpringAnimation` / `NumberAnimation` + `MultiEffect` 高斯模糊 + `QtQuickControls2` 内置 `FluentWinUI3` / `Material` + `QtLabsStyleKit`，天然支持布局级热切换 | **极高**：CSS Grid/Flex、Backdrop-filter、Web Animations API 与海量前端设计体系生态完美契合 | Flutter 极高（自绘引擎）；原生 WinUI 3 (C#) **极差**（强绑定微软系统控件，极难在同套树上还原地道 MD3 与 MIUIX） |
| **增量运行时体积与打包复杂度** | **0 MB 增量**（沿用现有 `PySide6_Essentials` 208.89 MB） | **0 MB 增量**（`QtQuick` / `QtQml` / `FluentWinUI3` / `Material` / `StyleKit` / `Effects` **已全部打包在现有 `PySide6_Essentials 6.12.0` 中**） | Tauri/WebView2 需引入 Rust 编译链 + 前端构建链（Node/Vite）+ 依赖系统 WebView2 Evergreen；Electron 额外增加 **150–250 MB** Chromium + Node 运行时 | 必须引入 Dart/Flutter SDK 或 .NET/WinAppSDK C# 编译链，形成“独立原生可执行体 + Python 守护进程”双编译构建体系 |
| **便携版（`start.bat`）与系统集成** | 原生单 Python 进程直启，`QSystemTrayIcon`、`dwmapi` DWM Mica、`127.0.0.1` 直连无障碍 | 原生单 Python 进程直启，完美复用 `QSystemTrayIcon`、`dwmapi` DWM Mica/Acrylic 与 Python 代理绕过客户端 | 需编写 Rust/C++ Sidecar 进程管理 `runtime/python64` 生命周期，处理端口抢占、僵尸进程清理、本地回环代理绕过与托盘协同 | 同左，需独立宿主进程管理 Python Sidecar 生命周期、IPC 健康探活与 Windows 托盘接管 |
| **存量插件窗口 (`ecoflow.delta3/ui_window.py`) 兼容度** | 原生兼容（同为 `QDialog`） | **平滑过渡**：阶段一可通过 `QQuickWidget` / `createWindowContainer` 或受控 `runtime.ui_sdk` 桥接继续挂载存量 `QDialog`；阶段二全面收敛为 **SDUI 声明式 Schema** | **直接破坏**：Web 进程无法内嵌 `PySide6.QtWidgets.QDialog`，必须强制同步重写所有自定义插件 UI 或额外弹独立 Qt 进程导致主题撕裂 | **直接破坏**：必须重写插件 UI 或另起 PySide6 弹窗进程，破坏主题一致性 |
| **第三方自定义主题生态与安全沙箱** | 仅靠 QSS 无法改动布局结构；若开放 Python 主题插件则破坏安全沙箱 | 极佳：**JSON Tokens + JSON LayoutPreset + 受限声明式 QML Style Delegate / 矢量资源**，既能改布局与动效，又可禁用任意代码执行 | 极佳：JSON Tokens + CSS 变量/Layout 模板（需防范 CSS/JS XSS 注入），前端开发者最熟悉 | 较差：Flutter 无动态加载未编译 Widget 树能力（受限于 AOT）；WinUI 3 XAML 动态加载受限 |
| **硬件高频能力（`rgb_matrix` 6×21 实时绘制 / `telemetry` 高频刷新）** | `QPainter` 性能好，但全表重绘易卡顿 | **极佳**：GPU 加速 Scene Graph 渲染，`QAbstractListModel` 增量更新与 Canvas/ShaderGrid 零卡顿 | DOM 重绘需控制频率，大量高频遥测需虚拟滚动优化 | Flutter Skia/Impeller 性能极佳；跨进程通信延迟略高于同进程 Python ViewModel |
| **研发与长期演进成本** | 短期改动小，但越往后实现 MD3/MIUIX 维护成本呈指数级上升 | **最优平衡**：Python ViewModel 与 QML 视图清晰分离；所有业务逻辑仍走 `core/` REST+WS，未来即使套 WebView2 壳也无需重写核心 | 短期重写与双栈工程化成本过高，拖慢 R3/R4 交付节奏 | 维护成本最高，不适合纯 Python 便携控制基座 |

### 2.2 明确架构选型建议

**核心推荐结论：采用【方案 B：基于现有 `PySide6_Essentials 6.12.0` 升级至 `QtQuick / QML` 统一声明式渲染层 + 4 层正交主题引擎】，并以 `core/` REST+WS 网关为唯一数据源实现视图与内核彻底解耦。**

选型决策的四条刚性理由：
1. **零新增依赖与零体积膨胀**：实证已确认当前 `runtime/python64/Lib/site-packages/PySide6/` 已自带完整的 `QtQuick`、`QtQml`、`QtQuickControls2`（含 `Qt6QuickControls2FluentWinUI3.dll` 与 `Qt6QuickControls2Material.dll`）、`QtLabsStyleKit`、`QtQuickEffects`（支持高斯模糊与阴影）及 `QtQuickShapes`（支持连续曲率超椭圆与矢量动画）。无需引入 Rust、Node.js、Chromium 或增加一字节分发体积，即可释放 GPU 加速声明式 UI 与物理动画能力。
2. **唯一能真正满足“超越纯配色”的原生方案**：仅靠 `QtWidgets` + QSS 无法在运行时无闪烁切换 WinUI 3 `NavigationView`（Mica + 左侧折叠）、MD3 `NavigationRail + FAB + Tonal Surface + Ripple` 与 MIUIX `悬浮导航岛 + Super-Title + 胶囊分组 + SpringAnimation`。QML 的 `Loader` / `LayoutPreset` 驱动骨架 + `Control` 委托映射可在同一份 ViewModel 上原生呈现三套截然不同的结构与交互物理规律。
3. **平滑收口存量 `ui_window.py` 插件窗口与保留 `QApplication` 契约**：
   - 在 Phase 1–3 重构过渡期间，**`ui/app.py` 必须保留 `QtWidgets.QApplication`（严禁提前降级为裸 `QGuiApplication`）**，以确保 `LegacyQtDialogBridge` 托管的 `QDialog` 插件窗口及 `QSystemTrayIcon` 正常工作；同时解除 `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 对 `workspace_root / "plugins"` 的硬编码（`V1b`），统一由 `core/` API 下发已解析插件目录与 SDUI 元数据。
   - Phase 4 全面迁移至**守护进程托管的插件 UI Host 子进程 + 声明式 SDUI（`SduiRenderer.qml`）**，彻底消除 `ui/` 进程内 `importlib` 与插件侧 Qt/Python GUI 代码。
4. **放开 `--theme` CLI 参数与保留跨端逃生舱**：需同步放开 `core/main.py:629` 与 `ui/app.py:131` 的 `--theme choices=["winui3", "md3", "miuix"]` 硬限制以接纳自定义主题 ID；同时所有页面状态（ViewModel / StateStore）仅通过 `http://127.0.0.1:17650/api/v1/*` 与 `/ws` 与 `core/` 交互，未来若推出 Web Console 或 Tauri 桌面壳，只需复用相同的 REST/WS 与 SDUI 契约重写前端视图层，`core/`、`runtime/` 与所有私有 `plugins/*` 无需修改一行代码。

---

## 3. “一个统一 UI + 主题与主题文件体系”核心架构

核心设计哲学：**业务语义唯一（Single Unified Semantic UI），表现层完全主题化（Theme-Driven Presentation）。** 平台只维护一套 ViewModel、一套能力控件映射器与一套业务页面状态机；任何内置或第三方主题都不编写业务逻辑，仅向统一 UI 注入**视觉令牌（Tokens）**、**布局预设（LayoutPreset）**、**组件样式映射（ComponentStyleMap）**与**动效/材质规则（MotionSurfaceRules）**。

### 3.1 总体分层架构图

```text
+----------------------------------------------------------------------------------+
|                     Presentation Layer (PySide6 QtQuick / QML)                   |
|  +---------------------------+    +-------------------------------------------+  |
|  |  AdaptiveShell.qml        |    |  ThemeRuntimeContext (QObject Singleton)  |  |
|  |  (依据 LayoutPreset 动态   |<---|  - tokens: TokenMap (Colors/Type/Space)  |  |
|  |   挂载 Nav / Header / FAB) |    |  - layout: LayoutPreset (Nav/Group/Sheet) |  |
|  +-------------+-------------+    |  - components: ComponentStyleMap          |  |
|                |                  |  - motion: MotionSurfaceRules (Spring/DWM)|  |
|  +-------------v-------------+    +---------------------+---------------------+  |
|  |  Semantic Pages & Panels  |                          ^                        |
|  |  - DashboardPage          |                          | 热加载 / 校验回退      |
|  |  - DevicesControlPage(R3) |    +---------------------+---------------------+  |
|  |  - AutomationPage (R4)    |    |  Theme Engine Pipeline                    |  |
|  |  - Instances / Plugins    |    |  ThemeRegistry -> SchemaValidator ->      |  |
|  |  - Events / Appearance    |    |  InheritanceMerger -> AssetSandbox        |  |
|  |  - SduiHostDialog (R2)    |    +-------------------------------------------+  |
|  +-------------+-------------+                                                   |
+----------------|-----------------------------------------------------------------+
                 | Qt Signals / Properties / QAbstractListModel (零业务分支)
+----------------v-----------------------------------------------------------------+
|                Unified ViewModel & StateStore (Python, `ui/viewmodel/`)           |
|  - SystemStore (env, locales, theme prefs)                                       |
|  - DeviceStore (LogicalDevice + ChannelEndpoints + ConsumerLease + Lifecycle R3) |
|  - CapabilityMapper (MetricDescriptor / ControlSchema -> UI ControlDescriptor R4)|
|  - AutomationStore (Rules, Dry-Run, Logs, ShutdownCountdownModal 状态 R4)        |
|  - PluginStore & EventStreamStore                                                |
+----------------+-----------------------------------------------------------------+
                 | HTTP REST (/api/v1/*) + WebSocket (/ws) + ProxyHandler({})
+----------------v-----------------------------------------------------------------+
|             core/ Gateway Daemon (FastAPI + ConnectionBroker + Automation)       |
+----------------------------------------------------------------------------------+
```

### 3.2 语义化 ViewModel 与能力驱动统一界面骨架

#### A. 统一导航区域（7 大核心页面，与主题无关）

ViewModel 向 Shell 暴露标准化的 `NavigationModel`（所有主题共享同一路由 ID，仅在展示形式上分别映射为 `NavigationView`、`NavigationRail` 或 `悬浮导航岛`）：

| 路由 ID | 业务职责 | R3 / R4 / R5 增量契约要点 |
|---|---|---|
| `dashboard` | 系统概览 | 语义化 KPI 卡（使用 `tokens.semantic.*` 替代硬编码 hex）、环境健康（`python64`/`python32`/OS/PawnIO）、快捷设备总表与活跃自动化规则摘要 |
| `devices` | 设备与控制（核心工作台） | **R3**：设备列表展示 `LogicalDevice` 生命周期徽章（`Online`/`Degraded`/`Standby`/`Disconnected`/`Offline`）、多通道端点标签（`wired`、`dongle_24g`、`ble`、`cloud_mqtt`）、**通道切换与并发状态面板**、**断连/重连按钮**与**删除设备确认流**；冲突进程提示横幅；**R4**：基于类型化 `ControlSchema` 与 `MetricDescriptor` 渲染能力标签页 + 插件 SDUI 入口按钮 |
| `automation` | 通用自动化引擎（**新增 R4**） | 规则列表（启停/编辑/测试 `dry-run`/手动触发）、可视化触发器构建器（从全量设备的 `MetricDescriptor` 下拉选择数值指标与阈值/去抖/冷却）、动作构建器（从全量 `ControlSchema` 选择 `button`/`toggle`/`slider`/`select` 或 `system.notify`/`system.power`）、执行审计日志表；全局**可取消关机倒计时模态框**（由 WS `automation.power_pending` 事件驱动，取消后接收 `automation.power_cancelled`） |
| `instances` | 驱动进程实例监控 | 按 `instance_id` / `arch` (`x64`/`x86`) / `resource_lock_key` / 活跃 `ConsumerLease` 展示进程健康、重启/停止与实时状态检查 |
| `plugins` | 插件与外部集成 | 插件清单、Arch 标注、依赖与错误诊断卡片、插件级 SDUI 自定义窗口入口（如 EcoFlow 账号与设备发现） |
| `events` | 实时事件流 | 订阅 `/ws` 通道，支持按 `device.*`、`channel.*`、`automation.*`、`instance.*` 前缀过滤、暂停与导出 |
| `appearance` | 外观与主题中心（**新增 R5**） | 实时预览并切换内置主题（`winui3`/`md3`/`miuix`）与第三方自定义主题包、深浅模式（`dark`/`light`）、语言切换、打开用户自定义主题目录与一键热重载校验报告 |

#### B. 与 R4 契约对齐的统一能力-控件映射器（`CapabilityControlMapper`）

依据 `PROJECT.md` §3 Cross-Module Interface Invariants，UI 层与自动化引擎消费**完全一致的** `MetricDescriptor` 与 `ControlSchema`，彻底废除 `StatefulSwitchPanel` 将单次按钮伪装为 `bool` 复选框的旧模式：

| 后端契约原语（`runtime/sdk.py` & `devices/*.json`） | 统一 UI 控件抽象（语义节点） | 默认交互行为与脏数据保护 | WinUI 3 / MD3 / MIUIX 表现差异 |
|---|---|---|---|
| `control_type = "button"`（原伪装为 `bool` 的 `request_full_upload`、`factory_reset`） | `SemanticActionButton` | 单击即触发 `POST /api/v1/devices/{id}/command`；若 `dangerous=true` 或 `confirm_required=true`（`confirm_required` 缺省时继承 `dangerous` 值，如恢复出厂），强制弹出主题适配的确认弹窗 | WinUI3 标准圆角按钮 / `ContentDialog`；MD3 Tonal/Filled Button / AlertDialog；MIUIX 胶囊按钮 / 居中圆角 ActionSheet |
| `control_type = "toggle"` (`bool`) | `SemanticToggleSwitch` | 支持**即时下发**（`commit_mode="immediate"`）或分组表单提交；绑定 `telemetry_key` 实时回显，操作窗口期内置 1.5s 乐观锁防抖 | WinUI3 细框药丸 Switch；MD3 带对勾图标加宽 Switch；MIUIX 大圆角弹簧 `SuperSwitch` |
| `control_type = "slider"` (`int \| float`, `min_value`, `max_value`, `step`, `unit`) | `SemanticRangeSlider` | 滑块 + 可精确编辑的单位数值输入框联动，释放手柄或回车提交，自动钳位至 `[min_value, max_value]` | WinUI3 细轨道带圆环 Thumb；MD3 粗轨道含终点 Stop 标记与形变 Handle；MIUIX 加厚胶囊轨道 + 悬浮数值气泡 |
| `control_type = "select"` (`enum`, `options`) | `SemanticSelector` | 选项数 $\le 4$ 且开启紧凑布局时自动映射为分段控制器，否则映射为下拉选择框 | WinUI3 ComboBox / Pivot；MD3 SegmentedButton / ExposedDropdown；MIUIX 分段胶囊栏 / 弹出菜单 |
| `MetricDescriptor`（`telemetry` 能力 + 内置 `status`/`battery_percent`/`charging`/`temperature_c`/`active_transport`/`online`） | `SemanticMetricGrid` / `KpiTile` / `SparkCard` | 基于 `value_type` 与 `unit` 自动格式化（如 `%` 显示进度环/条、`W` 显示功率读数、`enum` 显示本地化标签），通过 `QAbstractListModel` 按键增量更新（不再整表销毁重建） | WinUI3 1px 描边信息卡片；MD3 Tonal Elevation 填充块；MIUIX 超椭圆分组内嵌分割线列表 |
| `rgb_matrix` / `keymap` | `RgbMatrixCanvas` / `KeymapEditor` | `RgbMatrixCanvas` 仍走专用 GPU `Canvas`/Grid 渲染与 `POST /frame`（SHM 通道）；`KeymapEditor` 提示通道约束（如 `langtu.l1` 仅 `wired` 可写） | 均继承当前主题 `canvas_*` 与 `border_*` / `radius_*` 令牌 |

#### C. R3 多通道与生命周期状态在 UI 层的精确绑定

`DeviceStore` 对接 R3 的 `ConnectionBroker` 与 REST API，在设备列表项与设备详情页头部提供结构化操作面：
1. **状态徽章归一化**：覆盖 `Discovered`、`Connecting`、`Online`、`Degraded`（多通道部分可用）、`Standby`、`Disconnecting`、`Disconnected`（用户主动断连，保留配置与规则绑定）、`Offline`（物理失联）、`Deleted`。
2. **多通道端点视图（`ChannelEndpointPanel`）**：并列展示同一 `LogicalDevice` 下所有已发现或已绑定端点（如 EcoFlow 同时显示 `BLE` 与 `Cloud MQTTS`；INPHIC 鼠标显示 `Wired` 与 `2.4G Dongle`），附带实时延迟/信号状态、优先级标记与**主通道切换 / 单通道独立连接断开**开关，并显示当前活跃的 `ConsumerLease`（`ui_console` / `automation_engine`）。
3. **显式“断连”与“从设备列表删除”操作流**：
   - **断连（Disconnect）**：点击头部“断开连接”调用 `POST /api/v1/devices/{id}/disconnect`，将 `desired_state` 置为 `disconnected`，立即断开通道但**保留设备记录、历史配置及自动化规则引用**；按钮随即切换为“重新连接”（`POST /api/v1/devices/{id}/connect`）。
   - **删除（Delete）**：点击危险操作区的“删除设备”，弹出二次确认框（提示是否同时强制断连及是否在本次插拔周期内忽略自动重现），确认后调用 `DELETE /api/v1/devices/{id}?force=true&suppress_plugged=true&suppression_mode=until_replug`（UI 客户端统一发送 `suppress_plugged` 与 `suppression_mode`），清空前端选中态并刷新设备列表。

### 3.3 主题引擎管线（4 层正交模型）

主题引擎将每个主题包解构为 **4 个正交层**，由 Python 侧 `ThemeRuntimeContext` 统一向 QML 暴露属性绑定：

```text
[themes/<id>/ 或 %LOCALAPPDATA%/TAMP/Control/themes/<id>/]
        │
        ▼  1. ThemeRegistry.discover()
[manifest: theme.json] ──► 2. ThemeSchemaValidator (Pydantic 强校验 + 路径沙箱检查)
        │
        ▼  3. InheritanceMerger (基于任意已发现合法主题 ID `inherits` 递归深合并，DAG 环路检测，深度 <= 2)
        │     缺失字段自动回退到基类主题默认值，保障部分覆写绝不崩溃
        ▼  4. ThemeRuntimeContext (单实例 QObject，支持运行时零重启热切换)
   ├── Layer 1: Tokens          (颜色语义角色、字体阶梯、间距/密度、圆角、边框宽度)
   ├── Layer 2: LayoutPreset    (导航模式、顶栏形态、设备列表样式、卡片分组模式、FAB 槽位、弹窗形态)
   ├── Layer 3: ComponentStyle  (按钮/开关/滑块/标签页/芯片的 QML 控件委托映射)
   └── Layer 4: MotionSurface   (缓动曲线/弹簧刚度阻尼、DWM Mica/Acrylic、高斯模糊半径、涟漪/按压缩放)
```

- **热切换保障**：切换主题、深浅模式或重载自定义主题时，仅更新 `ThemeRuntimeContext` 的响应式属性并触发 `AdaptiveShell.qml` 内部 `Loader` 重组视觉壳，**底层 `DeviceStore`、`AutomationStore`、`WsEventWorker` 与 `core/` 守护进程连接保持不断线**，正在编辑的设备配置或未关闭的自动化倒计时状态零丢失。

### 3.4 插件自定义 UI 解耦方案（`runtime/ui_sdk.py` + 声明式 SDUI）

为彻底消除 `plugins/ecoflow.delta3/ui_window.py:36-37` 直接导入 `ui.plugin_windows.PluginWindowHost` 与 `ui.theme.ThemeTokens` 导致的架构耦合（`PROJECT.md` §3 Invariant 1），并确保插件页面能够**自动继承 WinUI 3、MD3、MIUIX 及任何第三方自定义主题**，设计**双阶段收敛方案**：

#### 第一步（Phase 1–3 隔离边界与过渡宿主）：引入 `runtime/ui_sdk.py` + 消除 `V1b` + 保留 `QApplication`
- 在 `runtime/`（开源本体公开契约包）新增 `runtime/ui_sdk.py`，**仅依赖 Python 标准库与 Pydantic**，严禁引入 `PySide6` 或 `ui.*`：
  - 定义 `PluginUiHostProtocol`（抽象方法：`t()`、`load_plugin_data()`、`save_plugin_data()`、`delete_plugin_data()`、`send_device_command()`、`update_device_config()`、`open_external_url()`、`show_status()`、`refresh_main_ui()`；同时导出 `UiHostProtocol = PluginUiHostProtocol` 类型别名并兼容 `get_plugin_data_dir()`、`get_locale()`、`theme_summary()` 方法）。
  - 定义只读不可变快照 `UiThemeSnapshot`（仅含语义颜色字典与 `is_dark` 标志，彻底移除对 `ui.theme.ThemeTokens` 类的依赖）。
  - 定义声明式 **SDUI（Server-Driven UI）Schema 模型**（见第二步）。
- **强制过渡约束**：
  1. **`ui/app.py` 保留 `QtWidgets.QApplication`**：在 Phase 1–3 `LegacyQtDialogBridge`（托管 `QDialog`）与 `QSystemTrayIcon` 活跃期间，`ui/app.py` **必须**继续实例化 `QtWidgets.QApplication`（**严禁**切换为裸 `QGuiApplication`，否则 `QDialog` 与托盘图标会直接失效）。
  2. **修复 `V1b` 目录硬编码**：`core/` 通过 `GET /api/v1/plugins` 对本地可信桌面桥暴露已解析插件根目录（及 SDUI 窗口列表），彻底移除 `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 中硬编码的 `workspace_root / "plugins"`，确保 `plugins/*` 迁入 `TAMP_PLUGINS_DIR` 后过渡弹窗与“打开插件目录”正常工作。
  3. **向后兼容过渡桥**：所有私密插件仅允许 `from runtime.ui_sdk import ...`；过渡期旧版 `ui_window.py` `QDialog` 由 `LegacyQtDialogBridge` 经 `PluginUiHostProtocol` 注入宿主能力运行。

#### 第二步（目标态架构）：守护进程托管 Plugin UI Host + 声明式 SDUI + REST/WS 契约
- **进程执行模型（解决无连接设备场景 & `TAMP_PLUGINS_DIR` 隔离）**：
  - 插件不再编写任何 `QDialog` / `QWidget` 界面代码，而是在本地模块（如 `ui_schema.py`）中声明纯数据态 UI 描述树与动作处理器。
  - **独立于 `InstanceHost` 的守护进程托管 UI Host**：像 `ecoflow_account` 这类 `scope="both"` 或 `scope="plugin"` 的窗口必须在用户**尚未连接任何物理设备**前即可在 Plugins 页打开。因此 SDUI 处理器**不得**绑定在需要连接设备的 `InstanceHost` 上，也**严禁**在 `ui/` 进程内用 `importlib` 加载；而是由 `core/` 守护进程按插件 `arch` 拉起/复用独立的 **Plugin UI Host 子进程**（实现 `runtime/ui_sdk.py` `PluginUiHostProtocol`）通过本地 IPC 响应渲染与交互动作。
- **Exact REST / WebSocket / Discovery 协同契约**：
  1. `GET /api/v1/plugins/{plugin_id}/ui/{window_id}`：由 `core/` 向守护进程托管的 Plugin UI Host 拉取声明式 SDUI 树 JSON（如下示例）+ 当前初始 `state` + `version`。
  2. `POST /api/v1/plugins/{plugin_id}/ui/{window_id}/action`：前端 `SduiRenderer.qml` 仅将用户动作（`{"action": "account.login", "state": {...}, "row": {...}}`）发给 `core/`，由 Plugin UI Host 执行业务回调后返回最新 `state` / `patches` / `toast` / `close`。
  3. WS `plugin.ui_updated`：Plugin UI Host 异步状态变更（如云端设备列表同步完成）经 `WsHub` 推送 `{plugin_id, window_id, state, version}` 实时刷新 `SduiRenderer.qml`。
  4. **`PluginUiHostProtocol` → `DiscoveryManager.notify_plugin_data_changed(plugin_id)` 钩子**：当 Plugin UI Host 调用 `save_plugin_data("account.json", ...)` 或 `refresh_main_ui()`（例如 EcoFlow 账号登录保存 `account.json`）时，`core/` 立即回调 `DiscoveryManager.notify_plugin_data_changed(plugin_id)`，触发合成端点提供者重新解析 `account.json` 并立即激活 `cloud_mqtt` 设备/通道发现，无需等待手动 reload 或物理插拔。

```json
{
  "schema_version": "1.0",
  "window_id": "ecoflow_account",
  "title_key": "window.ecoflow_account.title",
  "layout": "tabs",
  "sections": [
    {
      "type": "tab",
      "id": "login",
      "title_key": "ui.tab_account",
      "children": [
        { "type": "select", "id": "region", "label_key": "ui.region", "options_ref": "regions", "bind": "state.region" },
        { "type": "text_input", "id": "email", "label_key": "ui.email", "bind": "state.email" },
        { "type": "password_input", "id": "password", "label_key": "ui.password", "bind": "state.password" },
        {
          "type": "action_row",
          "items": [
            { "type": "button", "id": "btn_login", "label_key": "ui.login", "variant": "primary", "action": "account.login" },
            { "type": "button", "id": "btn_logout", "label_key": "ui.logout", "variant": "danger", "action": "account.logout", "visible_when": "state.logged_in == true" }
          ]
        }
      ]
    },
    {
      "type": "tab",
      "id": "devices",
      "title_key": "ui.tab_devices",
      "children": [
        { "type": "banner", "id": "ble_tip", "severity": "info", "text_key": "ui.ble_sync_tip" },
        { "type": "data_table", "id": "cloud_devices", "columns": ["sn", "name", "online", "bound_ble"], "rows_bind": "state.cloud_devices", "row_actions": [{ "label_key": "ui.sync_key", "action": "device.sync_key" }] }
      ]
    }
  ]
}
```

- **核心收益**：
  1. **100% 主题自动继承**：`SduiRenderer.qml` 仅通过 REST/WS 消费 SDUI Schema，直接复用统一 UI 的 `SemanticActionButton`、`SemanticSelector`、`SemanticMetricGrid`、`ContentDialog` / `ActionSheet` 组件库。无论用户切到 WinUI 3、MD3、MIUIX 还是第三方赛博朋克主题，EcoFlow 账号登录与云端同步界面都呈现原生一致的布局、圆角、毛玻璃与动效。
  2. **彻底消除 `ui/` 进程内 `importlib` 与无设备阻塞（R2 + R3）**：`ui/` 进程零接触插件 Python 代码与磁盘路径；即使在零连接设备状态、`plugins/*` 位于外部 `TAMP_PLUGINS_DIR`、甚至远程 headless daemon 模式下，`ecoflow_account` 等 `scope="both"` 窗体仍可通过守护进程托管的 Plugin UI Host 正常运行，并在保存 `account.json` 后即时触发 `DiscoveryManager.notify_plugin_data_changed()` 激活 `cloud_mqtt` 发现。

---

## 4. 三大内置主题深度定义（超越纯配色）

本平台将默认主题 **WinUI 3** 与扩展主题 **MD3**、**MIUIX** 一视同仁地实现为内置标准主题包（分别位于 `themes/winui3/`、`themes/md3/`、`themes/miuix/`），与第三方主题使用完全相同的解析管线加载。

### 4.1 三大内置主题结构与交互对比总表

| 维度 | WinUI 3（默认主题：`themes/winui3/`） | MD3（Material Design 3：`themes/md3/`） | MIUIX（HyperOS 风格：`themes/miuix/`） |
|---|---|---|---|
| **窗口背景与材质** | Windows 11 DWM **Mica / Mica Alt**（Win11 Build $\ge 22621$ 通过 `dwmapi` 属性 `38` 开启，Win10 降级为 Acrylic/纯色底） | **纯实色分层（Tonal Surfaces）**，禁用桌面穿透，依靠 5 级 `surfaceContainerLowest -> Highest` 明暗阶梯区分层次 | **多层高斯模糊浮层**（QML `MultiEffect` `blurEnabled` + 半透明叠加），营造玻璃质感浮动岛 |
| **一级导航结构** | 经典左侧 `NavigationView`（`240px` 展开态 $\leftrightarrow$ `48px` 仅图标紧凑态平滑折叠；窄窗自动转为覆层抽屉） | 左侧 `NavigationRail`（固定 `80px` 竖轨，图标+下方短标签，顶部带主操作 **FAB** 或扩展抽屉按钮） | **悬浮分离式圆角导航岛**（与窗口边缘保持 `12px` 留白，悬浮圆角矩形，底部独立外观胶囊快捷条） |
| **激活态视觉指示** | 左侧 **`3px × 16px` 垂直主题色指示条（Accent Pill）** + 轻微半透明填充底框（`4px` 圆角） | **全圆角横向大药丸胶囊（`full` radius）** 包裹图标（Rail）或整行（Drawer），无左竖条 | **高亮圆角药丸填充底块** + 微幅弹性放大（`1.0 -> 1.03 -> 1.0`）+ 字重加粗 |
| **顶部页眉与动作栏** | 紧凑型 **面包屑标题 + 右侧静态 `CommandBar` 工具栏**（图标+文字平铺，含主题/语言快捷按钮在侧栏底部） | **Material Top App Bar**（`64dp` 中型顶栏）+ 右下角固定 **FloatingActionButton (FAB)** 承接主动作（如“同步设备”/“新建规则”） | **HyperOS 大号 Super-Title 折叠顶栏**（初始 `32sp` 粗体大标题，随列表向下滚动平滑收起为居中小标题） |
| **卡片与信息分组** | 独立 `8px` 圆角卡片，**`1px` 极细高光边框（`border_subtle`）** + 微弱下投影，表单项纵向排列 | `16–24dp` 大圆角实色容器（**零 1px 描边**，靠色调差分离），支持 **FilterChip** 筛选条与 **SegmentedButton** | **连续曲率超椭圆胶囊分组卡（`20px` 外圆角）**：同一逻辑组的多个设置项合并在同一大卡片内，行间以缩进 `0.5px` 细线分隔，外围留 `16–20px` 宽边距 |
| **核心控件形态** | 细轮廓 ToggleSwitch（带圆形实心滑点）、细轨 Slider + 环状 Thumb、下划线聚焦态输入框、`Pivot` 底部 `2px` 指示条标签栏 | **带图标的加宽 MD3 Switch**、粗轨 Slider（含起点/终点 Stop 圆点与竖条形形变 Handle）、全边框 `2px` 聚焦框、`Primary Tab` 底部 `3px` 圆角指示线 | **`SuperSwitch`**（高圆润比无边框纯色胶囊，Thumb 弹性拉伸）、**加厚胶囊滑块**（Thumb 嵌入轨道内部，拖动时上方弹出胶囊数值气泡）、**分段药丸（Segmented Pill）标签栏** |
| **弹窗与确认流** | 居中 `ContentDialog`（圆角 `8px`，含明确主/次按钮分离区）+ 轻提示 `TeachingTip` | `28dp` 超大圆角 MD3 `AlertDialog` / `ModalBottomSheet` | 宽圆角（`24px`）毛玻璃居中浮窗或底部弹出 `ActionSheet` |
| **字体与排版密度** | `Segoe UI Variable` / `Microsoft YaHei UI`；紧凑桌面密度（行高 `36px`，卡片内距 `14px`） | `Roboto` / `Noto Sans SC`；标准 Material 呼吸感（行高 `48dp`，`titleMedium` / `bodyMedium` 阶梯） | `MiSans`（若系统未装则回退 `Microsoft YaHei UI`）；宽松展示密度（行高 `52px`，大字号 `Super-Title`） |
| **交互与动效物理** | Fluent 快速加速减速：**`167ms` `cubic-bezier(0.1, 0.9, 0.2, 1.0)`**，Hover 轻微亮度显现（Reveal） | MD3 强调减速：**`300–450ms` `cubic-bezier(0.05, 0.7, 0.1, 1.0)`** + **状态层透明度叠加（Hover 8% / Pressed 12%）与径向 Ripple 水波纹** | **临界阻尼弹簧物理（`SpringAnimation`）**：页面切换、开关拨动、列表按压带 `0.97x` 微缩放弹性回弹 |

---

### 4.2 WinUI 3（默认主题：`themes/winui3/`）深度蓝图

```text
+------------------------------------------------------------------------+
| [≡] TAMP Control                         [ WinUI 3 ] [ 深/浅 ] [ 中/EN ] | <- Mica 集成标题栏
+--------------+---------------------------------------------------------+
|              |  设备与控制 > EcoFlow DELTA 3        [断开] [同步] [删除] | <- Breadcrumb + CommandBar
|  [■] 概览     +---------------------------------------------------------+
| | [■] 设备    |  +---------------------------------------------------+ |
|  [■] 自动化   |  | 通道状态: [BLE 在线] [Cloud MQTTS 备用]  [切换通道]  | | <- 1px 描边 8px 圆角卡片
|  [■] 实例     |  +---------------------------------------------------+ |
|  [■] 插件     |  [ 遥测 ]  [ 控制参数 ]  [ 配置 ]  [ 调试 ]               | <- 2px 底部 Accent 线
|  [■] 事件     |  +---------------------------------------------------+ |
|              |  | AC 充电功率        [====O------]  [ 800 W ]         | | <- 细轨环状 Thumb
|  [外观与主题] |  | X-Boost 升维       [ ( )=== ]                       | | <- WinUI 轮廓 Switch
|  [GW: 17650] |  | 主动上报全量数据    [ 立即触发 ]                      | | <- 语义 Action Button
+--------------+---------------------------------------------------------+
```

- **布局结构（`layout.json`）**：`nav_mode = "navigation_view_collapsible"`（默认 `240px`，窄于 `960px` 自动收折为 `48px` 图标栏；支持用户手动折叠）、`header_style = "breadcrumb_commandbar"`、`card_grouping = "outlined_cards"`（独立 1px 描边卡片）、`tab_style = "pivot_underline"`、`fab_slot = "none"`。
- **材质与渲染实现**：利用 `Qt6QuickControls2FluentWinUI3.dll` 作为底层控件策略基座，并在 Windows 11 窗口句柄上调用 `dwmapi.DwmSetWindowAttribute(hwnd, 38, DWMSBT_MAINWINDOW)` 激活原生 **Mica** 背景（`Window.color = "transparent"`，未支持 Mica 的 Windows 10 自动回退到 `tokens.surface.canvas`）。
- **关键交互规范**：
  - 导航选中态左边缘渲染 `3px × 16px` 圆角胶囊竖条（带 `167ms` 垂直滑动高度展开动画）。
  - R4 安全关机倒计时采用 WinUI `ContentDialog` 居中强模态弹窗，提供“立即关机”次按钮与高对比度“取消关机（Esc）”主按钮。

---

### 4.3 MD3（Material Design 3：`themes/md3/`）深度蓝图

```text
+------------------------------------------------------------------------+
| TAMP Control        [● 已连接 2 设备]           [筛选: 全部 | 在线 | BLE] | <- Top App Bar + FilterChips
+-------+----------------------------------------------------------------+
|  (+)  |  +--------------------------+  +----------------------------+  | <- Rail 顶部紧凑 FAB / 切换
|       |  | EcoFlow DELTA 3          |  | 关键控制                    |  | <- 零描边 Tonal Surface 卡片
| (概览) |  | [BLE] [Cloud MQTTS]      |  | AC 输出        [=== (✓) ] |  |    (16-24dp 圆角)
| [设备] |  |                          |  | 充电上限 [=======|==] 90%  |  | <- MD3 粗轨 + Stop 标记
|  自动化|  +--------------------------+  +----------------------------+  |
|  实例  |                                                                |
|  插件  |  [ Segmented:  全部通道  |  仅本地  |  仅云端 ]                  | <- MD3 SegmentedButton
|  事件  |                                                                |
|       |                                                        +-----+ |
| [主题] |                                                        |  +  | | <- 右下角 Primary FAB
+-------+--------------------------------------------------------+-----+ |    (新建自动化规则 / 同步)
```

- **布局结构（`layout.json`）**：`nav_mode = "navigation_rail"`（固定 `80px` 窄轨，支持点击顶部菜单按钮展开为 `280px` 模态/标准抽屉）、`header_style = "material_top_app_bar"`、`card_grouping = "tonal_containers"`（无边框，使用 `surfaceContainerLow` / `surfaceContainer` / `surfaceContainerHigh` 区分层级）、`tab_style = "material_indicator"`、`fab_slot = "bottom_right"`（在设备页绑定“扫描/同步”，在自动化页绑定“新建规则”）。
- **组件与状态层（State Layers）**：
  - 所有可交互元素均挂载统一的 `Md3StateLayer.qml`：Hover 叠加 `onSurface` **8%** 透明度层，Focus/Pressed 叠加 **12%** 透明度层并从指针坐标扩散径向 **Ripple** 波纹。
  - `SemanticSlider` 采用 MD3 新规范：未激活轨道与已激活轨道之间带 `4dp` 间隙（Gap）与末端 `4dp` Stop 圆点，Handle 为 `4dp × 44dp` 垂直圆角条，拖动时收窄至 `2dp` 呈现形变反馈。
  - 开关采用 MD3 宽体 Switch（开启态内置矢量对勾图标，关闭态带边框且 Thumb 缩小至 `16dp`）。
- **动效物理**：全部页面转场与抽屉展开使用 `EmphasizedDecelerate` 曲线 `cubic-bezier(0.05, 0.7, 0.1, 1.0)`，`350ms` 完成展开、`200ms` 完成退出。

---

### 4.4 MIUIX（HyperOS / MIUIX 风格：`themes/miuix/`）深度蓝图

```text
+------------------------------------------------------------------------+
|  +---------------+   设备与控制                                          | <- 大号 Super-Title 顶栏
|  |  [●] 概览      |   EcoFlow DELTA 3 · BLE + Cloud 双通道在线           |    (向下滚动平滑折叠)
|  |  [●] 设备      |                                                     |
|  |  [●] 自动化    |   ( 遥测概览 )  ( 参数控制 )  ( 通道与配置 )           | <- Segmented Pill 分段药丸
|  |  [●] 实例      |                                                     |
|  |  [●] 插件      |   +----------------------------------------------+  |
|  |  [●] 事件      |   |  输出与电源控制                                |  | <- 20px 超椭圆分组胶囊卡
|  |               |   |  AC 交流输出                   [    (O) ]     |  |    (内部 0.5px 缩进分割线，
|  |  [外观] [语言] |   |  ------------------------------------------  |  |     四周 18px 宽留白)
|  +---------------+   |  DC 12V 输出                   [ (O)    ]     |  | <- SuperSwitch
|  ^ 悬浮毛玻璃导航岛   |  ------------------------------------------  |  |
|                      |  AC 充电功率  [========(800W)========------]   |  | <- 加厚胶囊滑块 + 浮标气泡
+----------------------+-----------------------------------------------+--+
```

- **布局结构（`layout.json`）**：`nav_mode = "floating_island"`（左侧悬浮圆角导航岛，`margin: 12px`，`radius: 22px`，背景启用 `MultiEffect` 高斯模糊）、`header_style = "super_title_collapsible"`（大标题随 `ScrollView.contentY` 实时插值缩小并吸顶）、`card_grouping = "grouped_capsule_list"`（将同一设备能力分组下的多个 `Switch` / `Slider` / `Button` 聚合成连续的胶囊分组卡片，组内用缩进细线分割而非每个控件独立成框）、`tab_style = "segmented_pill"`、`fab_slot = "none"`。
- **组件与触感反馈**：
  - `SuperSwitch`：高度 `28px`、圆角 `14px`，Thumb 在按压瞬间横向弹性拉长 `18%`，松手后以弹簧物理回弹到位。
  - **胶囊滑块**：轨道高度 `24px`（`radius: 12px`），拇指直接内嵌于轨道填充边缘，拖拽时在轨道正上方弹起带阴影的小胶囊实时显示带单位数值（如 `800 W`）。
  - 所有列表卡片、按钮与导航项支持按压微缩放（`scale: 0.97`），松开时触发临界阻尼弹簧回弹。
- **动效物理**：内置统一 `SpringAnimation` 参数集（`spring: 360`, `damping: 26`, `mass: 1.0`），页面切换结合轻度水平位移（`24px`）+ 透明度渐变，呈现顺滑连续的 HyperOS 物理手感。

---

## 5. 第三方自定义主题文件体系与扩展机制

为让社区或用户能够安全、便捷地编写并分发自己的桌面主题（既可以只换配色与圆角，也可以深度定制布局预设、字体密度、背景材质与动效曲线），建立标准化的**主题包目录规范与安全加载管线**。

### 5.1 主题包目录结构与发现路径

**发现优先级（高 $\to$ 低，同 ID 后者覆盖前者以便用户本地微调）：**
1. 系统级用户主题目录：`%LOCALAPPDATA%/TAMP/Control/themes/<theme_id>/`（安装/升级本体时不丢失用户自定义主题；可向后兼容扫描旧路径 `%LOCALAPPDATA%/TAMPControl/themes/`）
2. 便携工作区目录：`d:\TAMP\control\data\themes/<theme_id>/`（随便携文件夹一起迁移）
3. 本体内置主题目录：`d:\TAMP\control\themes/<theme_id>/`（存放 `winui3/`、`md3/`、`miuix/`）

**标准主题包目录树：**

```text
themes/<theme_id>/
├── theme.json            # [必填] 元数据、继承基类、版本与声明文件索引
├── tokens.dark.json      # [按 supported_modes 必填] 深色模式完整或增量 Token
├── tokens.light.json     # [按 supported_modes 必填] 浅色模式完整或增量 Token
├── layout.json           # [可选] 布局预设覆写（导航形态、顶栏、卡片分组、FAB 槽位）
├── styles/               # [可选] 声明式组件样式与动效参数覆写
│   ├── components.json   # 控件形态参数（滑块高度、开关比例、状态层透明度、标签页形态）
│   └── motion.json       # 动效物理曲线（bezier / spring 参数、模糊半径、阴影强度）
└── assets/               # [可选] 静态矢量图标（仅允许 .svg / .png / .webp）
    └── preview.png
```

### 5.2 核心契约文件 Schema 规范

#### A. `theme.json`（清单文件）

```json
{
  "schema_version": "1.0",
  "id": "cyber.slate",
  "name": "Cyber Slate",
  "author": "Community Author",
  "version": "1.0.0",
  "api_version": "2.0",
  "inherits": "md3",
  "supported_modes": ["dark", "light"],
  "entry_tokens": {
    "dark": "tokens.dark.json",
    "light": "tokens.light.json"
  },
  "layout_preset": "layout.json",
  "component_overrides": "styles/components.json",
  "motion_overrides": "styles/motion.json",
  "assets_dir": "assets",
  "preview_image": "assets/preview.png"
}
```

- `inherits`：必填，`str`（接受**任意已发现的合法主题 ID**，例如内置 `"winui3"` / `"md3"` / `"miuix"` 或其他已安装自定义主题 ID；`ThemeRegistry` 执行**DAG 环路检测**并限制最大继承深度 **`<= 2`**）。所有未在子主题中声明的 Token、布局字段或控件样式，一律按深合并（Deep Merge）逐层回退至父/基类主题。
- **CLI 与持久化入口放开**：需同步放开 `core/main.py:629` 与 `ui/app.py:131` 中 `--theme` 参数的硬编码 `choices=["winui3", "md3", "miuix"]` 限制（改为接受任意 `str` 主题 ID），并将 `ui/theme.py:467` `normalize_theme()` 改为通过 `ThemeRegistry` 动态校验存在性（无效或缺失时安全回退 `"winui3"`）。

#### B. `tokens.dark.json` / `tokens.light.json`（设计令牌）

```json
{
  "colors": {
    "surface": {
      "canvas": "#0B0F17",
      "sidebar": "#101622",
      "card": "#151D2E",
      "container_low": "#121826",
      "container_high": "#1C273D",
      "elevated": "#222F49",
      "input": "#0F1521",
      "hover": "#24324D"
    },
    "text": {
      "primary": "#F1F5F9",
      "secondary": "#CBD5E1",
      "muted": "#64748B",
      "on_accent": "#06121E"
    },
    "accent": {
      "primary": "#22D3EE",
      "hover": "#67E8F9",
      "pressed": "#06B6D4",
      "tonal_bg": "#164E63",
      "tonal_fg": "#A5F3FC"
    },
    "border": {
      "subtle": "#1E293B",
      "strong": "#334155"
    },
    "semantic": {
      "success": { "bg": "#052E16", "border": "#16A34A", "fg": "#4ADE80" },
      "warning": { "bg": "#451A03", "border": "#D97706", "fg": "#FBBF24" },
      "danger":  { "bg": "#450A0A", "border": "#DC2626", "fg": "#F87171" },
      "info":    { "bg": "#0C4A6E", "border": "#0284C7", "fg": "#38BDF8" },
      "neutral": { "bg": "#27272A", "border": "#52525B", "fg": "#D4D4D8" }
    },
    "rgb_canvas": {
      "bg": "#090D16",
      "border": "#1E293B",
      "cell_border": "#334155",
      "cell_off": "#172033"
    }
  },
  "typography": {
    "font_family": ["Segoe UI Variable", "Microsoft YaHei UI", "sans-serif"],
    "mono_family": ["Cascadia Code", "Consolas", "monospace"],
    "scale": { "display": 28, "title": 18, "subtitle": 15, "body": 13, "caption": 11 }
  },
  "spacing": {
    "page_gutter": 20,
    "card_padding": 16,
    "item_gap": 10,
    "row_height": 44
  },
  "radii": {
    "card": 16,
    "button": 12,
    "input": 10,
    "nav_item": 20,
    "pill": 999,
    "tab": 12,
    "dialog": 24
  }
}
```

#### C. `layout.json`（声明式布局结构契约）

```json
{
  "nav_mode": "navigation_rail",
  "nav_width_expanded": 240,
  "nav_width_compact": 76,
  "header_style": "material_top_app_bar",
  "device_list_layout": "compact_cards",
  "card_grouping": "tonal_containers",
  "tab_style": "segmented_pill",
  "fab_slot": "bottom_right",
  "dialog_placement": "center",
  "backdrop": {
    "windows_mica": false,
    "blur_enabled": true,
    "blur_radius": 24,
    "surface_opacity": 0.92
  }
}
```

#### D. `styles/components.json` 与 `styles/motion.json`（组件与动效参数）

**`styles/components.json` 示例：**

```json
{
  "card_border_width": 0,
  "nav_accent_bar_enabled": false,
  "switch_style": "md3_icon_thumb",
  "slider_style": "capsule_bubble",
  "slider_track_height": 10,
  "slider_handle_size": 20,
  "state_layer": { "ripple_enabled": true, "hover_opacity": 0.08, "pressed_opacity": 0.12 }
}
```

**`styles/motion.json` 示例：**

```json
{
  "transition_type": "spring",
  "duration_ms": 260,
  "cubic_bezier": [0.05, 0.7, 0.1, 1.0],
  "spring_stiffness": 340,
  "spring_damping": 26,
  "press_scale": 0.97
}
```

### 5.3 加载、容错回退、热重载与安全沙箱边界

| 机制 | 设计规范与防线 |
|---|---|
| **Pydantic 强校验与回退合并** | 沿用项目成熟的 Pydantic v2（`2.14.4`）建立 `ThemeManifestSchema`、`ThemeTokensSchema`、`ThemeLayoutSchema`。加载失败或某颜色字符串不合法（正则 `#RGB` / `#RRGGBB` / `#AARRGGBB` 校验失败）时，**局部字段记录警告并自动回退至 `inherits` 基类主题对应值**，不中断应用启动；仅当 `theme.json` 本身损坏时将该主题标记为 `InvalidTheme` 并在“外观与主题”页展示诊断信息。 |
| **热重载机制** | 1. 界面提供“重载自定义主题”按钮及 `POST /api/v1/system/themes/reload` / `PUT /api/v1/system/theme` API；<br>2. 在用户选中自定义主题并处于 `appearance` 页开发调试时，可选开启 `QFileSystemWatcher` 监听当前主题目录，文件变更防抖 `250ms` 后自动重校验并热刷新 `ThemeRuntimeContext`。 |
| **声明式安全沙箱（核心防线）** | **严禁主题包内包含或执行任何 Python (`.py`) 代码、JavaScript 脚本、`eval()` 或自由加载外部 `.qml` 组件树**：<br>1. **仅允许静态资源**：主题引擎仅解析纯静态 JSON 与受白名单限制的矢量/位图资源（`.svg`、`.png`、`.webp`），且 `core/main.py:629` / `ui/app.py:131` `--theme` 参数放开后仍强制经 `ThemeRegistry` 白名单目录与 Schema 校验；<br>2. **Zip Slip 与解压前 Zip-Bomb 防护**（导入 `.zip` / `.tamp-theme` 归档时）：<br>   - **Zip Slip 路径规范化**：解压前逐条检查 `ZipInfo.filename`，拒绝绝对路径、Windows 盘符、空字节、`..` 路径段与符号链接，必须满足 `(dest_dir / member).resolve().relative_to(dest_dir.resolve())` 后才允许写入；<br>   - **Zip-Bomb 解压前资源限额**：读取中央目录头预检并强制流式字节计数——总未压缩体积 `<= 12 MB`、单 JSON `<= 512 KB`、单资源 `<= 4 MB`、最大文件条目数 `<= 128`、最大压缩比 `<= 100:1`，超限立即中止并清理临时目录；<br>3. **运行时路径穿越防护**：严格继承并扩展 `ui/plugin_windows.py:212-230` 的校验逻辑——所有 `entry_tokens`、`layout_preset`、`assets` 相对路径经 `.resolve()` 后必须通过 `.relative_to(theme_dir)` 验证，禁止 `..`、符号链接逃逸与 UNC/HTTP 远程 URL 资源加载；<br>4. **SVG XML 实体膨胀与外部引用消毒**：解析 SVG 前禁用 DTD 与外部实体（采用 `defusedxml` 或直接拒绝含 `<!DOCTYPE` / `<!ENTITY` 的输入，防范 Billion Laughs XML 实体膨胀）；DOM 清洗移除 `<script>`、`on*` 事件属性、外部 `<image xlink:href="http(s)\|file://...">` 以及**外部或跨文件 `<use href="...">` / `<use xlink:href="...">`**（仅放行同文件局部 `#id` 引用），最后仅经 `QtSvg` / `QtQuickVectorImage` 静态光栅化；<br>5. **已解压主题目录预算上限**：单主题 JSON 总计不超过 `512 KB`，总 `assets/` 目录不超过 `10 MB`，防止恶意大文件耗尽 UI 内存。 |

### 5.4 第三方作者 3 步创建与加载自定义主题指南

1. **第 1 步：创建主题目录与清单**
   在 `%LOCALAPPDATA%\TAMP\Control\themes\ocean_glass\`（或便携版 `data\themes\ocean_glass\`）新建目录，创建 `theme.json`，声明 `"id": "ocean.glass"`、`"inherits": "miuix"`（借用 MIUIX 的悬浮导航岛与弹簧物理作为基类）及 `"supported_modes": ["dark", "light"]`。
2. **第 2 步：按需覆写 Token 与布局差异**
   仅需在 `tokens.dark.json` 中写入要修改的字段（例如将 `colors.accent.primary` 改为 `"#38BDF8"`、`colors.surface.canvas` 改为 `"#09131F"`），在 `layout.json` 中切换 `"tab_style": "pivot_underline"` 或调整 `"backdrop.blur_radius": 32`。未列出的上百个令牌会自动继承 `miuix` 默认值。
3. **第 3 步：一键加载与实时调试**
   打开软件进入左侧 **“外观与主题（Appearance）”** 页面，点击 **“刷新主题列表”**，即可在主题卡片中看到 `Ocean Glass` 预览并点击启用；修改 `tokens.dark.json` 后点击 **“热重载当前主题”** 即可毫秒级看到材质、圆角与配色变化，无需重启 `core/` 硬件守护进程或断连设备。

---

## 6. 与 R1–R4 模块的接口一致性核对表

| 关联域 | 跨模块契约要求（依据 `PROJECT.md` §3） | 本文档落地方案定位 |
|---|---|---|
| **R1 文档体系** | UI 与主题契约映射至 `docs/` 规范目录 | 本文档作为 `docs/architecture/05_UNIFIED_UI_AND_THEMING.md`，并定义未来拆分的 `ThemeManifest` / `SDUI` 契约 |
| **R2 仓库隔离** | 插件禁止 `import ui.*`，仅允许导入 `runtime.ui_sdk` | §3.4 定义 `runtime/ui_sdk.py` 协议层与声明式 SDUI，彻底解除 `plugins/ecoflow.delta3/ui_window.py:36-37` 耦合；`themes/{winui3,md3,miuix}/` 随本体开源库发布，用户自定义主题放置于 `data/themes/`（忽略提交）或 `%LOCALAPPDATA%/TAMP/Control/themes/` |
| **R3 设备多连接与生命周期** | UI 设备列表展示多通道状态、通道切换、断连/重连与删除 | §3.2.A 与 §3.2.C 完整定义了 `ChannelEndpointPanel`、9 态生命周期徽章与 Disconnect vs. Delete 双确认交互流 |
| **R4 通用自动化引擎** | 统一 UI 与自动化引擎共享同一套 `MetricDescriptor` 与 `ControlSchema`，并提供安全关机倒计时弹窗 | §3.2.B 定义了与 R4 对齐的 `button` / `toggle` / `slider` / `select` / `MetricDescriptor` 控件映射器；§3.2.A 定义了 `automation` 规则编辑器页面与全局可取消关机倒计时模态框 |
