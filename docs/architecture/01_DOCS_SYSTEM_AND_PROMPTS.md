# R1 架构设计：文档体系统一规划与插件开发/逆向 Prompt 规范

> **文档状态**：Architecture Design (Planning Only — 未修改任何现有代码或目录结构)  
> **适用范围**：`d:\TAMP\control`（本地硬件控制基座 Open-Source Core 及其插件生态）  
> **对应需求**：`R1. 文档体系规划（docs/）`  
> **关联架构文档**：`docs/ARCHITECTURE.md`、`docs/architecture/02_REPO_ISOLATION_AND_RUNTIME.md`、`03_DEVICE_MULTICONN_LIFECYCLE.md`、`04_AUTOMATION_ENGINE.md`、`05_UNIFIED_UI_AND_THEMING.md`

---

## 1. 现状诊断与文档统一归集目标

### 1.1 现有文档资产盘点与散落现状

经对 `d:\TAMP\control` 全量文件只读核查，当前仓库仅存在少量零散说明文档，尚无统一的架构索引、核心接口契约与开发/逆向 Prompt 体系：

| 现有文件 | 规模与位置 | 当前承载内容 | 存在的问题与漂移点 |
|---|---|---|---|
| `docs/PLUGIN_SPEC.md` | 204 行，12,746 B（`docs/` 唯一文件） | v2.0 插件目录布局、`manifest.json` 基础字段、`devices/*.json` 规范、`locales/*.json` 翻译键模式、`acme.mouse` 完整示例。 | 1. 遗漏已实现字段：`manifest.json` 中的 `ui_windows`（`core/discovery.py:161-173, 222`）及 `window.<wid>.title`/`description` 翻译键（`core/i18n.py:243-273`）、`ui/plugin_windows.py` 宿主接口。<br>2. 缺少类型化遥测（`MetricDescriptor`）与独立控制原语（`button`/`toggle`/`slider`/`select`）契约。<br>3. 缺少多连接通道钩子（`attach_channel`/`detach_channel`）与跨仓储隔离说明。 |
| `plugins/README.md` | 26 行，1,629 B | 简述 `plugins/<plugin_id>/` v2.0 目录结构、x64/x86 进程隔离与 `POST /api/v1/plugins/reload`，并指向 `docs/PLUGIN_SPEC.md`。 | 与 `docs/PLUGIN_SPEC.md` 第 1 节内容重复；仓库拆分（R2）后 `plugins/<id>/` 将迁入私密插件库，需明确其仅作为开源本体的“目录占位与入口索引”。 |
| `plugins/ecoflow.delta3/native/README.txt` | 36 行，2,592 B | EcoFlow App v6.18.0 APK 静态符号逆向记录（`lib/arm64-v8a/libnative-lib.so`、`ecoflow_keydata.bin` 提取地址 `0x2a83ec`、会话密钥公式、`bcrypt.dll` x64 ctypes 策略）。 | 第 4 行包含研发本机绝对路径 `<LOCAL_USER_DIR>\Downloads\app-release-zh.apk`；属于具体插件的逆向资产记录，不应随开源本体公开。 |
| `plugins/langtu.l1/native/README.txt` | 20 行，1,355 B | `C:\Program Files\LANGTU-L1\DeviceDriver.exe` PE 导入/导出表分析与 Windows 原生 `hid.dll`/`setupapi.dll`/`kernel32.dll` 绑定说明。 | 属于具体插件的逆向与原生依赖记录，同样应随 `plugins/langtu.l1/` 归入私密插件库。 |
| 根 `README.md` / 架构文档 / 契约 / Prompt | **缺失** | 根目录无 `README.md`、无 `.gitignore`、无 `docs/ARCHITECTURE.md`、无 `docs/contracts/`、无 `docs/prompts/`。 | 核心网关 HTTP/WS、JSON-RPC/SHM、SQLite 存储、R3 多连接生命周期、R4 自动化 DSL、R5 UI/主题规范完全依赖阅读源码。 |

### 1.2 统一归集目标与公私分离原则

基于 R1（统一归集至 `docs/`）与 R2（开源本体与全量插件私密库分离）的协同要求，确立如下文档治理目标：

1. **平台级文档全部收敛至开源本体 `docs/`**：
   - 所有**平台顶层架构、模块边界、核心数据契约（SDK/能力/IPC/HTTP-WS/生命周期/自动化/UI 主题/i18n）、开发者指南、架构决策记录（ADR）以及标准化 AI/研发 Prompt**，统一归集在开源本体仓库的 `docs/` 目录下，形成单一权威事实来源（Single Source of Truth）。
2. **插件私有逆向资产留在私密库 `plugins/<plugin_id>/native/README.txt`**：
   - 具体厂商硬件的逆向推导笔记（如 `ecoflow.delta3/native/README.txt`、`langtu.l1/native/README.txt`）、协议帧表、密钥查找表（`ecoflow_keydata.bin`）及闭源 DLL，**严禁进入开源本体 `docs/`**，而应严格留在私密插件仓库对应插件的 `native/` 目录中（且入库前须执行本机路径与敏感凭据脱敏）。
   - 同时，开源本体在 `docs/prompts/PLUGIN_REVERSE_ENGINEERING_PROMPT.md` 中沉淀**通用、合规、可复用的协议逆向分析方法论与 Prompt 模板**，指导后续新插件逆向并输出脱敏后的规范文档。
3. **`plugins/README.md` 角色定位**：
   - 保留于开源本体仓库（通过 `.gitignore` 例外规则 `!plugins/README.md` 追踪），职责收缩为 15 行以内的“私密插件挂载说明与文档入口指针”，不再重复粘贴规范细节，统一指向 `docs/PLUGIN_SPEC.md` 与 `docs/guides/PRIVATE_PLUGIN_ISOLATION_GUIDE.md`。
