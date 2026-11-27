# R3：单设备多连接与设备生命周期管理架构设计

> **文档定位**：本文档定义 TAMP Control 平台（`d:\TAMP\control`）在 **R3（单设备多连接与设备生命周期管理）** 域的顶层架构设计，覆盖现状精准诊断、三层统一设备与连接模型（`LogicalDevice` ↔ `ChannelEndpoint` ↔ `ConsumerLease`）、“断连”与“从设备列表删除”完整状态机与生命周期边界，以及 SQLite Schema / JSON-RPC 2.0 / REST & WebSocket 契约演进。
>
> **设计范围声明**：本文档为纯架构规划与契约设计产出，**不直接修改**任何现有源码或数据库文件。所有现状诊断均基于对现有代码与 `data/devices.db` 的直接只读核验。

---

## 1. 跨模块契约对齐与设计目标

为确保 R3 与 R1（文档体系）、R2（本体开源与全插件私密库隔离）、R4（通用自动化引擎）及 R5（统一 UI 与可扩展主题体系）无缝衔接，R3 严格遵循以下平台级不变量：

1. **SDK 边界隔离（对齐 R1 / R2）**：新增多通道适配钩子与状态结构全部定义在 `runtime/sdk.py` 中，私密插件（`plugins/*`）**仅**通过 `runtime.sdk` 与核心交互，禁止反向导入 `core.*` 或 `ui.*`。
2. **统一连接仲裁底座（对齐 R4）**：所有上层消费者（R5 桌面 UI、R4 `AutomationEngine`、外部 REST/WS 调用方、插件自定义窗口）不再直接耦合 `InstanceScheduler` 子进程，而是统一向 `core/broker.py`（`ConnectionBroker`）申请带优先级的 `ConsumerLease` 租约，实现零重复轮询的遥测扇出、命令排队仲裁与 `on_demand` 引用计数保活。
3. **统一生命周期语义（对齐 R4 / R5）**：R3 定义的 9 态生命周期（`Discovered`、`Connecting`、`Online`、`Degraded`、`Standby`、`Disconnecting`、`Disconnected`、`Offline`、`Deleted`）与 `desired_state` (`connected` | `disconnected`) 原生同步至：
   - **R4 自动化引擎**：设备 `Disconnected` 时自动暂停依赖规则或触发 `device_lifecycle_event`；设备 `Deleted` 时级联将关联规则标记为 `orphaned` 并禁用，避免运行期异常。
   - **R5 统一 UI**：设备列表直观呈现多通道徽章、通道切换器、设备级/通道级“断开连接/重新连接”按钮，以及“从设备列表删除”确认流与在插硬件防复活管理。
4. **R1 契约归档映射**：本文档定义的接口与 Schema 在 R1 文档体系中对应：
   - `docs/architecture/03_DEVICE_MULTICONN_LIFECYCLE.md`（本架构蓝图）
   - `docs/contracts/DEVICE_MULTICONN_LIFECYCLE_CONTRACT.md`（核心契约规范，内置 `data/devices.db` SQLite v2 迁移 Schema）
   - `docs/contracts/PLUGIN_SDK_AND_CAPABILITIES.md`（`DeviceAdapter` v3 多通道契约）
   - `docs/contracts/IPC_JSONRPC_AND_SHM.md`（JSON-RPC 2.0 与 40B 头 SHM 契约）

---

## 2. 现状问题精准诊断（基于真实代码与 DB 证据）

通过对 `core/`、`runtime/`、`ui/`、`plugins/*` 及 `data/devices.db` 的逐行审计，当前单设备多连接与生命周期管理存在 **5 个结构性根因缺陷**：

### 2.1 发现收敛坍缩为单一主端点

- **代码证据**：`DiscoveryManager._reconcile_devices()`（`core/discovery.py:920-934`）在合并 `_hid_candidates` 与 `_ble_candidates` 后，按 `TRANSPORT_PRIORITY`（`wired:4 > usb_hid:3 > dongle_24g:2 > bluetooth_hid:1 > ble:0`，`core/discovery.py:30-36`）排序，随后执行：
  ```python
  primary = endpoints_sorted[0].model_copy(deep=True)
  primary.available_transports = list(dict.fromkeys(ep.transport for ep in endpoints_sorted))
  ...
  next_active[logical_id] = primary
  ```
- **直接后果**：除优先级最高的 `endpoints_sorted[0]` 外，其余在线通道的 `endpoint_key`、`hardware_params`（如 `vid`、`pid`、`path`、`interface_number`）全部在内存中被丢弃，仅剩一个无上下文的 `available_transports: list[str]` 字符串数组。系统无法同时持有或并行调度一条物理设备的多个在位连接通道。

### 2.2 无硬件序列号时的身份分裂与孤儿行残留（`data/devices.db` 实证）

- **代码证据**：`normalize_logical_device_id()`（`core/registry.py:52-98`）依次检查 `serial_number` → `feature_signature` → `mac_address` → `vid_pid_path`。当双模外设（例如鼠标的有线接口与 2.4G 接收器）未在 USB 描述符暴露一致的有效 `serial_number`（或被 `_clean_serial()` 过滤为无效值 `core/registry.py:15-40`）时，算法退化至 `vid_pid_path` 分支（`core/registry.py:80-94`），以 `f"{vid}|{pid}|{iface}|{raw_path}"` 计算 SHA-256 截断摘要 `{ns}:hw:{digest}`。
- **数据库实证**（只读查询 `d:\TAMP\control\data\devices.db`）：
  - `devices` 表共 5 行，`device_endpoints` 表共 4 行：
    1. `langtu.l1:sn:8545124150353131`（`plugin_id='langtu.l1'`, `device_profile_id='l1_k600t'`, `active_transport='dongle_24g'`, `status='Online'`）
    2. `inphic.mouse:hw:3400231ca44399bc`（`plugin_id='inphic.mouse'`, `device_profile_id='in9_pro'`, `active_transport='dongle_24g'`, `pid='0xfa65'`, `status='Online'`）
    3. `inphic.mouse:hw:1e8e99046deb7787`（`plugin_id='inphic.mouse'`, `device_profile_id='in9_pro'`, `active_transport='wired'`, `pid='0xfa95'`, `status='Online'`）
    4. `ecoflow.delta3:mac:588C8143898A`（`plugin_id='ecoflow.delta3'`, `device_profile_id='delta3'`, `active_transport='ble'`, `status='Online'`）
    5. **`inphic.in9_pro:hw:3400231ca44399bc`**（`plugin_id='inphic.in9_pro'`, `device_profile_id=None`, `active_transport='dongle_24g'`, `status='Offline'`, `enabled=1`）
- **问题分析**：
  - **同体分裂**：同一只物理 **INPHIC IN9 PRO** 鼠标因为有线（`0xFA95`）和 2.4G 接收器（`0xFA65`）的 VID/PID/Path 不同且缺失统一 USB Serial，被强行分裂为两条独立的 `logical_device_id` 记录（`hw:3400231ca44399bc` 与 `hw:1e8e99046deb7787`），配置（`config_json`）、遥测和 UI 列表项全部分裂。
  - **历史孤儿残留**：插件重构前的旧 ID `inphic.in9_pro:hw:3400231ca44399bc` 已无对应插件且永久处于 `Offline`，但在当前平台下无任何接口可以删除它。

### 2.3 `PluginMatch` 传输模型封闭，无法表达网络/云/串口通道

