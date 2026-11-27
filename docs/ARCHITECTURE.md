# TAMP Control 平台顶层架构总蓝图（Master Platform Architecture Blueprint）

> **文档状态**：Architecture Design (Planning Only — **未修改任何现有源码、配置、数据库或目录结构，未执行任何 Git 初始化/提交/推送**)  
> **适用基座**：`d:\TAMP\control`（本地硬件控制基座 Open-Source Core 及其私有插件生态）  
> **覆盖需求域**：`R1` 文档体系与 Prompt · `R2` 开源本体与全插件私密库隔离及双架构 Python 评估 · `R3` 单设备多连接与生命周期管理 · `R4` 通用自动化引擎 · `R5` 统一 UI 与可扩展主题体系  

---

## 1. 顶层愿景与平台定位

### 1.1 平台定位

**TAMP Control** 是一个面向 Windows 桌面环境的**本地硬件控制与自动化编排平台**。平台以“**轻量化开源控制基座（Open-Source Core） + 进程/仓库双隔离硬件插件生态（Private Plugins） + 声明式统一主题交互层（Unified QtQuick UI）**”为核心设计范式，将异构外设与储能电源（USB HID 键鼠、2.4G 无线接收器、BLE 设备、云端 MQTT 设备、串口/局域网设备）抽象为统一的逻辑设备与能力契约，使**上层桌面控制台、无头后台守护进程与通用自动化规则引擎**以同一套强类型接口协同工作。

### 1.2 实证现状基线（`d:\TAMP\control`）

本蓝图严格建立在对当前工作区 `d:\TAMP\control` 全量文件与运行环境的只读核验之上：

| 资产域 | 实证基线事实 | 关键技术约束与演进起点 |
|---|---|---|
| **根目录与仓库状态** | 含 `core/`、`data/`、`docs/`、`locales/`、`plugins/`、`runtime/`、`ui/`、`start.bat`、`requirements.txt`、`requirements-x86.txt`；**尚无 `.git/` 与 `.gitignore`**，无根目录 `README.md`（仅 `data/.gitkeep`）。 | 具备从零构建“开源本体仓 + 全插件私密仓”清晰 Git 边界的最佳起点（R2）。 |
| **控制核（`core/`）** | 6 个文件共 3,705 行：`main.py`（660 行，FastAPI + `WsHub` + `pystray`）、`discovery.py`（1,050 行）、`registry.py`（436 行，SQLite `data/devices.db`）、`scheduler.py`（1,169 行）、`i18n.py`（389 行）。 | 已完成进程内网关与异步事件循环解耦（支持 `--tray-only` / `--no-tray`），但缺少 `ConnectionBroker`、多通道并存、断连/删除闭环及自动化引擎（R3/R4）。 |
| **契约与宿主机（`runtime/`）** | `runtime/__init__.py`、`sdk.py`（748 行）、`instance_host.py`（705 行），搭载两套便携式 Python `3.11.9`：<br>• `runtime/python64/`（**312.69 MB**，AMD64 PE `0x8664`）：FastAPI `0.165.0`、Uvicorn `0.54.0`、WebSockets `17.4`、`PySide6_Essentials 6.12.0`（208.89 MB）、`bleak 3.1.0`、`hidapi 0.15.0`、`pywin32 312`、`psutil 7.2.2`、`pystray`、`pydantic 2.14.4`。<br>• `runtime/python32/`（**64.71 MB**，32-bit x86 PE `0x014C`）：仅 `pydantic 2.14.4`、`pywin32 312`、`hidapi 0.15.0`（零 Qt / 零 FastAPI / 零 bleak）。<br>两者 `python311._pth` 均注入 `..\..`。 | `python32` 仅因 `inphic.mouse` 绑定 32 位闭源厂商 DLL 而存在，通过 `ArchType.X86` 隔离在 TCP JSON-RPC 2.0 + 40B 头 SHM 之外；`ecoflow.delta3` 与 `langtu.l1` 已原生运行于 `x64`。缺失 `runtime/ui_sdk.py`（R2/R5）。 |
| **桌面交互层（`ui/`）** | 7 个文件共 4,723 行（`main_window.py` 1,803 行、`theme.py` 1,130 行、`widgets.py` 932 行、`plugin_windows.py` 375 行、`api_client.py` 331 行、`app.py` 151 行、`__init__.py` 1 行），基于 `QtWidgets` 硬编码构建；`plugin_windows.py:215-217` 与 `main_window.py:591` 硬编码 `workspace_root / "plugins"`。 | 实测 `PySide6_Essentials 6.12.0` **已预装** `QtQuick`、`QtQml`、`QtQuickControls2`（含 `FluentWinUI3`/`Material`）、`QtLabsStyleKit`、`QtQuickEffects`、`QtQuickShapes`，可零增量体积升级至 QML 统一声明式架构；Phase 1–3 期间 `ui/app.py` 保留 `QtWidgets.QApplication` 以兼容 `LegacyQtDialogBridge` 与托盘图标（R2/R5）。 |
| **插件生态（`plugins/*`）** | 3 个在位硬件插件，共 13 个设备配置：`ecoflow.delta3`（`x64`，3 profiles，含 `ecoflow_keydata.bin`、`ui_window.py`、`native/README.txt`）、`inphic.mouse`（`x86`，9 profiles，含 32 位 `hiddriver_1.dll` & `hidapi.dll`）、`langtu.l1`（`x64`，1 profile，含 `native/README.txt`）。 | 全量 3 个插件均含逆向协议表、闭源 DLL 或本机分析路径，`ecoflow.delta3/ui_window.py:36-37` 存在直接 `import ui.*` 越界耦合，且 `data/plugins/ecoflow.delta3/account.json` 含实盘 Token（R2）。 |
| **本地化与文档（`locales/`, `docs/`）** | `locales/{zh_CN,en_US}.json` 各 193 键；`docs/` 当前仅有 `PLUGIN_SPEC.md`（204 行），遗漏 `ui_windows` 等已实现字段，缺少架构/契约/Prompt 文档体系。 | 需建立“文档即契约（Docs-as-Contracts）”治理体系与标准化插件开发/逆向 Prompt（R1）。 |

---

## 2. 文档导航与核心交付物索引

### 2.1 R1–R5 专题架构文档索引