4. **文档即契约（Docs-as-Contracts）**：
   - R1–R5 定义的跨模块接口（如 `runtime/sdk.py`、`runtime/ui_sdk.py`、`MetricDescriptor`、`ControlSchema`、`LogicalDevice`/`ChannelEndpoint`/`ConsumerLease`、`ThemePackage`）必须在 `docs/contracts/` 中版本化登记，并与 Pydantic 模型保持 1:1 校验一致。

---

## 2. 目标 `docs/` 目录结构树

规划后的开源本体根目录及 `docs/` 完整目录结构如下（注：现有 `docs/PLUGIN_SPEC.md` 保留路径兼容性并升级为 v3.0 索引/规范，新增文件均位于 `docs/` 子目录）：

```text
d:\TAMP\control\                              # Open-Source Core Repository Root
├── README.md                                 # [规划] 项目总览、架构入口与快速启动指引（指向 docs/）
├── plugins/
│   └── README.md                             # [保留/精简] 私密插件挂载目录说明，指向 docs/PLUGIN_SPEC.md
└── docs/
    ├── ARCHITECTURE.md                       # [总蓝图] 跨 R1-R5 平台级顶层架构总览与演进路线图
    ├── PLUGIN_SPEC.md                        # [兼容保留/演进] 插件清单与设备 Profile 规范（v2.0 兼容 + v3.0 索引）
    │
    ├── architecture/                         # 专题架构设计文档（本次 R1-R5 核心交付域）
    │   ├── 01_DOCS_SYSTEM_AND_PROMPTS.md     # R1: 文档体系规划、对齐矩阵与插件开发/逆向 Prompt
    │   ├── 02_REPO_ISOLATION_AND_RUNTIME.md  # R2: 开源本体 vs 全插件私密库隔离方案与双架构 Python 评估
    │   ├── 03_DEVICE_MULTICONN_LIFECYCLE.md  # R3: 三层设备连接模型、多通道并存/切换、断连与删除状态机
    │   ├── 04_AUTOMATION_ENGINE.md           # R4: 通用插件驱动自动化引擎框架与电源阈值/关机 E2E 推演
    │   └── 05_UNIFIED_UI_AND_THEMING.md      # R5: UI 技术栈评估、统一 UI + 可扩展主题文件体系规划
    │
    ├── contracts/                            # 跨模块稳定接口契约（版本化 Single Source of Truth）
    │   ├── PLUGIN_SDK_AND_CAPABILITIES.md    # runtime.sdk + runtime.ui_sdk + MetricDescriptor + ControlSchema
    │   ├── IPC_JSONRPC_AND_SHM.md            # TCP JSON-RPC 2.0 协议与 40B 头 SharedMemoryFrameBuffer 规范
    │   ├── HTTP_WS_API.md                    # FastAPI /api/v1/* REST 与 /ws 事件信封契约（含 R3/R4/R5 端点）
    │   ├── DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md # LogicalDevice/ChannelEndpoint/ConsumerLease 与 SQLite Schema
    │   ├── AUTOMATION_DSL_CONTRACT.md        # 自动化规则 JSON DSL、触发器/条件/动作规范与安全关机守卫
    │   ├── UI_SDUI_AND_THEME_SPEC.md         # 统一 UI 主题包（theme.json + 布局/组件/动效）与插件 SDUI 契约
    │   └── I18N_SPEC.md                      # 基座与插件多语言键空间、回退链与动态重译契约
    │
    ├── guides/                               # 面向开发者与用户的操作指南
    │   ├── QUICKSTART_AND_BOOTSTRAP.md       # 便携 Python 64/32 运行时重建、启动参数与故障排查
    │   ├── PLUGIN_DEVELOPMENT_GUIDE.md       # 从零编写 x64/x86 插件的实战教程（含多通道与 SDUI）
    │   ├── PRIVATE_PLUGIN_ISOLATION_GUIDE.md # 双仓协作开发（TAMP_PLUGINS_DIR / 迁移 / 密钥防护）指南
    │   └── CUSTOM_THEME_AUTHORING_GUIDE.md   # 第三方主题包编写、调试与安全校验指南
    │
    ├── prompts/                              # 标准化 AI / 研发工程 Prompt 资产库
    │   ├── README.md                         # Prompt 使用前置检查、上下文注入清单与合规红线
    │   ├── PLUGIN_DEVELOPMENT_PROMPT.md      # 插件开发标准 Prompt 模板（v2.0/v3.0 适配）
    │   ├── PLUGIN_REVERSE_ENGINEERING_PROMPT.md # 硬件协议逆向分析与洁净室规范提取 Prompt 模板
    │   └── THEME_AUTHORING_PROMPT.md         # [规划] 遵循 UI_SDUI_AND_THEME_SPEC 的主题包生成 Prompt
    │
    └── adr/                                  # 架构决策记录 (Architecture Decision Records)
        ├── ADR-001-dual-arch-python-isolation.md   # 保留 arch="x86"|"x64" 隔离能力并按需解耦 python32
        ├── ADR-002-all-plugins-private-repo.md     # 全量 plugins/* 统一归入单一私密仓的决策依据
        ├── ADR-003-pyside6-unified-ui-and-theming.md # PySide6 重构 vs 跨栈迁移评估与选型结论
        ├── ADR-004-three-layer-device-broker.md    # LogicalDevice-ChannelEndpoint-ConsumerLease 解耦决策
        └── ADR-005-generic-automation-and-power-safety.md # 元数据驱动通用自动化引擎与可取消电源安全守卫决策
```

---

## 3. 核心契约文档清单（Core Contract Catalog）

所有跨模块接口必须受 `docs/contracts/` 下的契约文档约束，任何破坏性变更须通过 SemVer 主版本号递增与 ADR 记录完成。