- **代码证据**：`PluginMatch`（`core/discovery.py:118-123`）仅定义了两个字段：`usb_hid: list[UsbHidMatch]` 与 `ble: list[BleMatch]`。
- **典型受阻案例（`plugins/ecoflow.delta3`）**：
  - `adapter.py` 仅能通过 BLE GATT 连接设备（`bleak`）。
  - 与此同时，同一插件的 `ui_window.py:79-362` 中实际实现了完整的官方云端 HTTPS 客户端（`EcoFlowCloudClient`）及 MQTT 凭证探测（`mqtt_summary` 保存于 `data/plugins/ecoflow.delta3/account.json`），但在 Core 的设备/通道模型中**根本不存在 `cloud_mqtt`、`lan_tcp`、`serial` 等通道类型**。导致 BLE 与 Cloud MQTTS 无法在同一 `LogicalDevice` 下并存、协同或自动故障切换。

### 2.4 子进程单通道参数化与 `DeviceAdapter` 多连接钩子空壳化

- **代码证据**：
  - `InstanceScheduler._spawn_instance_locked()`（`core/scheduler.py:648-657`）启动 `runtime/instance_host.py` 时，命令行仅传递标量 `--transport` 与单个 `--hardware-params-b64`。
  - `DeviceAdapter.attach_device()` 与 `detach_device()`（`runtime/sdk.py:351-362`）虽定义了默认空实现（仅返回 `{"attached": logical_device_id}` / `{"detached": logical_device_id}`），但经检查 `plugins/ecoflow.delta3/adapter.py`、`plugins/inphic.mouse/adapter.py`、`plugins/langtu.l1/adapter.py`，**三个插件无一实现这两个方法**。
  - `handle_device_updated()`（`core/scheduler.py:489-536`）在通道切换时发送 `RpcMethod.DEVICE_ATTACH` 给工作进程，实际落到空桩上，导致热切换连接往往无效或只能依赖插件内部自建兜底逻辑（如 `InphicTransport.connect` 在 `inphic.mouse/adapter.py:941-970` 内硬编码 `Wired > FA65 > FA60`，`LangtuL1` 在 `langtu.l1/adapter.py:1022-1031` 内将 `keymap` 写死为仅支持 `wired`）。
  - `StatusReport`（`runtime/sdk.py:198-207`）仅有 `per_device_status`，缺少 `per_device_telemetry` 与 `per_channel_status`，`ManagedInstance.telemetry`（`core/scheduler.py:88`）也是实例级标量。

### 2.5 “断连”与“从设备列表删除”全链路缺失与误杀风险

| 缺失环节 | 精确代码证据 | 真实运行后果 |
|---|---|---|
| **DB 方法为死代码** | `DeviceRegistry.set_device_enabled()`（`core/registry.py:415-423`）与 `DeviceRegistry.delete_device()`（`core/registry.py:425-432`）在 `core/`、`runtime/`、`ui/` 中均 **0 调用者**。 | `devices.enabled` 字段形同虚设；数据库行无法通过正常业务链路禁用或清理。 |
| **实例停止 ≠ 设备断连** | `InstanceScheduler.stop_instance()`（`core/scheduler.py:807-821`）仅终止子进程，不从 `self.instances`/`self.device_to_instance` 摘除设备、不更新 `devices.status`；且 `dispatch_command()`（`1007`）会立即重新拉起进程。 | 无法表达“用户主动断连”；且对于共享 `resource_lock_key` 的多设备接收器，停实例会**连坐杀死同接收器上的所有兄弟设备**。 |
| **无 REST API 契约** | `core/main.py:363-489` 仅有设备查询/配置/下发和 `/api/v1/instances/{id}/stop`，无任何 `/devices/{id}/disconnect`、`/connect` 或 `DELETE /api/v1/devices/{id}`。 | 上层 UI、自动化引擎和外部脚本无法触发设备或通道的断连与删除。 |
| **无 UI 操作入口** | `ui/api_client.py:92-177` 与 `ui/main_window.py:376-513` 无断开、连接、删除按钮或右键菜单。 | 用户只能拔线或手动删库。 |
| **缺乏在插硬件抑制** | `DiscoveryManager._hid_loop`（2s）与 `_ble_loop`（8s）（`core/discovery.py:1013-1033`）无条件将匹配硬件写入 `upsert_discovered_device()` 并触发 `_on_arrived`。 | 即使暴露了 `delete_device()` 或 `set_device_enabled(False)`，还插在 USB 口上的设备会在 2 秒后被轮询重新建档并自动拉起，用户感知为“删不掉 / 断不开”。 |

---

## 3. 三层统一设备与多连接领域模型

为彻底解耦“设备身份”、“物理/网络通信路径”与“上层并发消费者”，R3 引入三层领域模型：**`LogicalDevice` ↔ `ChannelEndpoint` ↔ `ConsumerLease`**。

```text
+-----------------------------------------------------------------------------------+
| Layer 3: 上层消费者与共享访问仲裁 (ConsumerLease & ConnectionBroker)               |
|  [R5 Unified UI]     [R4 AutomationEngine]     [External API]     [PluginWindow]  |
|   lease: control      lease: observe/control    lease: observe     lease: control |
+-----------------------------------+-----------------------------------------------+
                                    | acquire_lease / subscribe / submit_command
                                    v
+-----------------------------------------------------------------------------------+
|                        ConnectionBroker (core/broker.py)                          |
|  1. 遥测扇出 (TelemetryBus / StateStore)   2. 按设备/互斥锁串行化写队列与冲突仲裁     |
|  3. 能力-通道路由矩阵解析                   4. on_demand 引用计数保活 (Idle-Hold)   |
+-----------------------------------+-----------------------------------------------+
                                    | channel.attach / channel.detach / set_state
                                    v
+-----------------------------------------------------------------------------------+
| Layer 1 & 2: LogicalDevice (逻辑设备)  1 <---> N  ChannelEndpoint (通信通道)       |
|  LogicalDevice: ecoflow.delta3:sn:P231...   |  LogicalDevice: inphic.mouse:canon:..|
|   - desired_state: connected                |   - channel_policy: auto_priority   |
|   - channel_policy: concurrent              |   - ch_1: wired (0xFA95, prio=40)   |
|   - ch_a: ble (Online, rssi=-62)            |   - ch_2: dongle_24g (0xFA65, 20)   |
|   - ch_b: cloud_mqtt (Online, rtt=48ms)     |                                     |
+-----------------------------------+-----------------------------------------------+
                                    | InstanceScheduler (按 arch/lock 托管 worker)
                                    v
+-----------------------------------------------------------------------------------+
| Isolated Worker Process (runtime/instance_host.py + DeviceAdapter v3)             |
|   python64 (x64) / python32 (x86)  <--- TCP JSON-RPC 2.0 + 40B-Header SHM --->    |
+-----------------------------------------------------------------------------------+
```

### 3.1 Layer 1：`LogicalDevice`（逻辑设备层）

`LogicalDevice` 代表用户心智中的**一台真实物理硬件**，无论其当前通过几条线缆、无线接收器或云端通道接入。

#### 核心模型字段
- `logical_device_id: str`：主规范化唯一标识（如 `inphic.mouse:sn:...` 或 `ecoflow.delta3:sn:...`）。
- `canonical_id: Optional[str]`：硬件握手后确认的强全局身份（如固件 SN、BLE MAC 或接收器配对地址）。
- `plugin_id: str` / `device_profile_id: Optional[str]`：归属插件及解析后的具体型号 Profile。
- `display_name: str`：用户可自定义或 i18n 解析后的展示名称。
- `desired_state: Literal["connected", "disconnected"]`：用户的持久化意图状态（替代并语义化原 `enabled` 布尔值）。
- `lifecycle_state: DeviceLifecycleState`：见第 4 节 9 态状态机。
- `channel_policy: Literal["auto_priority", "prefer_channel", "concurrent"]`：多通道调度策略：
  - `auto_priority`：按通道有效优先级自动选择最优在线通道为主通道，主通道断开时无缝切换至次高在线通道（默认用于键鼠双模）。
  - `prefer_channel`：锁定用户指定的 `preferred_channel_id`，仅当该通道不可用且允许回退（`allow_fallback=True`）时降级。
  - `concurrent`：允许多个通道同时保持连接并按**能力-通道矩阵**分流读写或互为热备（默认用于 `ecoflow.delta3` 的 `ble` + `cloud_mqtt`）。