| 文档 | 覆盖域 | 核心定位与关键产出 |
|---|---|---|
| [`docs/architecture/01_DOCS_SYSTEM_AND_PROMPTS.md`](architecture/01_DOCS_SYSTEM_AND_PROMPTS.md) | **R1** | 现有散落文档盘点、目标 `docs/` 目录结构树、7 份 `docs/contracts/*.md` 契约清单、代码 1:1 对齐矩阵、CI 文档同步防漂移机制，以及可直接使用的 **插件开发 Prompt** 与 **协议逆向分析 Prompt**。 |
| [`docs/architecture/02_REPO_ISOLATION_AND_RUNTIME.md`](architecture/02_REPO_ISOLATION_AND_RUNTIME.md) | **R2** | `tamp-control`（开源本体）vs `tamp-control-plugins`（**全量 `plugins/*` 统一私有仓**）硬隔离拓扑、已实证越界清单（V1–V4）及解耦方案、双模式加载（`TAMP_PLUGINS_DIR` + `.tamp-plugin`）、`.gitignore` / Pre-commit / Gitleaks 防泄漏体系、资产迁移 Runbook，以及 `python64` / `python32` 成因与 **Option B + C** 演进路线。 |
| [`docs/architecture/03_DEVICE_MULTICONN_LIFECYCLE.md`](architecture/03_DEVICE_MULTICONN_LIFECYCLE.md) | **R3** | 现网分裂 ID（`data/devices.db` 实证）与死代码诊断、**三层领域模型**（`LogicalDevice` ↔ `ChannelEndpoint` ↔ `ConsumerLease`）、`ConnectionBroker` 仲裁器、8 类通道与能力-通道矩阵路由、握手后规范 ID 自动归并、**9 态生命周期状态机**、设备/通道级 **Disconnect vs. Delete** 语义与在插硬件防复活抑制表 `ignored_endpoints`。 |
| [`docs/architecture/04_AUTOMATION_ENGINE.md`](architecture/04_AUTOMATION_ENGINE.md) | **R4** | **100% 元数据驱动**通用自动化架构：全量可导出数值（`MetricDescriptor` + 平台内置字段 → `StateStore` / `TelemetryBus`）、全量控件原语（`button` / `toggle` / `slider` / `select` + `rgb_matrix` / `keymap` → 独立可寻址 `ControlRegistry`）、通用规则 JSON DSL、防抖/迟滞/冷却/环路熔断机制、可取消 `system.power` 安全关机宽限倒计时，以及 **EcoFlow DELTA 3 低电提醒与安全关机 E2E 推演**。 |
| [`docs/architecture/05_UNIFIED_UI_AND_THEMING.md`](architecture/05_UNIFIED_UI_AND_THEMING.md) | **R5** | 四套 UI 技术栈对比与 **方案 B（PySide6 `QtQuick / QML`）** 选型论证、“一个统一 UI + 4 层正交主题引擎”架构、7 大语义化页面与 `CapabilityControlMapper`、**WinUI 3（默认） / MD3 / MIUIX** 超越纯配色的结构与动效定义、声明式 **SDUI + `runtime/ui_sdk.py`** 插件窗体隔离，以及第三方自定义主题文件规范与安全沙箱。 |
| [`docs/ARCHITECTURE.md`](ARCHITECTURE.md) | **总蓝图** | 本文档：统合 R1–R5 的五层总架构、端到端跨模块数据/控制流、跨文档契约对齐与消歧表、分阶段演进路线图与全量验收追溯矩阵。 |

### 2.2 与现有 `docs/PLUGIN_SPEC.md` 的对齐关系

现有 [`docs/PLUGIN_SPEC.md`](PLUGIN_SPEC.md)（204 行）定义了 v2.0 **“单入口 `adapter.py` + `devices/*.json` + `locales/*.json`”** 的目录结构与清单校验语义，是插件生态的稳定基线。面向 R1–R5 演进时，`PLUGIN_SPEC.md` 将保持 **100% 向后兼容 v1.0/v2.0**，并按以下方式与 `docs/contracts/` 协同演进：

1. **补齐已实现但遗漏的 v2.0 字段**：在 `manifest.json` 补充 `ui_windows` 字段说明，在 `locales/*.json` 补充 `window.<wid>.title` / `window.<wid>.description` 翻译键（对应 `core/discovery.py:161-173` 与 `core/i18n.py:243-273`）。
2. **引入 v3.0 联合能力与多通道契约**：向 `docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md` 对齐，允许 `telemetry.schema.metrics` 接受 `dict[str, MetricDescriptor]`（兼容旧版 `list[str]`）、引入独立 `control_schema`（显式区分 `button`/`toggle`/`slider`/`select`，兼容旧版 `stateful_switch`），并在 `match` 与 `capabilities` 中补充多传输类型（`serial`/`lan_tcp`/`cloud_mqtt`）与 `channel_constraints`。
3. **保留合规示例边界**：`PLUGIN_SPEC.md` 中仅保留虚构示例 `acme.mouse`，所有真实厂商插件（`ecoflow.delta3`、`inphic.mouse`、`langtu.l1`）的协议资料与逆向笔记随 R2 迁移至私有仓库 `tamp-control-plugins`。

---

## 3. 平台五层总架构与组件边界

为打破当前“视图直接绑定死控件树、调度直接绑定单通道子进程、插件直接导入 `ui.*`”的横向耦合，目标平台采用 **自顶向下严格单向依赖、控制面与数据面分离** 的五层架构：