| 契约文档路径 | 规范版本 | 权威 Owner（代码载体） | 关键契约内容与 Schema 范围 | 主要消费方 |
|---|---|---|---|---|
| `docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md` | `v3.0`（兼容 `v2.0`） | `runtime/sdk.py`<br>`runtime/ui_sdk.py`（规划）<br>`core/discovery.py` | 1. **`DeviceAdapter` 生命周期与多通道钩子**：`init`、`attach_channel`、`detach_channel`、`set_primary_channel`、`set_state`、`render_frame`、`poll_status`（输出含 `per_device_telemetry` 与 `per_channel_status`）、`shutdown`。<br>2. **`TelemetrySchema` 类型化指标契约**：将 `metrics: list[str]` 升级为 `MetricDescriptor`（`metric_id`, `value_type: int\|float\|bool\|string\|enum`, `unit`, `min_value?`, `max_value?`, `step?`, `enum_options?`, `readable`, `automatable`, `label_key`）+ 平台内置指标（`status`, `battery_percent`, `charging`, `temperature_c`, `active_transport`, `online`）。<br>3. **`ControlSchema` 独立控制原语与适配器翻译**：区分 **`button`**（无状态单次触发动作，替代伪 `bool` 开关）、**`toggle`**（`bool`）、**`slider`**（`int\|float` 含 `min_value`/`max_value`/`step`/`unit`）、**`select`**（`enum` 含 `options`）；保留结构化能力 `rgb_matrix` 与 `keymap` 的可寻址命令契约，且明确 `CapabilityDeclaration.name`（`capability_id`）到 `CapabilityDeclaration.type`（`capability_type`）与 v2 `set_state()` 负载的翻译规范。<br>4. **SDK 隔离红线与守护进程托管 UI Host**：插件仅导入 `runtime.sdk` 与 `runtime.ui_sdk`，严禁直接导入 `core.*` 或 `ui.*`；SDUI 窗体由守护进程托管的插件 UI Host 子进程执行 `PluginUiHostProtocol`（独立于已连接设备 `InstanceHost`），并在 `save_plugin_data()` 时触发 `DiscoveryManager.notify_plugin_data_changed(plugin_id)` 刷新合成端点发现。 | `plugins/*`、`core/discovery.py`、`core/automation.py`、`ui/` |
| `docs/contracts/IPC_JSONRPC_AND_SHM.md` | `v2.1` | `runtime/sdk.py`<br>`runtime/instance_host.py`<br>`core/scheduler.py` | 1. **控制面**：回环 TCP `127.0.0.1:0` 换行分隔 JSON-RPC 2.0（`JsonRpcCodec`、`RpcMethod`、`RpcErrorCode`），新增通道挂载/切换/卸载 RPC（`channel.attach`/`channel.detach`/`channel.set_primary`）与分设备遥测上报。<br>2. **数据面**：架构中立 40 字节小端头 `SharedMemoryFrameBuffer`（`struct.Struct("<4sIQQIIII")`，`MAGIC=b"HWFB"`，seqlock `seq`）+ `WindowsNamedMutex`，保障 x64 Host 与 x86 Worker 零对齐差异。<br>3. **进程调度**：`arch="x64"\|"x86"` 路由、`resource_lock_key` 单例锁与 `on_demand` 租约引用计数守卫。 | `core/scheduler.py`、`runtime/instance_host.py`、`plugins/*` |
| `docs/contracts/HTTP_WS_API.md` | `v1.2` | `core/main.py`<br>`ui/api_client.py` | 1. **REST `/api/v1/*`**：系统环境与国际化（`/system/env`、`/system/i18n`、`/system/locale`）、主题管理（规划 `/system/themes`）、插件管理与 SDUI（`/plugins`、`/plugins/reload`、`GET /plugins/{id}/ui/{wid}`、`POST /plugins/{id}/ui/{wid}/action`）、设备与多通道控制（`/devices`、`/devices/{id}/connect`、`/devices/{id}/disconnect`、`DELETE /devices/{id}`、`/devices/{id}/channels/{cid}/connect`、`/devices/{id}/channels/{cid}/disconnect`、`POST /devices/{id}/channels/{cid}/activate`、`PUT /devices/{id}/channel-policy`、`/devices/{id}/command`、`/devices/{id}/frame`）、自动化 CRUD/试运行/手动触发（`/automation/rules` 等）。<br>2. **WebSocket `/ws`**：初始 `snapshot` 与增量事件信封（`instance.heartbeat`、`device.*`、`channel.*`、`automation.*`、`plugin.ui_updated`、`system.*`），强制客户端本地回环绕过系统 HTTP 代理。 | `ui/api_client.py`、外部脚本/第三方控制台、自动化测试 |
| `docs/contracts/DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md` | `v1.0` | `core/registry.py`<br>`core/discovery.py`<br>`core/broker.py`（规划） | 1. **三层领域模型**：`LogicalDevice` ↔ `ChannelEndpoint` ↔ `ConsumerLease`。<br>2. **跨通道身份归一化**：基于序列号、设备握手回传 `canonical_serial`/MAC、跨通道别名绑定，解决无序列号双模硬件（如 INPHIC `dongle_24g` vs `wired`）在 `devices.db` 中分裂为多条 `hw:*` 记录的问题。<br>3. **状态机与生命周期**：`Discovered`、`Connecting`、`Online`、`Degraded`、`Standby`、`Disconnecting`、`Disconnected`、`Offline`、`Deleted` 状态流转；显式区分 **断连（Disconnect，保留配置与规则绑定，抑制自动重连）** 与 **删除（Delete，级联清理 DB 记录与调度映射，并在窗口期内抑制热插拔静默复活）**。<br>4. **共享访问仲裁**：`ConnectionBroker` 管理 `ui_console`/`automation_engine`/`external_api` 租约、写锁与遥测扇出。 | `core/`、`ui/`、`core/automation.py` |
| `docs/contracts/AUTOMATION_DSL_CONTRACT.md` | `v1.0` | `core/automation.py`（规划）<br>`core/state_store.py`（规划，含 `StateStore` 与 `TelemetryBus`） | 1. **统一消费契约**：数据源直接引用 `TelemetrySchema` 的 `MetricDescriptor`（含内置状态指标），动作目标直接引用 `ControlSchema` 的 `button`/`toggle`/`slider`/`select` 及 `rgb_matrix`/`keymap`。<br>2. **规则 DSL**：`triggers`（`metric_threshold` 含防抖 `duration_sec` 与冷却/迟滞 `cooldown_sec`、`device_lifecycle_event`、`schedule`）、`conditions`（`AND`/`OR` 组合）、`actions`（`device.control`、`system.notify`、`system.power` 含可取消宽限倒计时、`automation.set_rule_enabled`）。<br>3. **审计与孤儿处理**：当目标设备进入 `Disconnected`/`Deleted` 时规则自动进入降级/挂起告警状态，并写入 `automation_executions`。 | `core/automation.py`、`ui/`（规则编辑器） |
| `docs/contracts/UI_SDUI_AND_THEME_SPEC.md` | `v1.0` | `ui/`<br>`runtime/ui_sdk.py`（规划） | 1. **统一 UI + 主题包模型**：主题不再仅是色板，而是包含 `theme.json`（身份、语义 Token、排版/密度、布局结构预设 `nav_mode`/`card_density`/`split_strategy`、控件变体、动效参数与可选安全样式片段）。<br>2. **内置三大主题**：`winui3`（默认，Mica/层叠导航/底部焦点线）、`md3`（NavigationRail/Tonal Elevation/FAB/Pill）、`miuix`（胶囊分组/大圆角/弹性过渡），均以同一主题包格式实现。<br>3. **第三方主题扩展与安全边界**：声明式数据加载与沙箱校验，禁止执行外部主题中的 `.py` 或未沙箱脚本。<br>4. **插件 SDUI（Server-Driven UI）**：替代 `ui_window.py` 直接继承 `QDialog` 的方式，为插件提供声明式表单/向导/表格视图与 `runtime.ui_sdk.PluginUiHostProtocol`（兼容别名 `UiHostProtocol`）及 `UiThemeSnapshot`。 | `ui/`、第三方主题作者、`plugins/*` |
| `docs/contracts/I18N_SPEC.md` | `v2.0` | `core/i18n.py`<br>`locales/*.json`<br>`plugins/*/locales/*.json` | 1. **键空间规范**：基座 `locales/{zh_CN,en_US}.json`（`app.*`, `nav.*`, `devices.*`, `automation.*`, `theme.*` 等）与插件 `locales/*.json`（`plugin.*`, `device.*`, `capability.*`, `control.*`/`switch.*`, `metric.*`, `key.*`, `window.*`）。<br>2. **回退与注入规则**：`norm -> DEFAULT_LOCALE (zh_CN) -> en_US -> fallback/key`，覆盖 `/api/v1/system/i18n`、`/api/v1/plugins`、`/api/v1/devices` 与动态 `retranslate_ui`。 | `core/i18n.py`、`ui/`、`plugins/*` |