- `preferred_channel_id: Optional[str]`：用户偏好的主通道 ID。

#### 握手后规范化身份对账与手动合并（Canonical ID Reconciliation & Alias Merge）
针对 `data/devices.db` 中 INPHIC 鼠标有线/2.4G 分裂成两个 `hw:*` 行的根因缺陷，设计双层身份收敛机制：
1. **自动合并（Post-Handshake Reconciliation）**：
   - `DeviceAdapter.init()` 与 `poll_status()` 允许在返回的 `init_result` / `StatusReport.canonical_identities` 中上报握手后从硬件协议读出的真实标识：
     ```json
     {
       "logical_device_id": "inphic.mouse:hw:1e8e99046deb7787",
       "canonical_serial": "IN9P-A8F30219",
       "mac_address": "E4:AA:EC:12:34:56",
       "device_profile_id": "in9_pro"
     }
     ```
   - `DeviceRegistry.reconcile_canonical_identity()` 收到强身份后：
     1. 按 `canonical_serial` / `mac_address` 计算规范主 ID（例如 `inphic.mouse:sn:IN9P-A8F30219`），或检索是否已存在持有相同 `canonical_id` 的现有 `LogicalDevice`。
     2. 若当前存在两条分裂记录（如 `hw:3400231ca44399bc` 与 `hw:1e8e99046deb7787`），事务性将两者的 `device_endpoints` 迁移至同一规范 `LogicalDevice` 下，按时间戳合并 `config_json`（最新修改优先），删除冗余分裂主行，并在 `device_id_aliases` 表写入旧 ID → 新 ID 的重定向映射。
     3. 通过 `ConnectionBroker` 通知 R4 `AutomationEngine` 自动重写规则中的设备引用（或透明按别名解析），并在 WebSocket 广播 `device.identity_merged`。
2. **手动绑定/合并与拆分（Manual Alias Merge / Split）**：
   - 针对硬件完全不透传任何可关联序列号/MAC 的极端情况，提供显式接口 `POST /api/v1/devices/{target_id}/merge`（传入 `source_logical_device_id`）及 `POST /api/v1/devices/{id}/endpoints/{endpoint_key}/split`。
   - 合并操作将源设备的全部 `ChannelEndpoint` 迁入目标 `LogicalDevice`，并在 `device_id_aliases` 标记 `alias_type='manual_merge'`，后续热插拔继续命中合并后的目标设备。

#### 空序列号 `resource_lock_key` 防碰撞策略（修复 `inphic.mouse` 实证缺陷）
- **根因问题**：`plugins/inphic.mouse/manifest.json:38` 声明 `"resource_lock_key": "dongle:{vid}:{serial}"`，而 `core/discovery.py:636-643` 对缺失序列号统一回退为 `serial or "unknown"`，导致两台无序列号的 INPHIC 端点（如 `wired` `0xFA95` 与 `dongle_24g` `0xFA65`，甚至两只不同的无序列号 INPHIC 鼠标）全部碰撞到同一锁键 `"dongle:0x1d57:unknown"`，被强行塞入同一个仅持单 `_ctrl_dev` 句柄的 v2 `ManagedInstance` 中。
- **确定性回退规则**：当设备描述符的 `serial` 为 `None`/空字符串（或被 `_clean_serial()` 过滤为无效值）时，`DiscoveryManager._render_lock_key()` **严禁**退化为 `"unknown"`，必须自动回退为 **`dongle:{vid}:{pid}:{stable_path}`**（若模板未包含 `{pid}`/`{stable_path}` 则按端点锁定 `ep:{endpoint_key}`）。
- **合并后收敛**：各无序列号端点先在独立锁下安全完成初始化与握手；仅当 `DeviceRegistry.reconcile_canonical_identity()` 根据协议回传的真实 `canonical_serial`/MAC/接收器配对 ID 确认它们属于同一物理硬件（或物理共享同一接收器端口）后，才迁移至同一规范 `LogicalDevice` 与对应物理共享锁键。

### 3.2 Layer 2：`ChannelEndpoint` & 多通道路由（物理/网络通信通道层）

#### 统一传输类型矩阵
扩展原仅限于 USB HID/BLE 的 `TRANSPORT_PRIORITY`，定义全平台 8 类标准传输通道：

| `transport` 枚举值 | 默认优先级 | 发现方式 | 典型硬件/业务场景 |
|---|---:|---|---|
| `wired` | 80 | USB HID / Bulk 枚举 | 有线直连键鼠（`langtu.l1` `0x4D5C`、`inphic.mouse` `0xFA95`） |
| `usb_hid` | 70 | USB HID 枚举 | 通用有线 USB HID 外设 |
| `serial` | 60 | Win32 COM 口枚举（扩展预留） | 串口调试设备、工业控制器 |
| `dongle_24g` | 50 | USB 接收器 HID 枚举 | 2.4G 无线接收器（`langtu.l1` `0x7FFF`/`0x8FFF`、`inphic.mouse` `0xFA65`/`0xFA60`） |
| `lan_tcp` | 40 | mDNS / UDP 广播 / 手动配置 | 局域网直连主机、智能插座/电源 |
| `bluetooth_hid` | 30 | HID-over-GATT / 经典蓝牙 HID | 蓝牙模式键鼠 |
| `ble` | 20 | WinRT `BleakScanner` | 低功耗蓝牙直连（`ecoflow.delta3` `58:8C:81:43:89:8A`） |
| `cloud_mqtt` | 10 | 插件云凭证注册（虚拟发现源） | 云端 MQTTS 远程控制与遥测（`ecoflow.delta3` 账号绑定设备） |

#### 通道声明与虚拟发现扩展 (`core/discovery.py`)
1. **扩展 `PluginMatch`**：除保留 `usb_hid`、`ble` 外，新增可选 `serial: list[SerialMatch]`、`lan_tcp: list[LanMatch]`、`cloud_mqtt: list[CloudMatch]`。
2. **第三方发现源注册（Provider Registry）**：`DiscoveryManager` 支持由已加载插件或核心服务注册“合成端点提供者（Synthetic Endpoint Provider）”。例如当用户在 `ecoflow.delta3` 账号窗口完成登录后，`data/plugins/ecoflow.delta3/account.json` 中的 `devices` 与 `mqtt_summary` 可向 `DiscoveryManager` 注册对应 `sn` 的 `cloud_mqtt` 端点（`endpoint_key = "mqtt:ecoflow:{sn}"`），若该设备同时存在 `ble` 端点且 `sn` 匹配，自动挂载到同一 `LogicalDevice` 名下成为其第二条通道。

#### `ChannelEndpoint` 运行时实体与健康指标
每条通道维护独立状态，不再被彼此覆盖：
- `channel_id: str`（同一 `LogicalDevice` 下唯一，如 `ch_wired_fa95`、`ch_ble_588c`、`ch_cloud_mqtt`）
- `endpoint_key: str`（全局物理/网络端点键）
- `transport: str`
- `hardware_params: dict[str, Any]`（完整保留，不再丢弃次级通道参数）
- `priority: int`（默认取传输优先级，支持用户自定义覆盖）
- `auto_connect: bool`（是否允许自动建连）
- `desired_state: Literal["connected", "disconnected"]`（支持**单通道级断连**）
- `state: ChannelState`（`Offline` | `Discovered` | `Connecting` | `Online` | `Standby` | `Degraded` | `Disconnecting` | `Disconnected` | `Error`）
- `health`: `rtt_ms: Optional[float]`, `rssi: Optional[int]`, `packet_loss_rate: float`, `last_rx_at: Optional[float]`, `last_error: Optional[str]`
- `supported_capabilities: list[str]`（声明此通道可承载的能力集合）