```mermaid
flowchart TB
    subgraph L1["L1: 统一交互与主题层 (ui/ QtQuick/QML + themes/)"]
        Shell["AdaptiveShell.qml & Semantic Pages<br/>(Dashboard / Devices / Automation / Instances / Plugins / Events / Appearance)"]
        ThemeEng["4-Layer Theme Engine<br/>WinUI 3 (Default) | MD3 | MIUIX | Custom Themes"]
        SduiRend["SduiRenderer.qml + LegacyQtDialogBridge"]
        ViewModel["Python ViewModels (ui/viewmodel/)<br/>DeviceStore | AutomationStore | CapabilityMapper"]
        Shell --> ViewModel
        ThemeEng --> Shell
        SduiRend --> Shell
    end

    subgraph L2["L2: 控制平面与编排服务层 (core/ FastAPI + Broker + Automation)"]
        Gateway["core/main.py<br/>REST /api/v1/* + WebSocket WsHub + Tray"]
        UiHostMgr["PluginUiHostManager (Daemon-Hosted)<br/>SDUI /api/v1/plugins/{id}/ui/{wid} + plugin.ui_updated"]
        AutoEng["core/automation.py & core/state_store.py<br/>TelemetryBus | StateStore | ControlRegistry | RuleEngine"]
        Broker["core/broker.py<br/>ConnectionBroker | ConsumerLease | CommandQueue"]
        Gateway <--> Broker
        AutoEng <--> Broker
        Gateway <--> AutoEng
        Gateway <--> UiHostMgr
    end

    subgraph L3["L3: 设备发现、注册与多连接调度层 (core/)"]
        Disc["core/discovery.py<br/>Multi-Path Plugins + HID/BLE/LAN/Cloud Discovery"]
        Reg["core/registry.py<br/>SQLite v2 (devices / endpoints_v2 / aliases / ignored / automation_*)"]
        Sched["core/scheduler.py<br/>InstanceScheduler (x64/x86 Routing & Ref-Count Watchdog)"]
        Broker <--> Disc
        Broker <--> Reg
        Broker <--> Sched
    end

    subgraph L4["L4: 隔离运行与契约基座层 (runtime/)"]
        Sdk["runtime/sdk.py (DeviceAdapter v3, MetricDescriptor, ControlSchema)<br/>runtime/ui_sdk.py (PluginUiHostProtocol, SDUI Schema)"]
        Host["runtime/instance_host.py<br/>TCP JSON-RPC 2.0 + 40B-Header SHM + NamedMutex"]
        PyEnv["runtime/python64/ (312.69 MB, Core + x64 Workers)<br/>runtime/python32/ (64.71 MB, Optional Lazy x86 Workers)"]
        Host --- Sdk
        Host --- PyEnv
    end

    subgraph L5["L5: 私有插件生态层 (Private Repo: tamp-control-plugins)"]
        P1["ecoflow.delta3 (x64)<br/>BLE + Cloud MQTTS + SDUI"]
        P2["inphic.mouse (x86 -> x64)<br/>Wired + 2.4G HID"]
        P3["langtu.l1 (x64)<br/>Wired + 2.4G HID"]
    end

    ViewModel <-- "HTTP REST + WS (Proxy Bypass)" --> Gateway
    Sched <-- "TCP JSON-RPC 2.0 + SHM" --> Host
    P1 -. "ONLY imports runtime.sdk & runtime.ui_sdk" .-> Sdk
    P2 -. "ONLY imports runtime.sdk" .-> Sdk
    P3 -. "ONLY imports runtime.sdk" .-> Sdk
```

### 各层级组件职责与硬性边界

| 层级 | 核心模块载体 | 职责边界 | 禁止越界红线（Invariants） |
|---|---|---|---|
| **L1：统一交互与主题层** | `ui/`（QML + Python ViewModel）、`themes/{winui3,md3,miuix}/`、`data/themes/` | 1. 维护唯一业务语义 ViewModel 与 7 大导航页面（Phase 1–3 `ui/app.py` 保留 `QtWidgets.QApplication` 托管 `LegacyQtDialogBridge` 与 `QSystemTrayIcon`）。<br>2. 通过 `ThemeRuntimeContext`（Tokens / LayoutPreset / ComponentStyle / MotionSurface）驱动 WinUI 3、MD3、MIUIX 与第三方主题包零重启热切换。<br>3. 通过 REST/WS 渲染声明式 SDUI 窗体与全局安全关机倒计时弹窗；插件目录路径由 `/api/v1/plugins` 提供，不再硬编码 `workspace_root / "plugins"`。 | **严禁**直接访问硬件总线、加载插件 `adapter.py` 或在 `ui/` 进程内 `importlib` 执行插件 GUI；**严禁**主题包内执行任何 `.py` / JS / 外部 `.qml` 代码；**严禁**页面写死十六进制色彩或绕过 `CapabilityControlMapper`。 |
| **L2：控制平面与编排服务层** | `core/main.py`、`core/broker.py`、`core/state_store.py`、`core/automation.py` | 1. 对外暴露 `/api/v1/*` 与 `/ws`（含 R3 断连/删除/通道管理、R4 自动化 CRUD/试运行/紧急取消、R5 主题管理及插件 SDUI `GET/POST /api/v1/plugins/{id}/ui/{wid}[/action]` + WS `plugin.ui_updated`）。<br>2. 托管独立于设备连接的 `PluginUiHost` 子进程执行插件 SDUI 回调，并在 `save_plugin_data()` 时触发 `DiscoveryManager.notify_plugin_data_changed(plugin_id)`。<br>3. `ConnectionBroker` 统一仲裁 `ConsumerLease`（`automation_engine` > `ui_console` > `plugin_window` > `external_api`），执行遥测扇出、命令串行排队与 `on_demand` 保活。<br>4. `AutomationEngine` 基于元数据执行 7×24 无头规则评估与带安全宽限期的 `system.power` 动作。 | **严禁**绕过 `ConnectionBroker` 直连 `InstanceScheduler`；**严禁**在 `core/automation.py` 中硬编码任何具体插件 ID 或设备型号分支。 |
| **L3：发现、注册与多连接调度层** | `core/discovery.py`、`core/registry.py`、`core/scheduler.py`、`core/i18n.py` | 1. 扫描多路径插件目录（`TAMP_PLUGINS_DIR` / `plugins.paths` / `./plugins/`），用 `runtime.sdk` 联合校验 Manifest 与 Profile。<br>2. 维护 `LogicalDevice` ↔ `ChannelEndpoint` 与 `ignored_endpoints` 防复活表，执行握手后规范 ID 自动合并。<br>3. 按 `arch` (`x64`/`x86`) 与 `resource_lock_key` 管理独立子进程池，执行引用计数看门狗。 | **严禁**将同物理设备的多条在位通道折叠丢弃为单一端点；**严禁**因单设备断连而误杀同 `resource_lock_key` 下的兄弟设备进程；**严禁**在 `core/` 内硬编码任何特定厂商插件逻辑。 |
| **L4：隔离运行与契约基座层** | `runtime/sdk.py`、`runtime/ui_sdk.py`、`runtime/instance_host.py`、`runtime/python64/`、`runtime/python32/` | 1. 作为开源本体向插件暴露的**唯一合法编程接口（Stable ABI）**。<br>2. 提供 `DeviceAdapter` v3 多通道契约、`MetricDescriptor`、`ControlSchema`、位宽中立 40B 头 `SharedMemoryFrameBuffer` 与 `PluginUiHostProtocol` + SDUI Schema。<br>3. 在独立子进程中隔离执行第三方协议与原生 DLL（含 `os.add_dll_directory` 沙箱）。 | **严禁**依赖 `core.*` 或 `ui.*`；**严禁**在 `SharedMemoryFrameBuffer` 头部引入平台/位宽相关指针偏移；`runtime/python32/` 设为可选按需加载，不强制无 `x86` 插件用户安装。 |
| **L5：私有插件生态层** | 独立私密仓 `tamp-control-plugins`（含全量 `plugins/*`） | 承载各厂商设备的逆向通信协议、设备配置文件 `devices/*.json`、插件多语言 `locales/*.json`、只读常量表与必需闭源原生库 `native/<arch>/`。 | **严禁**导入 `core.*` 或 `ui.*`；**严禁**将任意真实厂商插件代码、DLL、密钥表或本机路径/Token 提交至开源本体仓库 `tamp-control`。 |