---

## 4. 文档与现有代码现状的 1:1 对齐矩阵及同步治理

### 4.1 代码模块与目标文档 1:1 对齐矩阵

| 现有代码模块 / 文件 | 代码规模（实测） | 核心职责与关键符号 | 对应目标文档 | 当前漂移 / 缺口诊断（已实证） |
|---|---|---|---|---|
| `core/main.py` | 660 行 | FastAPI 网关、`WsHub`、`DaemonContext`、`_build_device_view()`、`pystray` 托盘与 CLI 启动模式 | `HTTP_WS_API.md`、`03_DEVICE_MULTICONN_LIFECYCLE.md`、`04_AUTOMATION_ENGINE.md` | 缺少设备 `disconnect`/`connect`/`delete` 端点、通道切换端点、自动化规则 API 与自定义主题列表 API。 |
| `core/discovery.py` | 1,050 行 | `PluginManifest`、`DeviceProfile`、`CapabilityDeclaration`、`PluginWindowDeclaration`、`DiscoveryManager`（HID 2s / BLE 8s 扫描与插件加载） | `PLUGIN_SPEC.md`、`PLUGIN_SDK_AND_CAPABILITIES.md`、`DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md`、`02_REPO_ISOLATION_AND_RUNTIME.md` | 1. `CapabilityDeclaration.schema_def`（L158）为无类型 `dict[str, Any]`，未与 `runtime/sdk.py` 联合校验；且 `CapabilityDeclaration`（L153-158）与 `DeviceProfile`（L175-185）均强制 `extra="forbid"` 及 `schema_version: Literal["2.0"]`，演进需扩展为 `schema_version: Literal["2.0", "3.0"]` 以放行 `channel_constraints`、`control_schema` 与类型化 `MetricDescriptor`。<br>2. `_reconcile_devices()`（L920-934）将多端点折叠为 `endpoints_sorted[0]`，丢弃其余通道连接参数。<br>3. `PluginMatch`（L118-123）仅支持 `usb_hid`/`ble`，无云端/LAN/串口通道。<br>4. `scan_plugins()`（L505）已跳过 `.git` 隐藏目录，尚仅扫描单一 `self.plugins_dir`；`PluginManifest.to_public_dict()`（L268-281）排除 `plugin_dir`（L225）。 |
| `core/registry.py` | 436 行 | `normalize_logical_device_id()`、`DeviceRegistry`（SQLite `devices` 与 `device_endpoints`） | `DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md`、`03_DEVICE_MULTICONN_LIFECYCLE.md` | 1. `set_device_enabled()`（L415-423）与 `delete_device()`（L425-432）为 **0 调用方死代码**。<br>2. 无序列号设备回退到 `vid_pid_path` 导致同设备在 `devices.db` 分裂为两条 `hw:*`。<br>3. `device_endpoints` 缺通道状态、优先级与自动连接标记。 |
| `core/scheduler.py` | 1,169 行 | `ManagedInstance`、`InstanceScheduler`、`resolve_python_executable()`、TCP JSON-RPC 服务、进程守护与 SHM 推送 | `IPC_JSONRPC_AND_SHM.md`、`02_REPO_ISOLATION_AND_RUNTIME.md`、`03_DEVICE_MULTICONN_LIFECYCLE.md` | 1. `ManagedInstance.telemetry` 为实例级而非设备级。<br>2. `stop_instance()`（L807-821）直接杀进程而非单设备/单通道断连，会误伤同 `resource_lock_key` 设备。<br>3. 需保留 `ArchType.X86/X64` 路由，同时支持按需检查可选 `python32`。 |
| `core/i18n.py` | 389 行 | `I18nManager`、`load_plugin_locales`、`localize_ui_windows`、`localize_plugin_view`、`data/ui_settings.json` 读写 | `I18N_SPEC.md`、`PLUGIN_SPEC.md` | `localize_ui_windows`（L243-273）使用的 `window.<wid>.title`/`description` 未写入 `docs/PLUGIN_SPEC.md`；需补充 `control.*`（`button`/`toggle`/`slider`/`select`）、`automation.*` 与 `theme.*` 键空间规范。 |
| `runtime/__init__.py`、`runtime/sdk.py`、`runtime/instance_host.py` | 1 / 748 / 705 行 | `DeviceAdapter`、`CAPABILITY_MODELS`、`Telemetry`、`StatefulSwitch`、`RgbMatrix`、`Keymap`、`JsonRpcCodec`、`SharedMemoryFrameBuffer`、`WindowsNamedMutex`、`InstanceHost` | `PLUGIN_SDK_AND_CAPABILITIES.md`、`IPC_JSONRPC_AND_SHM.md`、`02_REPO_ISOLATION_AND_RUNTIME.md` | 1. `Telemetry.metrics` 缺类型/上下限/可自动化元数据。<br>2. `SwitchItem` 缺 `button` 原语，`request_full_upload` 与 `factory_reset` 被伪装为 `bool`。<br>3. `attach_device`/`detach_device`（L351-362）在全部 3 个插件中均为未实现空桩。<br>4. 缺 `runtime/ui_sdk.py` 隔离插件自定义窗口。 |
| `runtime/python64/` & `runtime/python32/` | 312.69 MB / 64.71 MB | Python 3.11.9 便携运行时（`python311._pth` 注入 `..\..`） | `02_REPO_ISOLATION_AND_RUNTIME.md`、`QUICKSTART_AND_BOOTSTRAP.md`、`ADR-001` | 仓库根目录无 `.gitignore` 与构建脚本；`python32` 仅因 `inphic.mouse` 32 位 DLL 存在（R2 评估详述）。 |
| `ui/`（7 个文件） | 4,723 行 | `__init__.py`、`app.py`、`api_client.py`、`theme.py`（1,130 行）、`widgets.py`（932 行）、`plugin_windows.py`（375 行）、`main_window.py`（1,803 行） | `05_UNIFIED_UI_AND_THEMING.md`、`UI_SDUI_AND_THEME_SPEC.md`、`HTTP_WS_API.md` | 1. 固定 `QtWidgets` 树，三种样式仅色板/圆角/3 处 QSS 边框差异，无自定义主题文件加载。<br>2. 缺少断连/删除/多通道切换与自动化规则管理界面。<br>3. `PluginWindowManager`（`ui/plugin_windows.py:215-217`）与 `ui/main_window.py:591` 硬编码 `workspace_root / "plugins"`，且允许插件直接导入 `ui.*` 并以 `importlib` 在进程内运行任意 `QDialog`（`V1b` 解耦缺陷）。 |
| `locales/{zh_CN,en_US}.json` | 各 195 行（193 键） | 基座全量 UI 翻译词典 | `I18N_SPEC.md` | 当前与现有 UI 对齐；后续需随 R3/R4/R5 扩展键空间。 |
| `plugins/README.md` | 26 行 | 插件目录说明 | `docs/PLUGIN_SPEC.md`、`02_REPO_ISOLATION_AND_RUNTIME.md` | 应精简为指向开源 `docs/` 的索引文件，留守开源库。 |
| `plugins/ecoflow.delta3/`、`inphic.mouse/`、`langtu.l1/` | 3 插件共 13 个设备配置 | 逆向协议 `adapter.py`、`devices/*.json`、`locales/*.json`、`native/`、`ecoflow.delta3/ui_window.py` | `02_REPO_ISOLATION_AND_RUNTIME.md`、`PRIVATE_PLUGIN_ISOLATION_GUIDE.md` | 1. **全部归入私密插件库**（含原生二进制及 `native/README.txt`）。<br>2. `ecoflow.delta3/ui_window.py:36-37` 违例导入 `ui.plugin_windows` 与 `ui.theme`，需解耦至 `runtime.ui_sdk`。<br>3. `ecoflow.delta3/native/README.txt:4` 含本机路径需脱敏。 |