#### Capability-to-Channel Routing Matrix（能力-通道矩阵路由）
不同能力对通信介质有硬性或偏好约束。在 `devices/*.json` 的 `CapabilityDeclaration` 中新增可选 `channel_constraints`：

```json
{
  "type": "keymap",
  "name": "onboard_keymap_and_macro",
  "channel_constraints": {
    "allowed_transports": ["wired"],
    "preferred_transports": ["wired"],
    "allow_fallback": false
  }
}
```

典型矩阵路由规则示例如下：

| 设备 | 能力 (`capability`) | 允许通道 | 路由策略与行为 |
|---|---|---|---|
| `langtu.l1` | `keymap` | `["wired"]` | 仅当 `wired` 通道 `Online` 时可写；若仅 `dongle_24g` 在线，UI 置灰并提示“需有线连接”，R4 自动化触发返回结构化错误 `CAPABILITY_CHANNEL_UNAVAILABLE`。 |
| `langtu.l1` | `rgb_matrix`, `stateful_switch`, `telemetry` | `["wired", "dongle_24g"]` | `auto_priority`：插线走 `wired`，拔线瞬间无缝回落至 `dongle_24g`，`keymap` 以外功能不中断。 |
| `inphic.mouse` | `rgb_matrix`, `keymap`, `stateful_switch`, `telemetry` | `["wired", "dongle_24g"]` | `wired`（`0xFA95`）与 `dongle_24g`（`0xFA65`/`0xFA60`）同归于单一 `LogicalDevice`，支持切换主通道与状态同步。 |
| `ecoflow.delta3` | `telemetry`, `stateful_switch` | `["ble", "cloud_mqtt"]` | `concurrent` 策略：本地近场时优先走 `ble`（低延迟直控），`cloud_mqtt` 保持在线或热备；当用户携带电脑离开蓝牙范围导致 `ble` 断开时，自动切换由 `cloud_mqtt` 继续供给 `battery_percent` 遥测并承载开关控制，确保 R4 电源自动化不失效。 |

#### `DeviceAdapter` v3 多通道契约升级（`runtime/sdk.py`）
为消除当前 `attach_device`/`detach_device` 空桩缺陷并保持对 v2 插件的向后兼容，`DeviceAdapter` 在 `runtime/sdk.py` 扩展如下（`instance_host.py` 通过 `hasattr`/版本检测或能力声明协商调用）：

```python
class ChannelStatusReport(BaseModel):
    channel_id: str
    transport: str
    state: DeviceStatus  # 或扩展 ChannelState
    rtt_ms: Optional[float] = None
    rssi: Optional[int] = None
    last_error: Optional[str] = None
    details: dict[str, Any] = Field(default_factory=dict)

class CanonicalIdentityHint(BaseModel):
    canonical_serial: Optional[str] = None
    mac_address: Optional[str] = None
    model_code: Optional[str] = None
    device_profile_id: Optional[str] = None

class StatusReport(BaseModel):
    status: DeviceStatus = DeviceStatus.ONLINE
    telemetry: Optional[Telemetry] = None
    active_device_profile_id: Optional[str] = None
    details: dict[str, Any] = Field(default_factory=dict)
    per_device_status: dict[str, DeviceStatus] = Field(default_factory=dict)
    # --- v3 新增字段（全可选，向后兼容 v2） ---
    per_device_telemetry: dict[str, Telemetry] = Field(default_factory=dict)
    per_channel_status: dict[str, dict[str, ChannelStatusReport]] = Field(default_factory=dict)
    canonical_identities: dict[str, CanonicalIdentityHint] = Field(default_factory=dict)

class DeviceAdapter(ABC):
    # ... 保留 v2 init / set_state / render_frame / poll_status / shutdown / attach_device / detach_device ...

    async def attach_channel(
        self,
        logical_device_id: str,
        channel_id: str,
        transport: str,
        hardware_params: dict[str, Any],
        config: Optional[dict[str, Any]] = None,
    ) -> dict[str, Any]:
        """为逻辑设备挂载一条新通信通道；默认回退调用 v2 attach_device。"""
        return await self.attach_device(logical_device_id, hardware_params, config)

    async def detach_channel(
        self,
        logical_device_id: str,
        channel_id: str,
        reason: str = "user_disconnect",
    ) -> dict[str, Any]:
        """从逻辑设备卸载指定通信通道，并释放该通道持有的底层句柄。"""
        return {"detached_channel": channel_id, "logical_device_id": logical_device_id}

    async def set_primary_channel(
        self,
        logical_device_id: str,
        channel_id: str,
    ) -> dict[str, Any]:
        """通知适配器切换首选通信通道。"""
        return {"logical_device_id": logical_device_id, "primary_channel_id": channel_id}
```

同时扩展 `set_state(capability, payload, target_device_id=None, target_channel_id=None)`（以及可选 v3 `invoke_action(control_id, target_device_id=None, target_channel_id=None)`）：由 `ConnectionBroker` 依据 `ControlRegistry` 与能力-通道矩阵解析 `target_channel_id` 并执行**契约翻译**——将 `CapabilityDeclaration.name`（如 `"power_station_controls"`）解析为适配器可识别的 `capability_type`（如 `"stateful_switch"`），并将 R4 标准化动作（`button` `{"action": "trigger"}` → `{control_id: True}` 或 v3 `invoke_action`、`slider`/`toggle`/`select` → `{control_id: value}`、`rgb_matrix` `set_solid_color` → `{"mode": "static", ...}`（`ControlRegistry` 对 v2 适配器 `inphic.mouse`/`langtu.l1` 执行 `"solid"` → `"static"` 模式别名归一化）与 `set_brightness` → `{"mode": current_mode, "brightness": ...}`（从 `StateStore` 注入当前激活 `light_mode`，仅无历史记录时回退 `"static"`，避免 `inphic.mouse/adapter.py:1438` 与 `langtu.l1/adapter.py:1252` 在缺省 `"mode"` 时重置激活灯效）、`keymap` `switch_layer` → `{"active_layer": ...}`）转换为现有 v2 适配器（`ecoflow.delta3`、`inphic.mouse`、`langtu.l1`）兼容负载（`instance_host.py` 通过 `inspect.signature` 决定是否透传 `target_channel_id`，保证未修改的 v2 插件零破坏运行）。

### 3.3 Layer 3：`ConsumerLease` & `ConnectionBroker`（多上层消费者共享访问仲裁层）

当平台同时存在 **桌面 UI 控制台**、**R4 后台自动化规则引擎**、**插件自定义窗口（如 EcoFlow 账号窗）** 与 **外部 REST/WebSocket 脚本** 时，若无集中仲裁层，必然产生重复连接、命令踩踏与误杀 `on_demand` 实例问题。新增核心模块 `core/broker.py`（`ConnectionBroker`）承担全部仲裁职能：

#### `ConsumerLease` 租约模型
```python
class ConsumerLease(BaseModel):
    lease_id: str
    consumer_id: str             # 例如 "ui:main_window", "auto:rule_ecoflow_low_batt"
    consumer_type: Literal["ui_console", "automation_engine", "external_api", "plugin_window"]
    logical_device_id: str
    mode: Literal["observe", "control", "stream_shm"]
    priority: int                # 默认: automation_engine(80) > ui_console(60) > plugin_window(50) > external_api(40)
    channel_preference: Optional[str] = None
    ttl_sec: Optional[float] = 30.0  # None 表示持久化内部组件租约，否则需心跳续期
    acquired_at: float
    expires_at: Optional[float]
```

#### `ConnectionBroker` 四大核心机制