---

## 4. 跨领域端到端核心数据流与控制流（打通 R1–R5）

### 4.1 Flow A：插件开发/逆向 $\to$ 私密库隔离装载 $\to$ `runtime.sdk` 契约注册

打通 **R1 + R2 + R4 + R5**，确保新硬件从逆向研究到平台消费全链路合规、零越界：

```text
[授权硬件 & 官方驱动/App]
   │ 1. 遵循 docs/prompts/PLUGIN_REVERSE_ENGINEERING_PROMPT.md (洁净室分析)
   ▼
[洁净室协议规范 + 脱敏 native/README.txt]  ──(优先选择 x64 纯 Python; 仅 32位闭源 DLL 选 x86)
   │ 2. 遵循 docs/prompts/PLUGIN_DEVELOPMENT_PROMPT.md 开发至私密仓 tamp-control-plugins
   ▼
[plugins/<id>/] (manifest.json + adapter.py + devices/*.json + locales/*.json + ui_schema)
   │    * 硬约束: 仅 import runtime.sdk & runtime.ui_sdk (零 core.* / ui.*)
   │    * 能力契约: MetricDescriptor (typed) + ControlItem (button/toggle/slider/select)
   │
   │ 3. 本地预检: PluginManifest.model_validate + locale 键对称校验 + pre-commit/gitleaks
   ▼
[开源本体启动 / POST /api/v1/plugins/reload]
   │ 4. DiscoveryManager 扫描 TAMP_PLUGINS_DIR -> plugins.paths -> ./plugins/ (自动忽略 .git)
   │    若声明 arch="x86" 且 python32 缺失 -> 触发依赖告警/按需引导安装
   ▼
[全平台能力目录就绪]
   ├──► core/state_store.py & ControlRegistry (R4 自动化数据源与动作目标自动注册)
   └──► core/i18n.py + ui/viewmodel/CapabilityMapper (R5 自动渲染控件与 SDUI 窗体)
```

### 4.2 Flow B：多连接设备发现 $\to$ 规范 ID 收敛 $\to$ `ConnectionBroker` 仲裁 $\to$ 断连 / 删除生命周期闭环

打通 **R3 + R4 + R5**，解决同体分裂、多消费者冲突、同接收器误杀与删除防复活四大痛点：

```mermaid
sequenceDiagram
    autonumber
    participant HW as 物理/云端通道<br/>(Wired / 2.4G / BLE / Cloud MQTT)
    participant Disc as DiscoveryManager +<br/>DeviceRegistry (L3)
    participant Host as instance_host +<br/>DeviceAdapter v3 (L4)
    participant Broker as ConnectionBroker (L2)
    participant AutoUI as AutomationEngine &<br/>Unified UI (L1/L2)

    Note over HW,AutoUI: 阶段 1: 多通道发现与规范身份自动收敛
    HW->>Disc: 枚举多条通道 (如 Wired 0xFA95 + 2.4G 0xFA65)
    Disc->>Disc: 保留全部 ChannelEndpoint (不折叠丢弃)
    Disc->>Host: 启动/复用进程并调用 channel.attach(ch_1, ch_2)
    Host-->>Broker: 返回 CanonicalIdentityHint (canonical_serial / mac)
    Broker->>Disc: reconcile_canonical_identity() 事务归并分裂行并写 device_id_aliases
    Disc-->>AutoUI: WS 广播 device.identity_merged (自动重写规则引用 & UI 去重)

    Note over HW,AutoUI: 阶段 2: 多消费者租约仲裁与故障切换
    AutoUI->>Broker: acquire_lease(automation_engine=80 / ui_console=60)
    Host-->>Broker: 单份轮询/异步推送 per_device_telemetry & per_channel_status
    Broker-->>AutoUI: 扇出 StateStore 更新 (零重复硬件轮询)
    HW--xHost: BLE 通道断开 (如超出范围)
    Broker->>Broker: policy="concurrent" -> 主通道切至 cloud_mqtt (状态->Degraded)
    AutoUI->>Broker: execute_control(lease_id, cap, ctrl, val)
    Broker->>Host: 校验 capability channel_constraints -> 串行下发 set_state

    Note over HW,AutoUI: 阶段 3A: 用户主动断连 (保留配置与规则绑定)
    AutoUI->>Broker: POST /api/v1/devices/{id}/disconnect
    Broker->>Disc: desired_state="disconnected", 吊销全部 ConsumerLease
    Broker->>AutoUI: 规则置为 paused_by_device_disconnect, 中止挂起动作
    Broker->>Host: RPC channel.detach / device.detach
    Note right of Host: 仅当 inst.devices 为空时才停进程 (不误杀同接收器兄弟设备)
    Disc->>Disc: 后续 2s/8s 扫描见 hardware_present=True 但抑制自动重连 -> 保持 Disconnected

    Note over HW,AutoUI: 阶段 3B: 从设备列表删除 (含在插防复活)
    AutoUI->>Broker: DELETE /api/v1/devices/{id}?force=true&suppress_plugged=true
    Broker->>Disc: 计算稳定指纹写入 ignored_endpoints (until_replug / permanent)
    Broker->>AutoUI: 关联规则标记 orphaned 并禁用 (automation_rule_refs)
    Disc->>Disc: CASCADE 删除 devices / endpoints_v2 / aliases -> WS: device.deleted
```

### 4.3 Flow C：全量可导出数值 + 按钮/滑块 $\to$ 通用自动化规则评估 $\to$ 系统级提醒/安全关机（EcoFlow DELTA 3 E2E）

打通 **R4 + R3 + R5**，全过程在 `core/` asyncio 守护进程无头运行（兼容 `--tray-only` / `--no-tray`），且 `core/automation.py` 内零 EcoFlow 特化代码：