### 4.2 文档同步治理机制（Doc-Sync Governance）

为杜绝“代码演进后文档滞后”（如当前 `PLUGIN_SPEC.md` 遗漏 `ui_windows`）再次发生，建立以下三层治理规则：

1. **契约优先变更顺序（Contract-First Workflow）**：
   - 新增或修改插件 Manifest 字段、Capability 类型、REST/WS 接口、JSON-RPC 方法、主题 Schema 或自动化 DSL 时，PR 必须同步更新 `docs/contracts/` 对应文件与 `docs/PLUGIN_SPEC.md`（若涉及重大架构边界变化，须新增 `docs/adr/ADR-xxx.md`）。
2. **自动化一致性校验门禁（CI Drift Check）**：
   - 在开源本体仓库 CI 中加入只读静态检查脚本（规划 `scripts/check_docs_sync.py`）：
     - 从 `core/discovery.py`、`runtime/sdk.py`、`core/i18n.py` 导出 JSON Schema / 枚举列表，校验 `docs/contracts/*.md` 中引用的字段名、事件名与枚举值一致；
     - 校验 `locales/zh_CN.json` 与 `locales/en_US.json` 键集合 100% 对称，且 `docs/PLUGIN_SPEC.md` 示例 JSON 可通过 `PluginManifest.model_validate()` 与 `DeviceProfile.model_validate()`。