1. **零重复轮询的遥测扇出（Telemetry Fan-Out）**：
   - `InstanceHost` 仍按单实例单一频率（`poll_interval_ms`）或设备异步通知（如 BLE `start_notify`）采集硬件状态，通过 `INSTANCE_HEARTBEAT` / `INSTANCE_STATUS_CHANGED` 经 `InstanceScheduler` 送入 `ConnectionBroker`。
   - `ConnectionBroker` 将按 `logical_device_id` 拆分后的 `Telemetry` 快照写入 `StateStore / TelemetryBus`（R4），并扇出给所有持有该设备 `observe` 租约的消费者与 `WsHub`。无论有 1 个还是 10 个自动化规则 + UI 页面在观察同一设备，硬件端永远只有 **1 份** 轮询负载。
2. **每设备命令串行队列与写入冲突仲裁**：
   - `ConnectionBroker` 为每个 `logical_device_id`（以及共享同一 `resource_lock_key` 的组）维护独立的异步命令队列 `CommandQueue`。
   - 任何上层调用 `broker.execute_control(lease_id, logical_device_id, capability, payload, target_channel_id=None)` 时：
     - 校验 `lease` 是否有效且 `mode in ("control", "stream_shm")`、设备当前 `desired_state == "connected"`。
     - 依据 **Capability-to-Channel Routing Matrix** 选定合法且 `Online` 的目标 `channel_id`（不可达则立即拒绝并返回 `CHANNEL_UNAVAILABLE`）。
     - 按 `(priority DESC, enqueued_at ASC)` 进入串行队列，避免 UI 调光与自动化规则同时向同一 HID/BLE 句柄发包引发协议帧交错。
     - 对于 `stream_shm`（高帧率 RGB 流），同一时间仅允许 1 个有效 `stream_shm` 租约持有写入权；高优先级消费者申请时可抢占低优先级流租约并向原持有者广播 `broker.lease_preempted` 事件。
3. **`on_demand` 引用计数保活（Idle-Hold）**：
   - 现状 `InstanceScheduler._watchdog_loop()`（`core/scheduler.py:933-944`）在 `idle_timeout_sec` 后无条件杀死 `on_demand` 进程。
   - 升级后，Watchdog 在执行 `idle_timeout` 停机前必须查询 `ConnectionBroker.get_active_lease_count(logical_device_id)`（含 R4 正在监控该设备的 `observe` 租约、R5 UI 正在打开的设备详情页租约）。**只要活跃租约数 `> 0`，禁止回收该 `on_demand` 实例**；仅当活跃租约归零且超过 `idle_timeout_sec` 后才优雅停机。
4. **生命周期联锁**：
   - 一旦设备进入 `Disconnecting` / `Disconnected` / `Deleted`，`ConnectionBroker` 立即吊销或挂起该设备（或目标通道）关联的所有活跃租约，拒绝后续控制命令并向租约持有方发射 `broker.lease_revoked`。

---

## 4. 设备“断连”与“从设备列表删除”完整状态机与生命周期边界

### 4.1 统一 9 态设备生命周期状态机

R3 将原本粗糙的 3 态（`Online` / `Standby` / `Offline`）扩展为 **9 个正交清晰的 `DeviceLifecycleState`**，并明确区分**设备期望意图（`desired_state`）**与**物理在位状态（`hardware_present`）**：

```text
                         (物理发现/合成通道上线且未被抑制)
                                     |
                                     v
                              +--------------+
             +--------------->|  Discovered  |<----------------+
             |                +------+-------+                 |
             |                       | desired_state=connected | (重新插拔解除抑制
             |                       v                         |  或用户取消忽略)
             |                +--------------+                 |
             |                |  Connecting  |                 |
             |                +-+----+----+--+                 |
             |     全部通道就绪 |    |    | 握手超时/全部失败   |
             |         +--------+    |    +--------------+     |
             |         |     用户取消/断连                |     |
             |         v             v                   v     |
             |  +------------+  +---------------+  +---------+ |
             |  |   Online   |  | Disconnecting |  | Offline | |
             |  +-----+------+  +----+----------+  +----+----+ |
             |        ^              |                  ^      |
             |        | 唤醒/休眠    |                  |      |
             |        v              |                  |      |
             |  +------------+       |                  |      |
             |  |  Standby   |       |                  |      |
             |  +-----+------+       |                  |      |
             |        |   +----------+------------------+      |
             |        |   | (在线态用户断开或全部硬件失联)     |
             |        v   v                                    |
             |  +------------+                                 |
             |  |  Degraded  |  (Online <-> Degraded 随部分通道 |
             |  +-----+------+   可用/失败动态互转)              |
             |        |                                        |
             |        +---(全部失联)---> Offline                |
             |        +---(用户断开)---> Disconnecting          |
             |                               |                 |
             |                 desired_state |                 |
             |                 =disconnected |                 |
             |                               v                 |
             |                        +--------------+         |
             +------------------------| Disconnected |         |
               用户 Connect           +------+-------+         |
               (hardware_present=True;       |                 |
                若 False 则转 Offline        |                 |
                等待重插)                    | DELETE          |
                                             v                 |
                                      +-------------+          |
                                      |   Deleted   +----------+
                                      +-------------+
```

> **类型边界澄清（`DeviceLifecycleState` vs `ChannelState`）**：`LogicalDevice` 严格仅使用上述 **9 个** `DeviceLifecycleState` 枚举值（`Discovered`, `Connecting`, `Online`, `Degraded`, `Standby`, `Disconnecting`, `Disconnected`, `Offline`, `Deleted`）。**`Error` 仅是通道层 `ChannelState` 的状态值**（`ChannelEndpoint.state`），绝不直接作为 `LogicalDevice` 状态——当某通道进入 `Error` 时，父 `LogicalDevice` 视其余通道可用性转为 `Degraded`（至少 1 条可用）或 `Offline`（0 条可用）。

#### 状态定义与跨模块语义对照表

| 生命周期状态 | `desired_state` | `hardware_present` | 通道情况 | Worker 进程状态 | R4 自动化行为 | R5 UI 展示与可用操作 |
|---|---|---|---|---|---|---|
| `Discovered` | `connected` / 待定 | `True` | 已枚举到至少 1 条通道，尚未建连 | 未启动或准备 `attach` | 触发 `arrived` 事件 | 列表显示“已发现”，可连接 |
| `Connecting` | `connected` | `True` | 正在握手 / 鉴权 / 绑定通道（超时/全部失败→`Offline`；用户取消→`Disconnecting`→`Disconnected`） | `starting` 或执行 `attach_channel` | 等待就绪，不评估 `metric_threshold` | 旋转加载指示，仅允许取消/断连 |
| `Online` | `connected` | `True` | 全部应连通道均已就绪 | `running` | 正常采集遥测、评估规则、执行 `device.control` | 绿色在线徽章，全功能控制可用 |
| `Degraded` | `connected` | `True` | **部分通道在线，部分处于 `Offline`/`Error`/`Disconnected`**（如 EcoFlow `ble` 断开但 `cloud_mqtt` 在线；或键盘某能力通道不可用） | `running` | 触发 `degraded` 事件；支持通道仍可正常采集/控制，不支持的能力返回错误 | 黄色降级徽章，通道面板标红异常通道与受限能力 |
| `Standby` | `connected` | `True` | 通道逻辑维持但硬件处于低功耗休眠 | `running` (低频探活) | 可观测缓存/休眠状态，高频 SHM 暂停 | 灰色/琥珀待机徽章 |
| `Disconnecting` | `disconnected` | `True/False` | 正在撤销租约并释放硬件句柄 | 执行 `detach_channel` 或停机 | 暂停规则触发，等待终态 | 操作按钮锁定防抖 |
| **`Disconnected`** | **`disconnected`** | **`True` / `False` 动态跟踪**（在 `Disconnected` 态内允许物理拔插更新 `hardware_present`，**不**切离 `Disconnected` 且**绝不**触发自动重连） | 所有通道被用户主动断开，句柄已释放 | **无活跃附着**（若同 lock 进程无其他设备则已退出） | **规则标记 `paused_by_device_disconnect`**；Watchdog **禁止自动重连** | 明确显示“已断开连接（用户暂停）”及当前物理在插/未插标记；提供“重新连接”与“从列表删除” |
| **`Offline`** | `connected` | `False`（硬件已物理拔出、超出范围或 `Connecting` 全通道握手失败） | 0 条在线通道 | 已回收或等待重插 | 触发 `offline` 事件并按安全策略中止关联 `PendingPowerAction`；重插后自动恢复 `Connecting`→`Online` | 显示“离线（未检测到硬件/连接失败）”；提供“从列表删除” |
| **`Deleted`** | N/A | `True/False` | 全部通道卸载并清理记录 | 已卸载 | 关联规则标记 `orphaned` 并禁用 | 从列表移除；若硬件仍在插，写入 `ignored_endpoints` 抑制自动复活 |