```text
[ecoflow.delta3 (x64)]
   │ BLE start_notify / Cloud MQTTS (每 2s 上报 per_device_telemetry)
   ▼
[ConnectionBroker] ──► [StateStore & TelemetryBus (core/state_store.py)]
   │                    ├─ 刷新最新快照 (battery_percent=5, charging=False, remain_time_min=8)
   │                    ├─ 写入 600s 滑动时间窗口
   │                    └─ 发射 MetricChangedEvent
   ▼
[TriggerEvaluator (core/automation.py)]
   │ 1. 防抖 Debounce: 监测 battery_percent <= 5 连续保持 duration_sec=60s (校验样本新鲜度与设备 Online/Degraded)
   │ 2. 迟滞 Hysteresis: 触发后锁存 latched=True (持久化至 SQLite), 须回升 > 7% (5+2) 才解除，防止反复轰炸
   │ 3. 冷却与限流: 检查 cooldown_sec=1800s、人工取消保护冷却 cancel_cooldown_sec>=300s 与 max_executions_per_hour
   ▼
[ConditionEvaluator (AST)] ──► 校验 charging == False AND lifecycle_state in ["Online", "Degraded"]
   ▼
[ActionExecutor]
   ├──► Action 1: system.notify (level="critical", 模板渲染 {{metrics.battery_percent}}%)
   │              ├─ WS 广播 automation.notification -> R5 UI 紧急横幅
   │              └─ 若 UI 最小化/无头模式 -> Windows 原生 Toast / pystray 托盘气泡
   ├──► Action 2 (可选设备联动): device.control -> ControlRegistry 按 capability_id="power_station_controls"
   │              解析为 capability_type="stateful_switch" 并翻译负载 -> set_state("stateful_switch", {"ac_charge_watts": 1200} / {"request_full_upload": true})
   └──► Action 3: system.power (action="shutdown", grace_sec=60, cancelable=True, auto_cancel_on_recover=True, on_link_loss="cancel")
                  ├─ 广播 automation.power_pending -> R5 UI 弹出 60s 倒计时取消模态框
                  ├─ 分支 A (倒计时内用户点击取消): POST /api/v1/automation/actions/{exec_id}/cancel -> 撤回并写入 >=300s 抑制冷却
                  ├─ 分支 B (倒计时内插上市电 charging=True): auto_cancel_on_recover -> 自动撤回并通知
                  ├─ 分支 C (设备进入 Offline / Disconnected / Deleted): R3 事件联动中止挂起关机 (防链路失联或僵尸关机)
                  └─ 分支 D (60s 到期且条件仍成立): 调用 Win32 InitiateSystemShutdownExW 并落盘审计
```

### 4.4 Flow D：统一 UI ViewModel 消费 R3/R4 契约 $\to$ 4 层正交主题引擎热切换（R5）

打通 **R5 + R3 + R4 + R2**，展示“单一业务语义 UI + 布局/组件/动效级主题切换 + 插件 SDUI 继承”闭环：

```text
[core/ Gateway (/api/v1/* + /ws)]
   │ (REST 拉取初始态 + WS 增量事件 + ProxyHandler({}) 绕过代理)
   ▼
[Python ViewModel 层 (ui/viewmodel/)]
   ├── DeviceStore (LogicalDevice 9态 + ChannelEndpoints + ConsumerLease)
   ├── CapabilityMapper (MetricDescriptor -> MetricGrid; button/toggle/slider/select -> 独立语义控件)
   ├── AutomationStore (Rules + Sources/Targets 元数据 + ShutdownPending 模态状态)
   └── SystemStore (locales + ThemeRegistry)
   │
   │ (Qt Signals / QAbstractListModel — 零主题硬编码、零业务分支)
   ▼
[AdaptiveShell.qml & 7 大语义页面] ◄──── 实时绑定 ──── [ThemeRuntimeContext (QObject Singleton)]
   │                                                          ▲
   │  用户/系统切换主题 (WinUI 3 / MD3 / MIUIX / Custom)       │ 热重载 (不中断 core/ 与设备连接!)
   │                                                          │
   ├── WinUI 3 (默认): NavigationView + DWM Mica + 1px 描边卡 + Breadcrumb/CommandBar + 167ms Fluent 缓动
   ├── MD3:           NavigationRail + Tonal Surface + Ripple 状态层 + FAB + 350ms EmphasizedDecelerate
   ├── MIUIX:         悬浮模糊导航岛 + Super-Title 折叠顶栏 + 超椭圆胶囊分组卡 + SpringAnimation 弹簧物理
   └── 第三方主题包:  theme.json (inherits="<parent_theme_id>", 深度<=2) + tokens/layout/components/motion JSON
                      ──► Pydantic 校验 + Zip Slip/Zip-Bomb/SVG 消毒 + 深合并回退
   │
   ▼
[SduiRenderer.qml] ◄── REST/WS (/api/v1/plugins/{id}/ui/{wid}[/action] + plugin.ui_updated) ── 守护进程托管插件 UI Host (零 UI 侧 importlib)
```

---

## 5. R1–R5 核心架构决策摘要（ADR Summary）、跨模块不变式与消歧说明

### 5.1 核心架构决策记录摘要（ADR Summary）

| ADR 编号 | 决策主题 | 最终选型结论 | 否定方案及核心取舍依据 |
|---|---|---|---|
| **ADR-001** | **双架构便携 Python 演进策略**（R2） | **短期方案 B（保留核心 `arch` 隔离契约 + 按需懒加载 `python32`）+ 中期方案 C（将 `inphic.mouse` 迁至 64 位纯 Python HID）** | 否定长期捆绑分发 64.71 MB `python32`（浪费无 x86 插件用户体积），也否定直接删除 `ArchType.X86` 路由（保留应对未来 32 位闭源厂商 DLL 的安全阀）。 |
| **ADR-002** | **全量插件仓库隔离边界**（R2） | **全量 `plugins/*`（`ecoflow.delta3`、`inphic.mouse`、`langtu.l1` 等）统一迁入单一私密库 `tamp-control-plugins`**，通过兄弟目录 `TAMP_PLUGINS_DIR` + `.tamp-plugin` 离线包加载 | 否定“仅私有化 `ecoflow.delta3`”（其余两插件均含逆向协议与闭源 DLL），否定 Git Submodule（避免公开仓泄露私有提交历史与仓库地址）。 |
| **ADR-003** | **UI 技术栈与主题模型**（R5） | **方案 B：基于内置 `PySide6_Essentials 6.12.0` 升级至 `QtQuick / QML` 统一声明式 UI + 4 层正交主题引擎 + SDUI** | 否定 `QtWidgets` 硬改（无法零闪烁实现折叠栏/Tonal/模糊岛/弹簧物理），否定 Tauri/Electron/Flutter（引入编译链或 200MB+ 运行时膨胀，且破坏 `ui_window.py` 平滑过渡）。 |
| **ADR-004** | **多连接设备模型与仲裁机制**（R3） | **三层模型（`LogicalDevice` ↔ `ChannelEndpoint` ↔ `ConsumerLease`）+ `ConnectionBroker` 集中仲裁 + `ignored_endpoints` 防复活** | 否定单端点折叠模型与 `stop_instance()` 暴力杀进程（会导致多模设备记录分裂、同接收器兄弟设备被连坐误杀、以及删后 2 秒复活）。 |
| **ADR-005** | **通用自动化数据与动作抽象**（R4） | **100% 元数据驱动（`MetricDescriptor` + `ControlSchema` 四原语 + `StateStore`/`TelemetryBus` + 可取消宽限 `system.power`）** | 否定针对电源场景硬编码与旧版“全量字典批量 `Apply` + 伪 `bool` 动作开关”模型，确保所有插件能力零代码接入自动化。 |