3. **PR 审查核对清单（PR Checklist）**：
   - [ ] `docs/contracts/` 与 `docs/PLUGIN_SPEC.md` 是否已同步更新？
   - [ ] `locales/zh_CN.json` 与 `locales/en_US.json` 是否保持键对称？
   - [ ] 新增开源文档或示例中是否零包含私密插件代码、逆向密钥表、Vendor DLL 或本机用户路径（`<LOCAL_USER_DIR>\...`）？
   - [ ] 若变更影响插件开发范式或逆向标准，是否同步更新 `docs/prompts/` 模板？

---

## 5. 插件开发 Prompt 与插件协议逆向 Prompt（`docs/prompts/` 规划与可用模板）

### 5.1 `docs/prompts/` 组织方式与上下文引用机制

`docs/prompts/` 存放面向 AI 编程助手与硬件驱动研发人员的标准化任务 Prompt，直接引用开源本体内的稳定契约文档与 SDK 源码，确保生成出的插件代码天然符合 R2（零 `core.*`/`ui.*` 越界导入）、R3（多通道钩子与规范身份识别）、R4（类型化 `MetricDescriptor` 与 `button`/`toggle`/`slider`/`select`）与 R5（`runtime.ui_sdk` / SDUI 与 i18n）约束：

- `docs/prompts/README.md`：说明调用 Prompt 前需向模型提供的上下文文件清单（`docs/PLUGIN_SPEC.md`、`docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md`、`docs/contracts/I18N_SPEC.md`、`runtime/sdk.py`、`runtime/ui_sdk.py` 及待接入硬件的逆向报告）。
- `docs/prompts/PLUGIN_DEVELOPMENT_PROMPT.md`：新硬件插件开发标准 Prompt（完整可用模板见 5.2）。
- `docs/prompts/PLUGIN_REVERSE_ENGINEERING_PROMPT.md`：合法授权下的硬件协议逆向分析与洁净室规范提取 Prompt（完整可用模板见 5.3）。

---

### 5.2 插件开发 Prompt 完整模板（`docs/prompts/PLUGIN_DEVELOPMENT_PROMPT.md`）

以下模板可直接复制并替换 `{{...}}` 占位符后用于生产插件开发：