### 4.2 “断连（Disconnect）”完整语义：设备级与单通道级

断连的核心语义是：**释放底层连接资源并持久化用户“不想连接”的意图，但完整保留设备档案、用户配置（`config_json`）、历史通道记录与自动化规则绑定，以便随时一键恢复连接。**

#### 1. API 契约
- **设备级断连**：`POST /api/v1/devices/{logical_device_id}/disconnect`
  - 请求体（可选）：`{"reason": "user_action", "timeout_sec": 5.0}`
- **设备级重连**：`POST /api/v1/devices/{logical_device_id}/connect`
  - 请求体（可选）：`{"channel_id": "..."}`（可指定优先通道）
- **单通道级断连/重连/激活与策略**：
  - `POST /api/v1/devices/{logical_device_id}/channels/{channel_id}/disconnect`
  - `POST /api/v1/devices/{logical_device_id}/channels/{channel_id}/connect`
  - `POST /api/v1/devices/{logical_device_id}/channels/{channel_id}/activate`（设为首选主通道，对应 RPC `channel.set_primary`）
  - `PUT /api/v1/devices/{logical_device_id}/channel-policy`（更新调度策略与偏好通道）

#### 2. 设备级断连精确执行链路（解决同接收器误杀）
1. **持久化意图**：`DeviceRegistry` 将 `devices.desired_state = 'disconnected'`、`devices.enabled = 0`、`devices.lifecycle_state = 'Disconnecting'`，并将该设备所有 `device_endpoints.desired_state` 置为 `'disconnected'`（或保留通道级记录仅在运行时全断）。
2. **吊销消费者租约**：`ConnectionBroker.revoke_device_leases(logical_device_id, reason="user_disconnect")`，清理待执行命令队列，通知 R4 `AutomationEngine` 将依赖该设备的规则状态置为 `paused_by_device_disconnect` 并广播 `device_lifecycle_event("disconnected")`。
3. **安全卸载与进程引用计数裁决（关键）**：
   - `InstanceScheduler.disconnect_device(logical_device_id)` 检查所属 `ManagedInstance`：
   - 先向 `instance_host.py` 发送 `RpcMethod.DEVICE_DETACH`（以及逐通道 `CHANNEL_DETACH`），由适配器关闭该设备对应的 HID/BLE/MQTT 句柄，并从 `inst.devices` 与 `inst.per_device_status` 移除该设备。
   - **仅当 `len(inst.devices) == 0`（即同一 `resource_lock_key` 下没有任何其他已连接兄弟设备）时**，才调用 `stop_instance(inst_id, reason="all_devices_disconnected")` 终止子进程；若同接收器上还有另一台已连接鼠标/键盘，子进程继续运行，**绝不误杀兄弟设备**。
4. **Watchdog 与 Discovery 协同阻断（含 `Disconnected` 态下物理拔插处理）**：
   - `InstanceScheduler._watchdog_loop()` 禁止对 `desired_state == 'disconnected'` 的设备发起重连或退避重启。
   - `DiscoveryManager._reconcile_devices()` 后续每 2s HID / 8s BLE 扫描读取到 DB 中 `desired_state == 'disconnected'` 时：
     - 物理仍在插或重新插回：刷新 `device_endpoints.last_seen_at` 并将 `hardware_present` 设为 `True`，但**保持 `lifecycle_state == 'Disconnected'`**，**禁止**切回 `Discovered`/`Online` 或触发 `_on_arrived` 自动重连；
     - 在 `Disconnected` 状态下用户物理拔出硬件：仅将 `hardware_present` 刷新为 `False`（广播 `hardware_present=False`），`lifecycle_state` 仍维持 **`Disconnected`**（因 `desired_state == 'disconnected'`）；仅当用户后续主动调用 `POST /connect` 将 `desired_state` 恢复为 `'connected'` 时，才按 `hardware_present` 转入 `Connecting`（若在位）或 `Offline`（等待重插）。
5. **落定终态与广播**：设备状态落盘为 `Disconnected`，向 WS 广播 `device.lifecycle_changed`（`old_state="Online"`, `new_state="Disconnected"`, `hardware_present=True`）。

#### 3. 单通道级断连执行链路
当用户在多通道设备上点击断开某一条通道（如保留 `ecoflow.delta3` 的 `cloud_mqtt`，仅断开本地 `ble` 以便让手机 App 连蓝牙）：
1. 更新 `device_endpoints` 该通道 `desired_state = 'disconnected'`、`state = 'Disconnected'`。
2. 向 `instance_host.py` 发送 `RpcMethod.CHANNEL_DETACH`（释放 BLE GATT 连接）。
3. `ConnectionBroker` 依据 `channel_policy` 评估剩余在位通道：
   - 若仍有其他通道处于 `Online`（如 `cloud_mqtt`），`LogicalDevice.lifecycle_state` 转为 **`Degraded`**（或当非关键备用通道断开且主通道完好时保持 `Online` 并记录通道断开明细），同时重新计算能力-通道路由矩阵（受影响能力标注不可达）。
   - 若最后一条通道也已断开，则 `LogicalDevice` 转为 `Disconnected` 并触发进程引用计数回收。

### 4.3 “从设备列表删除（Delete / Forget）”完整语义与防复活机制

删除的核心语义是：**彻底遗忘该设备记录、释放所有运行时资源与规则引用，并确保仍插在电脑上的物理硬件不会在 2 秒后被后台扫描悄无声息地“复活”回列表。**

#### 1. API 契约与前置冲突策略
```http
DELETE /api/v1/devices/{logical_device_id}?force=false&suppress_plugged=true&suppression_mode=until_replug
```
- **前置检查（冲突保护）**：
  - 规范查询参数：`force: bool = false`、`suppress_plugged: bool = true`、`suppression_mode: "until_replug" | "permanent" = "until_replug"`（后端可短暂兼容 `suppress_until_replug` 旧别名，UI 客户端统一发 `suppress_plugged` 与 `suppression_mode`）。
  - 若设备处于 `Connecting`、`Online`、`Degraded`、`Standby` 之一且 `force=false`：返回 **`409 Conflict`**（`error_code: "DEVICE_STILL_CONNECTED"`），响应体携带当前在线通道列表，提示用户先断开连接或携带 `force=true` 确认强制删除。
  - 若设备处于 `Disconnected`、`Offline`、`Discovered`（注：`Error` 仅属于通道层 `ChannelState`，不属于 `LogicalDevice` 状态；通道出错时设备本身已归类为 `Degraded` 或 `Offline`），或请求携带 `force=true`：进入原子删除流程。
  - 历史孤儿行（如当前 `data/devices.db` 中无插件对应的 `inphic.in9_pro:hw:3400231ca44399bc`）：因为其状态为 `Offline` 且插件不存在，允许直接走删除清理分支（跳过不存在的实例 RPC），彻底解决孤儿行无法清除的问题。