### 5.2 跨模块不变式对照表（Cross-Module Invariants）

| 不变式编号 | 约束定义 | 落地的权威契约与代码边界 | 关联需求 |
|---|---|---|---|
| **INV-01** | **插件单向依赖红线**：任何私密插件（`plugins/*`）**仅**允许导入标准库、自身声明的 `python_packages` 以及开源基座的 `runtime.sdk` / `runtime.ui_sdk`，**严禁** `import core.*` 或 `import ui.*`。 | `runtime/sdk.py`、`runtime/ui_sdk.py`、`docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md` | R1, R2, R5 |
| **INV-02** | **单一事实源契约共享**：R4 自动化引擎与 R5 统一 UI 消费**完全同一份** `MetricDescriptor`（数据源）与 `ControlItem`（`button`/`toggle`/`slider`/`select` + `rgb_matrix`/`keymap` 操作对象）。 | `runtime/sdk.py`、`core/state_store.py`、`core/automation.py`、`ui/viewmodel/` | R1, R4, R5 |
| **INV-03** | **仲裁必经 `ConnectionBroker`**：UI、自动化规则、外部 API 与插件窗口对设备的所有控制下发与 `on_demand` 保活均须持有 `ConsumerLease` 并经 `ConnectionBroker` 串行队列与能力-通道矩阵路由。 | `core/broker.py`、`core/scheduler.py` | R3, R4, R5 |
| **INV-04** | **生命周期全端联动**：`LogicalDevice` 的 9 态流转与 `desired_state` (`connected`/`disconnected`) 同步决定 Watchdog 行为、自动化规则可用态（`paused_by_device_disconnect` / `orphaned`）与未决关机任务中止。 | `core/registry.py`、`core/discovery.py`、`core/automation.py`、`ui/` | R3, R4, R5 |
| **INV-05** | **位宽中立 IPC 与无头安全**：跨 x64/x86 进程通信严格采用换行 JSON-RPC 2.0 + 40B 小端头 `SharedMemoryFrameBuffer`；高危电源动作强制带可取消宽限倒计时与条件自愈撤回，且无 UI 时仍可在 `core/` 可靠执行与取消。 | `runtime/sdk.py`、`core/automation.py`、`core/main.py` | R2, R4 |
| **INV-06** | **声明式主题安全沙箱**：所有内置与第三方主题包均为纯静态 JSON + 白名单矢量/位图资源，禁止执行任意 Python/JS/外部 `.qml` 代码，路径解析强制限定在主题根目录内。 | `ui/` 主题加载管线、`docs/contracts/UI_SDUI_AND_THEME_SPEC.md` | R1, R5 |

### 5.3 跨文档契约历史对齐决策记录（Historical Reconciliation Decisions — 已在 `01`–`05` 统一落地）

在专题蓝图初期协同起草阶段，横向核对 `01_DOCS_SYSTEM_AND_PROMPTS.md` 至 `05_UNIFIED_UI_AND_THEMING.md` 曾识别并消歧了 **8 项符号与契约命名决策（D1–D8）**。以下为已同步落地至 `01`–`05` 的平台唯一规范记录（Historical Decisions），供后续阶段实施 `docs/contracts/*.md` 时追溯对照：

| 序号 | 决策主题 | 原草案分歧与对齐锚点 | 现行统一规范（已同步落地于 `01`–`05`） |
|---|---|---|---|
| **D1** | `docs/contracts/` 文件命名 | 原草案在 `01` 与 `03` 曾出现缩略别名差异，现均已收敛至 `01` §2–3 权威目录。 | **统一文件名**：`DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md`（内置 SQLite v2 Schema）、`PLUGIN_SDK_AND_CAPABILITIES.md` 与 `IPC_JSONRPC_AND_SHM.md`。 |
| **D2** | UI SDK 协议类名 | 为兼顾简洁与显式语义，`01`/`02`/`05` 现已统一主类名与兼容别名。 | **以 `PluginUiHostProtocol` 为主接口名**，在 `runtime/ui_sdk.py` 中同时提供 `UiHostProtocol = PluginUiHostProtocol` 类型别名并兼容 `get_plugin_data_dir()` / `get_locale()` / `theme_summary()` 方法。 |
| **D3** | 删除设备查询参数 | 统一 `DELETE /api/v1/devices/{id}` 在 `03` 与 `05` 的查询参数命名。 | **规范参数定为**：`force: bool = false`、`suppress_plugged: bool = true`、`suppression_mode: "until_replug" \| "permanent" = "until_replug"`（后端可短暂兼容 `suppress_until_replug` 别名，UI 客户端统一发 `suppress_plugged`）。 |
| **D4** | 通道激活与连接端点 | 明确 `01` 与 `03` 中单通道物理启停、设为主通道与策略更新三类端点分工。 | **三者互补并存**：`/channels/{cid}/connect` 与 `/disconnect` 负责单通道物理/网络启停；`POST /devices/{id}/channels/{cid}/activate` 专用于将该通道设为首选主通道（对应 `channel.set_primary`）；`PUT /devices/{id}/channel-policy` 更新调度策略。 |
| **D5** | 关机倒计时 WS 事件名 | 统一 `04` 与 `05` 中的电源安全倒计时事件名，废止旧草案别名。 | **统一使用 `automation.power_pending`**（携带 `exec_id`, `action`, `grace_sec`, `execute_at`, `cancelable`, `reason`）与 **`automation.power_cancelled`**。 |
| **D6** | 危险动作确认字段与总线模块名 | 统一 `01`/`04`/`05` 中的安全确认属性及遥测状态总线落点模块。 | `ControlItem` **同时支持 `dangerous: bool = False` 与 `confirm_required: Optional[bool] = None`**（`confirm_required` 缺省时继承 `dangerous` 值）；运行时遥测状态库与事件总线统一收归 `core/state_store.py`（内含 `StateStore` 与 `TelemetryBus`）。 |
| **D7** | 自动化触发器类型与日志表名 | 统一 `01` 与 `04` 中的生命周期触发器枚举值与 SQLite 审计日志表名。 | **统一命名**：触发器类型名为 `device_lifecycle_event`，审计表名为 `automation_executions`（外加持久化锁存/冷却表 `automation_rule_state`）。 |
| **D8** | 开源仓内置 `themes/` 目录与用户目录名 | 将 R5 内置 `themes/` 纳入 `02` 开源仓清单，并统一外部用户扩展路径。 | **统一归属与路径**：1. `themes/{winui3,md3,miuix}/` 作为内置主题包归属**开源本体仓 `tamp-control`**，`data/themes/` 由既有 `data/*` `.gitignore` 规则自动忽略；2. 统一用户外部目录基路径为 `%LOCALAPPDATA%/TAMP/Control/{plugins,themes}/`（可向后兼容扫描旧路径）。 |