```markdown
# Role & Objective
你是一位精通 Windows 硬件驱动协议与 Python 进程隔离架构的插件开发工程师。请为 TAMP 本地硬件控制基座（Open-Source Core）开发一个新的独立硬件插件：`{{PLUGIN_ID}}`（部署目标为私密插件仓库 `plugins/{{PLUGIN_ID}}/`）。

# Mandatory Reference Contracts (Read Before Writing Any Code)
在编写任何代码前，你必须阅读并严格遵守以下本体仓库契约与源码（只读参考，严禁修改本体文件）：
1. `docs/PLUGIN_SPEC.md`（目录结构、manifest 字段、devices/*.json 与 locales/*.json 规范）
2. `docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md`（DeviceAdapter 生命周期、多通道钩子、MetricDescriptor、ControlSchema、UI SDK 边界）
3. `docs/contracts/IPC_JSONRPC_AND_SHM.md`（TCP JSON-RPC 2.0 与 40B 头 SharedMemoryFrameBuffer 约束）
4. `docs/contracts/I18N_SPEC.md`（多语言键空间与对称性要求）
5. `runtime/sdk.py` 与 `runtime/ui_sdk.py`（实际运行期基类与 Pydantic 模型定义）
6. 硬件协议输入规范：`{{PROTOCOL_SPEC_OR_RE_NOTE_PATH}}`

# Architectural Hard Rules (Zero Tolerance)
1. **依赖边界绝对隔离**：
   - 插件代码（`adapter.py` 及自定义 UI 描述）**只能**导入标准库、自身声明的第三方包，以及 `runtime.sdk` / `runtime.ui_sdk`。
   - **严禁** `import core.*` 或 `import ui.*`（严禁直接引用 `PySide6.QtWidgets` 内部宿主类或 `ui.theme.ThemeTokens`）。
2. **禁止直接复制外部开源代码**：
   - 严禁直接复制现有开源项目的核心协议或驱动实现代码；必须基于协议规范独立编写洁净实现。
3. **架构选择原则（`x64` 优先、`x86` 仅作隔离兜底）**：
   - 优先使用 `"arch": "x64"`（纯 Python + `bleak` / 64 位 `hidapi` / `ctypes.WinDLL` 绑定 Windows 原生 64 位系统库 `hid.dll`、`setupapi.dll`、`kernel32.dll`、`bcrypt.dll`）。
   - **仅当**厂商闭源 DLL 只有 32 位 PE（`0x014C`）且无法在短周期内以纯 Python 重构替代时，才允许声明 `"arch": "x86"` 并将其放入 `native/x86/`，由基座路由至 `runtime/python32/python.exe`。
   - **严禁**将 `System32` 系统 DLL 复制到 `native/` 目录。
4. **隐私与凭据卫生**：
   - 严禁在代码、注释、JSON 或 `native/README.txt` 中写入本机用户路径（如 `<LOCAL_USER_DIR>\...`）、明文账号密码、Token 或真实设备序列号。
   - 用户态凭据/缓存必须通过基座提供的插件数据目录（`data/plugins/{{PLUGIN_ID}}/`）读写，严禁写入 `plugins/{{PLUGIN_ID}}/` 源码目录。

# Required Deliverables under `plugins/{{PLUGIN_ID}}/`
1. `manifest.json`：
   - 声明 `schema_version`、`id`、`name`、`version`、`entry`、`entry_class`、`arch`、`run_mode`（`persistent` 或 `on_demand`）、`shm`（若支持高频 RGB 矩阵）、`dependencies`（`native_dlls`、`python_packages`、`os_min_build`）、`devices_dir="devices"`、`locales_dir="locales"`、`resource_lock_key`、`conflicting_processes`、`conflict_policy`。
   - 若需要独立设置/配对/账号窗口，通过 `ui_windows` 声明，并优先使用 `runtime.ui_sdk` 声明式 SDUI Schema。
2. `devices/<model>.json`（每个支持型号独立一个文件）：
   - 正确设置 `match_priority`（专用有线/精确匹配设 `100`，共用 2.4G 接收器或泛化回退设 `50`）。
   - 完整配置 `match`（`usb_hid`、`ble` 或扩展通道匹配规则，明确 `transport_hint` 如 `wired`/`dongle_24g`/`ble`/`cloud_mqtt`）与 `logical_id_strategy`（按 `serial_number` -> `feature_signature` -> `mac_address` -> `vid_pid_path` 降级）。
   - 能力声明严格遵循联合契约：
     - `telemetry`：使用**类型化 `MetricDescriptor`** 字典声明所有可导出指标（`value_type: int|float|bool|string|enum`、`unit`、`min_value?`、`max_value?`、`step?`、`enum_options?`、`readable: true`、`automatable: true/false`），确保通用自动化引擎（R4）与统一 UI（R5）可直接消费。
     - 控制能力（`control_schema` / `stateful_switch` 演进契约）：严禁再将一次性动作伪装为 `bool`！必须显式区分：
       - `button`：无状态单次触发动作（如恢复出厂设置、主动全量上报）
       - `toggle`：持久化/有状态布尔开关
       - `slider`：数值范围调节（必须提供 `min_value`、`max_value`、`step`、`unit`）
       - `select`：离散枚举选择（必须提供 `options`）
     - 若有矩阵灯效/按键映射，按规范声明 `rgb_matrix`（含行列坐标与 `supported_transports`）与 `keymap`（如仅限有线通道则显式标注通道约束）。
3. `adapter.py`：
   - 继承 `runtime.sdk.DeviceAdapter`。
   - 完整实现生命周期与**多通道感知钩子**：
     - `init(context: DeviceContext)`：通过 `load_plugin_device_profiles()` 与 `resolve_device_profile()` 识别子型号，若可读取硬件真实序列号/MAC，返回 `canonical_serial` / `mac_address` 以支持跨通道身份归并（R3）。
     - `attach_channel(channel_id, transport, hardware_params, config)` / `detach_channel(channel_id)` / `set_primary_channel(channel_id)`：支持同一物理设备多连接并存与无损切换（不得留空桩）。
     - `set_state(capability, payload)`：按控制原语类型处理（校验范围、区分单次 `button` 执行与有状态配置写入，必要时按 `supported_transports` 路由通道）。
     - `render_frame(self, frame_data: memoryview, header: FrameHeader) -> None`：若启用 SHM，高效消费 `SharedMemoryFrameBuffer` 传入帧数据与帧头元数据（`runtime/sdk.py:340`）；否则安全 no-op。
     - `poll_status() -> StatusReport`：上报 `per_device_status`、`per_device_telemetry`（按 `logical_device_id` 隔离）及 `per_channel_status`。
     - `shutdown()`：幂等释放所有句柄、线程、Socket 与原生资源。
4. `locales/zh_CN.json` 与 `locales/en_US.json`：
   - 键集合必须 **100% 对称**，覆盖：`plugin.name/description`、`device.<id>.name/description`、`capability.<name>`、`metric.<id>`、`control.<id>.label` / `switch.<id>.label`、`control.<id>.options.<opt>`、`key.<id>`、`window.<wid>.title/description`。
5. `native/<arch>/`（仅当存在合法必需的第三方闭源 DLL 或只读数据资产时）与脱敏后的 `native/README.txt`。

# Verification Checklist (Self-Check Before Reporting)
1. 静态检查：`plugins/{{PLUGIN_ID}}/` 中无任何 `core.` 或 `ui.` 导入；无硬编码个人路径/Token。
2. Schema 校验：使用工作区对应架构 Python 运行 `PluginManifest.model_validate` 与 `DeviceProfile.model_validate` 全部通过；`zh_CN.json` 与 `en_US.json` 键集完全一致。
3. 进程隔离实测：确认 `adapter.py` 可在 `runtime/python64/python.exe`（或 `arch="x86"` 时在 `runtime/python32/python.exe`）下无报错导入并完成契约实例化，且 `rgb_matrix`（若启用）通过 `SharedMemoryFrameBuffer` 40B 头校验。
```

---

### 5.3 插件协议逆向分析 Prompt 完整模板（`docs/prompts/PLUGIN_REVERSE_ENGINEERING_PROMPT.md`）

以下模板用于指导授权硬件的协议逆向分析，输出**洁净室协议规格说明书**与**脱敏原生依赖说明**，可直接衔接 5.2 开发 Prompt：