#### 2. 跨模块级联清理顺序
1. **强制断连（若 `force=true` 且仍在线）**：执行 4.2 节设备级断连链路，安全释放句柄、按引用计数清理 `ManagedInstance`。
2. **注销调度映射**：从 `InstanceScheduler.device_to_instance` 及 `DiscoveryManager.active_devices`、`DiscoveryManager._ble_miss_counts` 中原子移除 `logical_device_id`。
3. **吊销租约与状态缓存**：`ConnectionBroker` 清理该设备全部租约与命令队列；`StateStore`（R4）清除其遥测快照并发布 `device.deleted` 事件。
4. **通知 R4 自动化引擎孤儿处理**：`AutomationEngine` 扫描引用该 `logical_device_id` 的规则（通过 `automation_rule_refs` 索引），将受影响规则置为 `status='orphaned'`、`enabled=0`（记录 `orphan_reason="device_deleted"`），推送告警通知，**严禁删除失败或触发规则引擎崩溃**。
5. **写入在插硬件抑制表（若 `suppress_plugged=true` 且当前硬件在位）**：在删除数据库记录前，读取该设备当前所有 `hardware_present=True` 的物理端点指纹，写入 `ignored_endpoints` 表。
6. **数据库级联删除**：调用 `DeviceRegistry.delete_device(logical_device_id)`，利用外键 `ON DELETE CASCADE` 同步清除 `device_endpoints` 与 `device_id_aliases`。
7. **广播事件**：通过 `WsHub` 广播 `device.deleted`。

#### 3. Still-Plugged Hardware Suppression（在插硬件防复活机制）
这是解决“2s USB HID / 8s BLE 轮询导致删除后立刻复活”的关键闭环：

```text
用户删除仍在插/已绑定合成设备 (suppress_plugged=true)
   |
   +--> 1. 计算稳定端点指纹 (含网络/云端维度，避免 cloud_mqtt/lan_tcp 碰撞为 sha256("||||")):
   |        fp = sha256(plugin_id|transport|vid|pid|serial|ble_address|endpoint_key|network_uri)
   +--> 2. 写入 SQLite 表 ignored_endpoints (
   |        fingerprint=fp, endpoint_key, plugin_id,
   |        suppression_mode="until_replug",   # 云端合成端点对应 "until_account_resync" | "permanent"
   |        present_at_delete=1, last_seen_present_at=now
   |    )
   |    (若为合成通道如 ecoflow.delta3 cloud_mqtt，同步写入 suppressed_device_keys / 标记跳过该 SN)
   |
   +--> 3. DiscoveryManager 每 2s/8s 扫描循环 (及合成提供者回调):
          |-- 物理端点 (HID/BLE/Serial): 若 fp 仍出现在本轮枚举中:
          |     更新 last_seen_present_at = now; 直接跳过该端点! 不写 devices 表, 不触发 on_arrived!
          |     若 fp 在连续 N=2 轮枚举中彻底消失 (用户拔出 USB/关闭蓝牙):
          |     自动从 ignored_endpoints 删除该 "until_replug" 记录! (重插后正常发现)
          |
          +-- 合成端点 (cloud_mqtt from account.json):
                Synthetic Endpoint Provider 发射端点前必须先检查 ignored_endpoints / suppressed_device_keys:
                命中抑制指纹则直接跳过发射，防止 account.json 在下一轮扫描把已删云端设备瞬间复活；
                直到用户在账号弹窗重新显式绑定/同步该 SN 或在“已忽略设备”面板手动解除屏蔽。
```

- **双模式支持**：
  - `until_replug`（默认）：只要不拔掉就一直保持“已删除”状态，拔掉再插回后重新发现（最符合用户直觉）。
  - `permanent`（可选“永久屏蔽此设备”）：即使重新插拔也不再自动接入，除非用户在设置/发现页的“已忽略硬件”管理面板（`GET /api/v1/discovery/ignored` + `DELETE /api/v1/discovery/ignored/{fp}`）中手动解除屏蔽。

### 4.4 关键场景时序图

#### 场景 1：同接收器双设备单删/单断连（不误杀兄弟设备）
```text
UI/API                ConnectionBroker        InstanceScheduler        instance_host (dongle:1D57:S1)
  |                          |                        |                              |
  |-- POST /devA/disconnect->|                        |                              |
  |                          |-- revoke_leases(devA)  |                              |
  |                          |-- disconnect(devA) --->|                              |
  |                          |                        |-- RPC: device.detach(devA) ->| 仅关闭 devA 句柄
  |                          |                        |<-- ok (devB 仍活跃!) --------|
  |                          |                        | [inst.devices 仍有 devB: 不停进程!]
  |<-- 200 Disconnected -----|<-- emit lifecycle -----|                              |
  |                          |                        |   (devB 遥测/控制 0 中断!)     |
```

#### 场景 2：EcoFlow DELTA 3 多通道（BLE + Cloud MQTT）故障无缝切换
```text
EcoFlow BLE      EcoFlow Cloud MQTT     instance_host (x64)     ConnectionBroker      R4 StateStore
    |                    |                     |                       |                    |
    |-- GATT notify ---->|                     |-- heartbeat(ble) ---->|-- update metric -->| (BLE 主通道)
    |                    |                     |                       |                    |
    X (用户走远 BLE 断开)  |                     |                       |                    |
    |                    |                     |-- status(ble=Offline, |                    |
    |                    |                     |    mqtt=Online) ----->|-- policy=concurrent|
    |                    |                     |                       |  切主通道->cloud_mqtt|
    |                    |<-- MQTTS push ------|-- heartbeat(mqtt) --->|-- update metric -->| (遥测零中断!)
```

---

## 5. SQLite Schema 演进、JSON-RPC 2.0 升级与 REST/WS 契约

### 5.1 SQLite (`data/devices.db`) Schema 演进设计

保留现有 WAL 与外键约束（`core/registry.py:117-118`），引入版本化迁移表 `schema_migrations`（v1 → v2）：

```sql
-- 1. 迁移版本追踪
CREATE TABLE IF NOT EXISTS schema_migrations (
    version INTEGER PRIMARY KEY,
    applied_at REAL NOT NULL,
    description TEXT NOT NULL
);

-- 2. LogicalDevice 主表升级 (在现有 devices 表基础上 ALTER/重建)
-- 新增字段:
--   canonical_id TEXT
--   desired_state TEXT NOT NULL DEFAULT 'connected'     -- 'connected' | 'disconnected'
--   lifecycle_state TEXT NOT NULL DEFAULT 'Offline'     -- 9态枚举
--   channel_policy TEXT NOT NULL DEFAULT 'auto_priority'-- 'auto_priority' | 'prefer_channel' | 'concurrent'
--   preferred_channel_id TEXT
--   active_channel_id TEXT

-- 3. ChannelEndpoint 表升级 (演进原 device_endpoints)
--    确定性 channel_id 生成规则: channel_id = f"{transport}:{sha256(endpoint_key.encode()).hexdigest()[:12]}"
CREATE TABLE IF NOT EXISTS device_endpoints_v2 (
    channel_id TEXT NOT NULL,                            -- 确定性格式: "{transport}:{sha256(endpoint_key)[:12]}"
    endpoint_key TEXT PRIMARY KEY,
    logical_device_id TEXT NOT NULL,
    transport TEXT NOT NULL,
    vid TEXT,
    pid TEXT,
    ble_address TEXT,
    network_uri TEXT,                                    -- 用于 cloud_mqtt / lan_tcp / serial
    hardware_params_json TEXT NOT NULL DEFAULT '{}',
    priority INTEGER NOT NULL DEFAULT 50,
    auto_connect INTEGER NOT NULL DEFAULT 1,
    desired_state TEXT NOT NULL DEFAULT 'connected',     -- 支持单通道断连
    state TEXT NOT NULL DEFAULT 'Offline',
    capabilities_json TEXT NOT NULL DEFAULT '[]',        -- 该通道支持的能力列表
    last_rtt_ms REAL,
    last_rssi INTEGER,
    last_error TEXT,
    last_seen_at REAL NOT NULL,
    UNIQUE (logical_device_id, channel_id),
    FOREIGN KEY (logical_device_id)
        REFERENCES devices (logical_device_id)
        ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS idx_endpoints_v2_logical ON device_endpoints_v2 (logical_device_id);

-- 4. 逻辑设备 ID 别名与规范化合并映射表
CREATE TABLE IF NOT EXISTS device_id_aliases (
    alias_id TEXT PRIMARY KEY,
    canonical_logical_device_id TEXT NOT NULL,
    alias_type TEXT NOT NULL,                            -- 'canonical_merge' | 'manual_merge' | 'plugin_rename'
    created_at REAL NOT NULL,
    FOREIGN KEY (canonical_logical_device_id)
        REFERENCES devices (logical_device_id)
        ON DELETE CASCADE
);

-- 5. 在插硬件防复活抑制表
CREATE TABLE IF NOT EXISTS ignored_endpoints (
    fingerprint TEXT PRIMARY KEY,
    endpoint_key TEXT NOT NULL,
    plugin_id TEXT,
    display_hint TEXT,
    suppression_mode TEXT NOT NULL DEFAULT 'until_replug', -- 'until_replug' | 'permanent'
    miss_streak INTEGER NOT NULL DEFAULT 0,
    last_seen_present_at REAL NOT NULL,
    created_at REAL NOT NULL
);
```