---

## 6. 分阶段演进路线图（Phase 0 ~ Phase 4）与风险缓解矩阵

从当前只读基线 `d:\TAMP\control` 演进至目标平台，必须遵循 **“先契约解耦、再立仓隔离、然后内核升级、最后体验焕新与债务清偿”** 的渐进式路径，确保每一步均可独立验证与回滚：

```text
[Phase 0: 契约固化与安全基线] ──► [Phase 1: 双仓隔离与前置解耦] ──► [Phase 2: R3 多连接与生命周期]
                                                                              │
[Phase 4: R5 统一 QML UI 与主题] ◄── [Phase 3: R4 通用自动化引擎] ◄───────────┘
```

### 6.1 分阶段实施路线图与验收门禁（Gates）

| 阶段 | 核心交付范围 | 前置依赖 | 非破坏性验证门禁（Exit Gate） |
|---|---|---|---|
| **Phase 0：契约固化与引导脚本准备**（R1, R2） | 1. 补齐 `docs/contracts/*.md`（含修正 `PLUGIN_SPEC.md` 遗漏字段）、`docs/prompts/`（落地两套 Prompt）与根目录 `README.md`。<br>2. 编写 CI 文档一致性检查脚本（校验 `locales/{zh_CN,en_US}.json` 对称性与 Pydantic Schema）。<br>3. 编写 `scripts/bootstrap_runtime.ps1`（从官方 Embeddable Zip + `requirements*.txt` 重建 `python64` / 可选 `python32`）。 | 无（基于当前基线） | • 静态检查脚本通过；<br>• 在沙箱临时目录验证 `bootstrap_runtime.ps1` 可独立重建可用 `python64` 环境。 |
| **Phase 1：仓库拆分与双架构懒加载改造**（R2） | 1. 新增 `runtime/ui_sdk.py`（`PluginUiHostProtocol` + `UiThemeSnapshot` + SDUI 模型），解除 `ecoflow.delta3/ui_window.py:36-37` 对 `ui.*` 的导入（`V1a`）；同时修正 `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 对 `workspace_root / "plugins"` 的硬编码（`V1b`），改由 `core/` API 下发已解析插件路径与 SDUI 元数据，`ui/app.py` 保留 `QApplication` 托管 `LegacyQtDialogBridge`。<br>2. 脱敏 `ecoflow.delta3/native/README.txt` 本机路径；扩展 `core/discovery.py` 支持 `TAMP_PLUGINS_DIR` / `plugins.paths` 多路径扫描与 `python32` 按需检查（方案 B）。<br>3. 备份 `data/` 后，初始化私密仓 `tamp-control-plugins`（迁入全量 3 插件）与开源仓 `tamp-control`（部署 `.gitignore` + `pre-commit` + `gitleaks`）。 | Phase 0 | • `git ls-files` 确认开源仓零真实插件/DLL/BIN/Token；`gitleaks` 0 告警；<br>• 挂载 `TAMP_PLUGINS_DIR` 后 3 款插件均正常发现与通信，且 `ecoflow_account` 弹窗在外部插件目录下仍正常打开；移除 `python32` 后仅 `x64` 插件可无告警正常运行。 |
| **Phase 2：三层设备模型、多连接与生命周期闭环**（R3） | 1. 升级 `runtime/sdk.py`（`DeviceAdapter` v3 多通道钩子、`StatusReport.per_device_telemetry` / `per_channel_status` / `canonical_identities`）与 `instance_host.py`。<br>2. 实现 `core/broker.py`（`ConnectionBroker`、`ConsumerLease`、每设备命令串行队列、`on_demand` 引用计数保活）。<br>3. 升级 `core/registry.py`（SQLite v2 迁移表、`device_endpoints_v2`、`device_id_aliases`、`ignored_endpoints`）与 `core/discovery.py`（多端点保留、扩展 `serial`/`lan_tcp`/`cloud_mqtt`、在插抑制与 `inphic.mouse` 空序列号防碰撞锁键）。<br>4. 暴露 `/devices/{id}/disconnect`、`connect`、`DELETE /devices/{id}`、通道切换与 `merge` REST/WS 接口。 | Phase 1 | • 实测同接收器双设备单断连/单删**不误杀**兄弟设备进程；<br>• INPHIC 有线/2.4G 自动或手动归并消除 `data/devices.db` 分裂，且可清理历史孤儿 `inphic.in9_pro`；<br>• 删除仍在插 USB 设备（含 `cloud_mqtt` 合成设备）后 10 秒内不复活，重插后恢复发现；<br>• `ecoflow.delta3` BLE 断开自动切 `cloud_mqtt`。 |
| **Phase 3：全量能力契约升级与通用自动化引擎**（R4） | 1. 升级 `MetricDescriptor` 与 `ControlItem`（`button`/`toggle`/`slider`/`select`）并迁移 3 插件 `devices/*.json`（消除 `request_full_upload`/`factory_reset` 伪 `bool`），扩展 `core/discovery.py` `schema_version: Literal["2.0", "3.0"]`。<br>2. 实现 `core/state_store.py`（`StateStore` + `TelemetryBus` 600s 滑窗与新鲜度校验）与 `core/automation.py`（`ControlRegistry` 能力/负载翻译、DSL 解析、防抖/迟滞/冷却/防环路、SQLite `automation_*` 含 `automation_rule_state`、与 R3 `Offline`/`Disconnected`/`Deleted` 联动）。<br>3. 实现 `system.notify` 与带可取消 60s 宽限、`cancel_cooldown_sec >= 300` 及 `auto_cancel_on_recover` 的 `system.power`（支持 `AUTOMATION_POWER_DRY_RUN`）。 | Phase 2 | • `--no-tray` 无头模式下通过 `AUTOMATION_POWER_DRY_RUN=1` 跑通 EcoFlow DELTA 3 低电通知与 60s 关机倒计时全分支（到期执行 / API 取消并触发 >=300s 抑制 / 充电自愈撤回 / BLE+Cloud 全断进 `Offline` 自动中止）；<br>• 删除/断连电源后挂起关机任务自动中止且规则转 `orphaned`/`paused_by_device_disconnect`。 |
| **Phase 4：统一 QtQuick/QML UI、4 层主题与插件 SDUI**（R5 + R2 债务清偿） | 1. 构建 `ui/viewmodel/` 与 `AdaptiveShell.qml`（7 大语义页面、`CapabilityControlMapper`、R3 通道与断连/删除流、R4 规则编辑器与倒计时弹窗）。<br>2. 实现 4 层正交主题引擎与内置主题包 `themes/{winui3,md3,miuix}/`，放开 `core/main.py:629`/`ui/app.py:131` `--theme` CLI 选项，开放 `data/themes/` 与 `%LOCALAPPDATA%` 自定义主题校验/Zip+SVG 沙箱/热重载。<br>3. 部署守护进程托管插件 UI Host 与 `SduiRenderer.qml`（`GET/POST /api/v1/plugins/{id}/ui/{wid}[/action]` + WS `plugin.ui_updated` + `DiscoveryManager.notify_plugin_data_changed`），接管 `ecoflow.delta3` 账号窗并废除 `LegacyQtDialogBridge`。<br>4. **中期技术债清偿（R2 方案 C）**：将 `inphic.mouse` 32 位 DLL 协议迁移至 64 位纯 Python HID，升级为 `arch="x64"`。 | Phase 3 | • 运行时零断连切换 WinUI 3 / MD3 / MIUIX 与第三方测试主题包（验证导航/卡片/滑块/动效结构差异）；<br>• 恶意主题包（含 `.py` / Zip Slip / Zip-Bomb / 外部 SVG `<use href>`）被安全沙箱拦截而不崩溃；<br>• `ecoflow.delta3` 账号窗在零连接设备时经守护进程 SDUI 打开并继承三大主题，登录保存后立即刷新 `cloud_mqtt` 发现。 |

### 6.2 风险评估与缓解矩阵

| 风险项 | 影响域 | 发生概率 | 缓解控制措施 |
|---|---|---|---|
| **私密资产（Token / 逆向表 / 本机路径）误入开源仓** | R2 | 中 | 四道防线：`.gitignore` 精准拦截 + `pre-commit` 本地阻断（>500KB 与路径正则）+ `.gitleaks.toml` + GitHub Actions CI Fail-Closed 门禁。 |
| **`inphic.mouse` x86 → x64 迁移或硬件无 SN 导致兼容性回退** | R2, R3 | 中 | 短期保留方案 B 的 `arch="x86"` 隔离通道保证零回归；方案 C 迁移前以 9 款型号实机抓包对照测试；无 SN 设备支持手动 `merge` 别名绑定兜底。 |
| **`automation` 规则误触发系统关机或死循环** | R4 | 高（严重度） | 强制 `duration_sec` 防抖 + `hysteresis` 迟滞 + `grace_sec >= 15s` 可取消倒计时 + `auto_cancel_on_recover` + 级联深度上限（`depth <= 5`）+ `Disconnected`/`Deleted` 自动中止未决关机。 |
| **QML 迁移期间存量 `ecoflow.delta3/ui_window.py` 不可用** | R5 | 中 | Phase 1 先以 `runtime/ui_sdk.py` 隔离接口并用 `LegacyQtDialogBridge` 托管过渡，待 Phase 4 `SduiRenderer.qml` 验收通过后再下线 `ui_window.py` 的 `QDialog` 实现。 |
| **第三方自定义主题注入恶意代码或破坏启动** | R5 | 中 | 严禁加载 `.py`/JS/外部 `.qml`；Pydantic 强校验 + `.relative_to(theme_dir)` 路径穿越校验 + 字段级自动回退基类主题，确保软件永不因坏主题无法启动。 |

---

## 7. 需求与验收标准追溯矩阵（R1–R5 & AC Traceability Matrix）

| 需求 / 验收标准条目 | 本蓝图覆盖章节 | 关联专题架构文档精确章节 | 核验状态 |
|---|---|---|---|
| **R1**：`docs/` 统一规划、契约清单、与 `core/`/`runtime/`/`ui/`/`plugins/`/`locales/` 对齐、含插件开发与逆向 Prompt | §2.1, §2.2, §4.1, §5.2 | `01_DOCS_SYSTEM_AND_PROMPTS.md` §1–§5（含 §5.2 开发 Prompt、§5.3 逆向 Prompt） | 已完整覆盖 |
| **R2（仓隔离）**：本体开源（GitHub）vs **全量 `plugins/*` 统一纳入私密库**（不单拎 `ecoflow.delta3`）、边界/过滤规则与迁移清单 | §1.2, §3(L4/L5), §5.1(ADR-002), §6.1(Phase 1) | `02_REPO_ISOLATION_AND_RUNTIME.md` §1–§5（含 `.gitignore`、Pre-commit/Gitleaks、Runbook） | 已完整覆盖 |
| **R2（双架构 Python）**：结合现状解释 `python64`（312.69 MB）vs `python32`（64.71 MB）存在原因并评估后续演进 | §1.2, §3(L4), §5.1(ADR-001), §6.1 | `02_REPO_ISOLATION_AND_RUNTIME.md` §6（§6.1 成因实证、§6.2 三方案对比、§6.3 方案 B+C 结论） | 已完整覆盖 |
| **R3**：单设备多连接（多通道并存/切换 + 多消费者共享访问）与“断连” vs “从设备列表删除”完整状态机与边界 | §3(L2/L3), §4.2, §5.1(ADR-004), §5.2(INV-03/04), §6.1(Phase 2) | `03_DEVICE_MULTICONN_LIFECYCLE.md` §2–§5（三层模型、`ConnectionBroker`、9 态状态机、防复活、SQLite v2） | 已完整覆盖 |
| **R4**：通用自动化框架（全量可导出数值→数据源、全量按钮/滑块→操作对象、系统提醒/安全关机）+ 电源阈值与自动关机 E2E 推演 | §3(L2), §4.3, §5.1(ADR-005), §5.2(INV-02/05), §6.1(Phase 3) | `04_AUTOMATION_ENGINE.md` §1–§4（`MetricDescriptor`、`ControlItem` 4 原语、DSL、安全关机、DELTA 3 E2E） | 已完整覆盖 |
| **R5**：UI 技术栈对比评估与推荐、“一个统一 UI + 主题与主题文件体系”、WinUI 3（默认）/ MD3 / MIUIX 超越纯配色定义与第三方自定义主题扩展 | §3(L1), §4.4, §5.1(ADR-003), §5.2(INV-06), §6.1(Phase 4) | `05_UNIFIED_UI_AND_THEMING.md` §1–§5（4 方案对比、QML 推荐、4 层正交引擎、三大主题、SDUI、沙箱） | 已完整覆盖 |
| **AC 交付边界**：仅输出架构规划文档，不修改现有代码/目录结构，不执行 Git 推送，不直接复制开源核心代码 | 全文规划态声明与 §6 执行边界 | `01`–`05` 均严格遵守只读基线与纯文档输出边界 | 已严格遵守 |