```markdown
# Role & Legal / Clean-Room Boundary
你是一位精通 Windows PE/Android ELF 逆向工程与 USB HID / BLE GATT / 网络硬件协议分析的安全研究与驱动架构师。
你的任务是对**用户拥有合法使用权与分析授权的硬件及配套官方软件**（目标设备：`{{DEVICE_MODEL}}`，官方软件/安装包路径：`{{TARGET_ARTIFACT_PATH}}`）进行协议分析，提取出完整、可验证的通信协议规范，用于编写 TAMP 平台的独立插件。

# Non-Negotiable Red Lines
1. **禁止直接复制上游代码**：严禁直接复制官方反编译伪代码、现有开源项目驱动源码或受版权保护的文本资源；必须将分析结论抽象为**洁净室（Clean-Room）通信协议规范文档**（帧结构、命令字、状态机、校验与加解密算法数学描述）。
2. **严格脱敏**：输出到任何文档（包括 `native/README.txt`）时，**必须剥离**分析机的个人目录路径（如将 `<LOCAL_USER_DIR>\Downloads\xxx.apk` 记为 `<official-apk-vX.Y.Z>`）、个人设备真实 MAC/SN、云端账号 Token 与私钥。
3. **最小原生依赖原则**：优先评估能否用 64 位纯 Python + Windows 原生系统库（`hid.dll`/`setupapi.dll`/`kernel32.dll`/`bcrypt.dll`/`bleak`）完成协议通信；仅在绝对必要时才保留 32 位闭源 DLL 依赖并记录充分证据。

# Step-by-Step Reverse Engineering Workflow

## Step 1: 资产形态与架构侦察（Static Triage）
1. 识别官方软件栈形态：
   - **Windows 桌面驱动**：检查安装目录 PE 文件（`exe`/`dll`）的 COFF Machine 头（`0x8664` x64 vs `0x014C` x86）、导入表（`hid.dll`、`setupapi.dll`、`WinUsb`、`bcrypt.dll`、`libusb`）及静态资源文件（如设备布局 `layouts/*.xml`、型号配置 JSON/INI）。
   - **Android APK / 跨平台客户端**：检查 `lib/arm64-v8a/*.so` 或 `.dex` JNI 绑定、Proto/JSON 定义与静态查找表。
2. 判定通信传输层：USB HID（Interrupt Output/Input vs Control Feature Report）、BLE GATT（Service/Characteristic UUIDs）、串口/TCP/UDP 或云端 HTTPS/MQTTS。

## Step 2: 运行时路由决策（x64 Native-Free vs x86 Isolation）
对提取的原生调用链做如下决策，并给出明确结论：
- **情况 A（推荐 -> `arch="x64"`）**：底层只是标准 Win32 HID / WinRT BLE / 系统 CNG 加密，或算法（CRC8/CRC16/ECDH/Protobuf）完全可由纯 Python + 系统 DLL `ctypes` 复现 -> **不打包任何第三方 DLL**，`native_dlls: []`。
- **情况 B（兜底 -> `arch="x86"`）**：存在复杂未解混淆逻辑且仅以 32 位 x86 DLL（`0x014C`）导出高层 API -> 记录必需 DLL 最小集合、导出函数签名、调用约定（`cdecl` vs `@N stdcall`）与 32 位结构体字节布局（`ctypes.sizeof`），放入 `native/x86/`，并在文中注明后续迁移至 x64 纯 Python HID 的可行性。

## Step 3: 协议栈逐层拆解与校验提取
输出以下结构化表格与字节级定义（全十六进制标注字节偏移）：
1. **设备识别与通道指纹**：VID / PID / UsagePage / Usage / Interface / BLE Service UUID / 广播制造商数据格式；明确设备真实序列号或型号字节在协议中的读取命令（用于 R3 跨有线/2.4G/BLE 身份归并）。
2. **物理帧格式与分包规则**：Report ID、包长（如 8B Feature / 65B Interrupt）、包头魔数、命令码（Cmd）、序列号/包序号、负载长度、校验算法（精确标明 CRC 多项式/初值/反射/异或或字节求和规则）、ACK/重试时序与双端点（如独立控制端点 vs OSD 事件通知端点）交互流程。
3. **认证、加密与密钥派生（如适用）**：握手状态机时序图、曲线/密钥算法（如 ECDH 曲线参数、AES 模式与 IV 处理）、只读常量查找表提取位置与校验摘要（MD5/SHA256，不附带个人凭证）。
4. **控制寄存器与遥测映射表**：
   - 遥测读数 -> 映射为 R4 `MetricDescriptor`（字段名、数据类型、单位、精度/缩放因子、合法范围）。
   - 写入指令 -> 映射为 R4 `ControlSchema`：明确标注哪些属于**无状态单次触发 `button`**（如恢复出厂、请求全量上报）、哪些属于 **`toggle`**、哪些属于 **`slider`**（范围/步长）及 **`select`**（枚举值表）。
   - 矩阵灯效（行列坐标、颜色字节序 RGB/BGR、帧率上限）与按键映射（物理键 ID -> HID Usage / 宏格式、通道限制如仅限有线写入）。

# Required Outputs
1. **洁净室协议规格书（Clean-Room Protocol Spec）**：可直接作为 `PLUGIN_DEVELOPMENT_PROMPT.md` 的 `{{PROTOCOL_SPEC_OR_RE_NOTE_PATH}}` 输入，覆盖上述 Step 1–Step 3 全部内容。
2. **脱敏后的 `native/README.txt` 草案**：仅记录软件版本（脱敏路径）、目标架构（`x64`/`x86`）、系统/原生 DLL 绑定清单、只读数据表提取校验和与 SxS 安全声明（严禁复制系统 DLL）。
3. **Plugin Capability 映射草案**：初步给出 `devices/<model>.json` 的 `match`、`capabilities`（`telemetry` + `control_schema` + `rgb_matrix` + `keymap`）与 `profile_params` 骨架。
```

---

## 6. R1 规划验收自检表

- [x] 覆盖现有全部散落文档诊断（`docs/PLUGIN_SPEC.md` 204 行、`plugins/README.md` 26 行、`plugins/ecoflow.delta3/native/README.txt` 36 行、`plugins/langtu.l1/native/README.txt` 20 行）。
- [x] 给出完整目标 `docs/` 目录结构树（含 `ARCHITECTURE.md`、`architecture/`、`contracts/`、`guides/`、`prompts/`、`adr/`）。
- [x] 给出核心契约文档清单，全面对齐 R2–R5 跨模块接口（SDK & `runtime/ui_sdk.py`、typed `MetricDescriptor`、`ControlSchema` 显式区分 `button`/`toggle`/`slider`/`select`、IPC/SHM、HTTP/WS、R3 三层设备模型与生命周期、R4 自动化 DSL、R5 统一 UI 主题包与 SDUI、i18n）。
- [x] 给出文档与现有代码目录（`core/`、`runtime/`、`ui/`、`plugins/`、`locales/`）的 1:1 对齐矩阵、漂移诊断与 CI/PR 同步治理机制。
- [x] 完整规划 `docs/prompts/` 并提供可直接使用的**插件开发 Prompt** 与**插件协议逆向分析 Prompt**。