#### 历史存量脏数据迁移策略（针对当前 `data/devices.db`）
1. **默认态映射**：将现有 `devices.enabled = 1` 映射为 `desired_state = 'connected'`（`enabled = 0` → `'disconnected'`）；原有 `status` 映射至 `lifecycle_state`。
2. **存量分裂行（`inphic.mouse:hw:3400231ca44399bc` 与 `inphic.mouse:hw:1e8e99046deb7787`）**：在首次硬件握手获取 `canonical_serial` 或用户在 UI 点击“合并同一设备”后，自动通过 `device_id_aliases` 合并为单个 `LogicalDevice`，两条 `device_endpoints_v2` 记录（`wired` 与 `dongle_24g`）同时挂载在其名下。
3. **存量孤儿行（`inphic.in9_pro:hw:3400231ca44399bc`）**：迁移后标记 `orphan_plugin = True`（因 `plugin_id` 不在 `DiscoveryManager.plugins` 中），在 R5 UI 中以“孤儿/插件缺失”徽章展示，用户可直接调用 `DELETE /api/v1/devices/inphic.in9_pro:hw:3400231ca44399bc` 清理。

### 5.2 JSON-RPC 2.0 升级（`runtime/sdk.py` & `runtime/instance_host.py`）

在保留现有 11 个 `RpcMethod`（`runtime/sdk.py:370-385`）向后兼容的前提下，新增通道级 RPC 方法与错误码：

| RPC 方法 / 错误码 | 方向 | 核心 Params / Result |
|---|---|---|
| `channel.attach` | Core → Worker | `{logical_device_id, channel_id, transport, hardware_params, config}` → `{attached: true, canonical_identity?: {...}, channel_state}` |
| `channel.detach` | Core → Worker | `{logical_device_id, channel_id, reason}` → `{detached: true, remaining_channels: int}` |
| `channel.set_primary` | Core → Worker | `{logical_device_id, channel_id}` → `{primary_channel_id}` |
| `device.get_identity` | Core → Worker | `{logical_device_id}` → `{canonical_serial?, mac_address?, model_code?, device_profile_id?}` |
| `instance.heartbeat` (v3 扩展) | Worker → Core | 在保留原字段上增加 `per_device_telemetry`, `per_channel_status`, `canonical_identities` |
| `RpcErrorCode.CHANNEL_UNAVAILABLE = -32005` | 错误码 | 目标能力对应的通道当前离线或受能力约束禁止 |
| `RpcErrorCode.DEVICE_DISCONNECTED = -32006` | 错误码 | 设备当前处于用户主动断连态（`desired_state == "disconnected"`） |

### 5.3 REST API 与 WebSocket 契约清单（供 R4 & R5 消费）

#### REST Endpoints（新增与升级）

| Method & Path | 用途 | 关键请求/响应与状态码 |
|---|---|---|
| `GET /api/v1/devices` | 获取设备列表 | 视图升级：返回 `lifecycle_state`, `desired_state`, `channel_policy`, `active_channel_id`, `channels: list[ChannelView]`, `active_leases: int`, `orphan_plugin: bool` |
| `POST /api/v1/devices/{id}/disconnect` | 设备级断连 | `200 OK` 返回最新 `DeviceView` (`lifecycle_state="Disconnected"`) |
| `POST /api/v1/devices/{id}/connect` | 设备级重连 | `200 OK` 返回最新 `DeviceView` (`lifecycle_state="Connecting"/"Online"`) |
| `POST /api/v1/devices/{id}/channels/{cid}/disconnect` | 单通道断连 | `200 OK` 返回最新 `DeviceView` 及各通道状态 |
| `POST /api/v1/devices/{id}/channels/{cid}/connect` | 单通道重连 | `200 OK` 返回最新 `DeviceView` |
| `POST /api/v1/devices/{id}/channels/{cid}/activate` | 设为主通道 | 将指定通道设为首选主通道（对应 RPC `channel.set_primary`），返回最新 `DeviceView` |
| `PUT /api/v1/devices/{id}/channel-policy` | 设置通道策略与优先级 | Body: `{"channel_policy": "concurrent", "preferred_channel_id": "..."}` |
| `POST /api/v1/devices/{id}/merge` | 手动合并分裂设备 | Body: `{"source_logical_device_id": "..."}` → `200 OK` 返回合并后主设备 |
| `DELETE /api/v1/devices/{id}` | 从设备列表删除 | Query: `?force=false&suppress_plugged=true&suppression_mode=until_replug`（`suppression_mode` 可选 `"until_replug" \| "permanent"`）。在线且非 force 时返回 **`409 Conflict`**；成功返回 `200 OK` |
| `GET /api/v1/discovery/ignored` | 查询被抑制的在插硬件 | 返回 `ignored_endpoints` 列表 |
| `DELETE /api/v1/discovery/ignored/{fp}` | 解除硬件抑制并立即扫描 | 解除后立即触发 `scan_once()` |
| `GET /api/v1/plugins/{id}/ui/{wid}`<br>`POST /api/v1/plugins/{id}/ui/{wid}/action` | 守护进程托管插件 SDUI 契约（见 `05` §3.4） | 供无连接设备前置配置（如 `ecoflow_account` 登录写入 `account.json`），保存后由 `PluginUiHostProtocol` 触发 `DiscoveryManager.notify_plugin_data_changed(plugin_id)` 刷新 `cloud_mqtt` 合成发现 |

#### WebSocket 增量事件（`WsHub` `/ws`）

| Event Name | Payload 关键字段 | 消费方 |
|---|---|---|
| `device.lifecycle_changed` | `{logical_device_id, old_state, new_state, desired_state, hardware_present, reason}` | R4 规则状态联动、R5 设备卡片状态刷新 |
| `channel.state_changed` | `{logical_device_id, channel_id, transport, old_state, new_state, rtt_ms, rssi, last_error}` | R5 通道徽章实时刷新、R4 触发 `channel_switched` |
| `device.identity_merged` | `{target_logical_device_id, merged_source_id, canonical_id}` | R4 迁移规则引用、R5 列表去重 |
| `device.deleted` | `{logical_device_id, suppressed_endpoints, orphaned_rule_ids}` | R4 标记孤儿规则、R5 移除列表项并提示 |
| `plugin.ui_updated` | `{plugin_id, window_id, state, version}` | R5 `SduiRenderer.qml` 异步状态刷新（含云端同步状态） |
| `broker.lease_preempted` | `{lease_id, consumer_id, logical_device_id, preempted_by}` | R5 SHM 动画抢占提示 |
