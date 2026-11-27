# R4：通用自动化引擎框架架构设计

> **文档定位**：本文档定义 TAMP Control 平台（`d:\TAMP\control`）在 **R4（通用自动化引擎框架）** 域的顶层架构设计。核心目标是构建一个**100% 元数据驱动、严禁针对单一设备或场景硬编码**的通用自动化平台：支持将所有插件可导出的设备数值作为自动化数据获取来源，将所有提供的按钮、滑块、开关与枚举控件作为自动化操作对象，并原生支持系统级动作（通知提醒与带安全防护的自动关机/休眠）。最后以 **EcoFlow DELTA 3 电源阈值提醒与自动关机** 作为端到端验证参考场景完成闭环推演。
>
> **设计范围声明**：本文档为纯架构规划与契约设计产出，**不直接修改**任何现有源码或数据库文件。所有现状引用均基于对现有代码与插件 Profile 的直接只读核验。

---

## 1. 现状缺口与设计原则

### 1.1 现状缺口诊断（基于真实代码证据）

| 能力维度 | 当前实现与代码证据 | 对通用自动化的阻塞原因 |
|---|---|---|
| **遥测归属粒度** | `ManagedInstance.telemetry`（`core/scheduler.py:88`）挂载在**实例级**而非设备级；`StatusReport`（`runtime/sdk.py:198-207`）仅有 `per_device_status`，缺失 `per_device_telemetry`。 | 共享 `resource_lock_key` 的多设备实例无法把遥测精确路由到各自 `logical_device_id`，自动化引擎无法按单台设备订阅数值。 |
| **数值元信息缺失** | `devices/*.json` 中 `telemetry.schema.metrics` 仅为无类型字符串数组（如 `delta3.json:79-112`、 `in9_pro.json:86-98`、`l1_k600t.json:83-91`）；`TelemetryMetric`（`runtime/sdk.py:115-123`）仅有 `name`/`value`/`unit`/`timestamp`。 | 自动化规则编辑器（R5）与校验器无法预先知道某个指标的数据类型（`int`/`float`/`bool`/`enum`）、合法边界（`min`/`max`）与枚举可选项，更无法区分哪些字段适合作为触发源。 |
| **控件原语混杂与批量耦合** | `SwitchItem`（`runtime/sdk.py:140-151`）仅支持 `bool \| enum \| int \| float`，缺失 `button`/`action` 原语；三款插件被迫把单次指令伪装成 `bool` 开关（`request_full_upload` 于 `delta3.json:220-224`；`factory_reset` 于 `in9_pro.json:284-288`、`l1_k600t.json:165-169`）。`StatefulSwitchPanel._apply()`（`ui/widgets.py:664-680`）把所有控件捆绑在单个 `"Apply"` 按钮后批量下发。 | 自动化无法把“点按一次按钮”与“设置持久开关”区分开；也无法独立寻址与下发单个滑块或开关控件，必须被迫绕道整组字典。 |
| **无事件总线与时序窗口** | `runtime/instance_host.py:420-441` 每 3s 盲目发送 `INSTANCE_HEARTBEAT`，`core/main.py` 仅转发至 `WsHub` 给 Qt UI 刷新 `TelemetryPanel`（`ui/widgets.py:883-932`）。 | 缺少独立于 UI 的内存状态库与事件总线；在 `--no-tray` / `--tray-only` 无界面模式或 UI 最小化时无法触发规则；也缺少计算“持续 N 秒低于阈值”的滑动时间窗口。 |
| **无规则引擎与系统动作** | 全库（`core/`、`runtime/`、`ui/`）零规则引擎、零持久化规则表、零桌面通知服务或 OS 电源动作接口。 | 无法完成“阈值监控 → 跨外壳告警 → 安全倒计时自动关机”等本地自动化闭环。 |

### 1.2 五大核心设计原则

1. **100% 元数据驱动，严禁场景硬编码**：`core/automation.py` 内**禁止**出现任何 `if plugin_id == "ecoflow.delta3"` 或硬编码的 `battery_percent` 逻辑。引擎仅认识统一的 `MetricDescriptor`（数据源）与 `ControlSchema`（操作对象）。任何满足新契约的插件（电源、鼠标、键盘或未来传感器）一经加载即可自动进入自动化生态。
2. **UI 与自动化共享同一份能力契约（对齐 R5）**：插件只需维护一份 `TelemetrySchema` + `ControlSchema`，R5 统一 UI 渲染面板与 R4 自动化规则编排器消费完全相同的描述模型，消除两套定义漂移。
3. **Headless 优先与跨外壳运行**：自动化核心全部驻留于 `core/` FastAPI/asyncio 守护进程内，无论用户以桌面完整窗口、`--tray-only`（仅托盘 `core/main.py:553-618`）还是 `--no-tray`（纯后台守护 `core/main.py:637-640`）启动，规则引擎均 7×24 全功能运行。
4. **基于 R3 `ConnectionBroker` 协同**：规则执行通过 `automation_engine` 租约（`ConsumerLease`）经过 `ConnectionBroker` 读写设备，天然获得多通道故障切换（如 BLE 断线切 Cloud MQTT）、写命令串行仲裁与 `on_demand` 插件保活能力。
5. **安全至上（Fail-Safe）**：针对高危系统动作（如 `system.power(action="shutdown")`）和硬件破坏性动作（如 `factory_reset`），强制实施防抖（`duration_sec`）、迟滞（`hysteresis`）、冷却（`cooldown_sec`）、环路深度限制与**可取消的宽限倒计时**。

---

## 2. 统一能力契约升级（数据获取源 + 操作对象全覆盖）

为履行 `PROJECT.md` §3 的跨模块接口不变量，R4 联合 R1/R3/R5 对 `runtime/sdk.py` 及 `devices/*.json` 的能力描述契约进行升级，并保持对 v2 插件的平滑向下兼容。

### 2.1 所有可导出设备数值 → 自动化数据获取来源

#### A. 升级 `MetricDescriptor` 与 `TelemetrySchema`（`runtime/sdk.py` & `devices/*.json`）
将原 `telemetry.schema.metrics: list[str]` 扩展为同时兼容 `list[str] | dict[str, MetricDescriptor]`（对旧版 `list[str]` 自动推导出默认只读 `MetricDescriptor`）：

```python
class MetricDescriptor(BaseModel):
    model_config = ConfigDict(extra="allow")

    metric_id: str
    value_type: Literal["int", "float", "bool", "string", "enum"] = "float"
    unit: Optional[str] = None
    min_value: Optional[float] = None
    max_value: Optional[float] = None
    step: Optional[float] = None
    enum_options: Optional[list[Union[str, int]]] = None
    readable: bool = True
    automatable: bool = True               # 标记是否暴露为 R4 自动化数据源
    sample_mode: Literal["poll", "push", "hybrid"] = "hybrid"
    label_key: Optional[str] = None        # 对应 locales/*.json 中的 metric.<id>
    description_key: Optional[str] = None
```

示例（`plugins/ecoflow.delta3/devices/delta3.json` 升级片段）：
```json
{
  "type": "telemetry",
  "name": "power_station_telemetry",
  "schema": {
    "supports_battery": true,
    "poll_interval_ms": 2000,
    "metrics": {
      "battery_percent": { "value_type": "int", "unit": "%", "min_value": 0, "max_value": 100, "automatable": true, "label_key": "metric.battery_percent" },
      "charging":        { "value_type": "bool", "automatable": true, "label_key": "metric.charging" },
      "temperature_c":   { "value_type": "float", "unit": "°C", "min_value": -40, "max_value": 120, "automatable": true },
      "ac_in_w":         { "value_type": "float", "unit": "W", "min_value": 0, "max_value": 2000, "automatable": true },
      "ac_out_w":        { "value_type": "float", "unit": "W", "min_value": 0, "max_value": 2400, "automatable": true },
      "dc_12v_w":        { "value_type": "float", "unit": "W", "min_value": 0, "max_value": 200, "automatable": true },
      "output_power_w":  { "value_type": "float", "unit": "W", "min_value": 0, "max_value": 3000, "automatable": true },
      "remain_time_min": { "value_type": "int", "unit": "min", "min_value": 0, "automatable": true },
      "errcode":         { "value_type": "int", "automatable": true }
    }
  }
}
```

#### B. 自动注入平台内置设备与通道字段
即使插件未在 `metrics` 中显式声明，`core/` 仍会为每一台受管 `LogicalDevice` 自动注册以下内置数据源，确保所有设备均可基于在线状态、电池或通道变化编写自动化规则：

| 内置 `metric_id` | `value_type` | 语义来源 |
|---|---|---|
| `status` / `lifecycle_state` | `enum` | R3 9态生命周期（`Online` / `Degraded` / `Standby` / `Disconnected` / `Offline` 等） |
| `online` | `bool` | 设备是否处于可用通信态（`lifecycle_state in ("Online", "Degraded", "Standby")`） |
| `battery_percent` | `int` | 来自 `StatusReport.telemetry.battery_percent`（若支持电池） |
| `charging` | `bool` | 来自 `StatusReport.telemetry.charging` |
| `temperature_c` | `float` | 来自 `StatusReport.telemetry.temperature_c` |
| `active_transport` | `enum` | R3 当前主通道传输类型（`wired`, `dongle_24g`, `ble`, `cloud_mqtt` 等） |
| `channel_count` | `int` | 当前已连接的可用通道数 |

#### C. `TelemetryBus` 与 `StateStore`（`core/state_store.py`）
`ConnectionBroker` 收到来自 `InstanceScheduler` 的每设备遥测（`StatusReport.per_device_telemetry` 或兼容单设备 `StatusReport.telemetry`）后，统一推送到 `StateStore`：
1. **最新快照索引**：按 `(logical_device_id, metric_id)` 存贮最新 `MetricSample(value, unit, updated_at, source_channel_id)`。
2. **有界滑动时间窗口**：每个 `automatable=True` 的指标维护固定时间窗（默认保留最近 600 秒、最多 300 条采样）的环形缓冲区，为 R4 触发器计算 `duration_sec`（持续满足时间）、变化率或抗抖动评估提供 O(1) 内存支撑。
3. **变化事件投递**：每次数值变更或生命周期变更向 `TelemetryBus` 发布 `MetricChangedEvent(logical_device_id, metric_id, old_value, new_value, timestamp)`，以异步队列驱动 `AutomationEngine` 实时求值。

### 2.2 所有按钮与滑块控件 → 自动化操作对象

#### A. 控件原语重构（`ControlItem` / `ControlSchema`）
将原 `runtime/sdk.py:140-160` 的 `SwitchItem` / `StatefulSwitch` 演进为语义清晰的 `ControlItem` 与 `ControlSchema`（同时保留 `stateful_switch` 别名解析器，将旧插件中的 `value_type="int"` 映射为 `slider`、`value_type="bool"` 映射为 `toggle`、`value_type="enum"` 映射为 `select`）：

```python
class ControlItem(BaseModel):
    model_config = ConfigDict(extra="allow")

    control_id: str
    control_type: Literal["button", "toggle", "slider", "select"]
    label: str = ""
    label_key: Optional[str] = None
    group: Optional[str] = None            # 分组名称，供 R5 UI 分区展示
    telemetry_key: Optional[str] = None    # 关联回显的遥测 metric_id

    # --- toggle / slider / select 参数约束 ---
    value: Union[bool, str, int, float, None] = None
    value_type: Optional[Literal["bool", "int", "float", "enum", "action"]] = None
    min_value: Optional[float] = None      # slider 必填下限
    max_value: Optional[float] = None      # slider 必填上限
    step: Optional[float] = None           # slider 步进，如 50 (W) 或 0.5 (min)
    unit: Optional[str] = None             # 如 "W", "%", "Hz", "ms"
    options: Optional[list[Union[str, int]]] = None
    option_labels: Optional[dict[str, str]] = None

    # --- 自动化与安全属性 ---
    automatable: bool = True
    dangerous: bool = False                # 如 factory_reset 标记 dangerous=True，UI/自动化需二次确认
    confirm_required: Optional[bool] = None # 缺省时继承 dangerous 值，显式控制 UI/自动化确认弹窗
    required_transports: Optional[list[str]] = None  # 覆盖能力级通道约束（可选）
```

四类核心交互控件原语对照：

| `control_type` | 语义与负载 | 修复的现有插件示例 | R4 自动化动作调用形态 | R5 UI 渲染形态 |
|---|---|---|---|---|
| **`button`** | 无状态**单次触发动作**（`value_type="action"`，无需持久值） | `ecoflow.delta3`: `request_full_upload`<br>`inphic.mouse`: `factory_reset`<br>`langtu.l1`: `factory_reset` | `{"control_id": "request_full_upload", "action": "trigger"}` | 独立动作按钮（`dangerous=True` 或 `confirm_required=True` 时弹确认框） |
| **`toggle`** | 布尔开关（`True`/`False`） | `ac_output`, `dc_12v_output`, `usb_output`, `xboost_enabled`, `ripple_control`, `motion_sync` | `{"control_id": "ac_output", "value": false}` | 开关 Switch，实时绑定 `telemetry_key` 回显 |
| **`slider`** | 连续数值调节（`int`/`float` + `min_value`/`max_value`/`step`/`unit`） | `ac_charge_watts` (`200..1500 W`), `max_charge_soc` (`50..100 %`), `dpi_stage_1..8` (`50..26000`), `brightness` (`0..5`) | `{"control_id": "ac_charge_watts", "value": 1200}`（引擎自动按 `[min, max]` 钳位并按 `step` 对齐） | 滑块 + 数字微调框，支持单控件即时下发 |
| **`select`** | 离散枚举选择（`options`） | `polling_rate_hz` (`125..8000 Hz`), `light_mode`, `wake_mode` | `{"control_id": "polling_rate_hz", "value": 1000}` | 下拉选择器或分段选择器 |

#### B. 结构化能力作为一等自动化目标与适配器翻译契约
除上述 4 类基本控件外，`rgb_matrix` 与 `keymap` 同样在 `ControlRegistry` 注册为结构化 `ActionTarget`，并由 **`ControlRegistry` / `ConnectionBroker` 负责将标准化动作翻译为现有 v2/v3 `DeviceAdapter.set_state()` 签名**（保证对 `ecoflow.delta3`、`inphic.mouse`、`langtu.l1` 零破坏兼容）：

| 目标类型 | R4 标准化动作输入 | `ControlRegistry` / `ConnectionBroker` 翻译规则（v2 兼容 & v3 原生） |
|---|---|---|
| **`button`** | `{"control_id": "request_full_upload", "action": "trigger"}` | 解析 `capability_type="stateful_switch"`（v2）→ 调用 `set_state("stateful_switch", {control_id: True})`（匹配 `ecoflow.delta3/adapter.py:960-962`、`langtu.l1/adapter.py:1212`）；若适配器实现 v3 `invoke_action(control_id)` 则直调 `invoke_action`。 |
| **`toggle` / `slider` / `select`** | `{"control_id": "ac_charge_watts", "value": 1200}` | 按 `[min_value, max_value]` 钳位并按 `step` 对齐，解析 `capability_type="stateful_switch"` → 调用 `set_state("stateful_switch", {control_id: clamped_val})`。 |
| **`rgb_matrix`** | `{"capability": "rgb_matrix", "action": "set_solid_color" \| "set_brightness" \| "apply_preset", "params": {...}}` | 翻译为 `set_state("rgb_matrix", payload)` 兼容结构（`inphic.mouse/adapter.py:59-67,244-250,1433-1486,1532`、`langtu.l1/adapter.py:59-68,214-228,1247-1306`）：`set_solid_color` → `{"mode": "static", "color"\|"rgb": ..., "brightness": ...}`（`ControlRegistry` 对 v2 适配器 `inphic.mouse`/`langtu.l1` 执行模式别名归一化 `"solid"` → `"static"`，因二者 `LIGHT_MODES` 仅定义 `"static"` 而无 `"solid"`）；`set_brightness` → 从 `StateStore` 读取设备当前激活 `light_mode`（仅当无历史模式记录时回退 `"static"`）并注入为 `{"mode": current_mode, "brightness": ...}`，防止缺省 `"mode"` 触发 `inphic.mouse/adapter.py:1438` 与 `langtu.l1/adapter.py:1252` 将激活灯效（`neon`/`breathing`/`ambilight` 等）重置回 `static`；`apply_preset` → `{"mode": preset_name, ...}`。 |
| **`keymap`** | `{"capability": "keymap", "action": "switch_layer" \| "set_bindings", "params": {...}}` | 翻译为 `set_state("keymap", {"active_layer": layer, "bindings": [...]})`（`langtu.l1/adapter.py:1308-1314`、`inphic.mouse/adapter.py:1535-1538`）；受 R3 能力-通道矩阵约束（非 `wired` 拒绝），且对未声明多层支持的 v2 适配器拒绝 `layer > 0`（`UNSUPPORTED_ACTION`）。 |

#### C. 独立可寻址 `ControlRegistry` 与 `core/discovery.py` Schema 演进
`core/automation.py`（或 `core/capabilities.py`）维护全平台 `ControlRegistry`：
- **双键索引与类型解析**：`ControlRegistry` 同时追踪 **`capability_id`**（取自 `CapabilityDeclaration.name or type`，例如 `"power_station_controls"`）与 **`capability_type`**（`"stateful_switch" | "control_schema" | "rgb_matrix" | "keymap"`），每个可自动化控件以唯一三元组寻址：**`(logical_device_id, capability_id, control_id)`**。向适配器下发时，`ConnectionBroker` 统一将 `capability_id` 解析为 `capability_type`（如 `"power_station_controls"` → `"stateful_switch"`），避免触发 `adapter.py:936` 的 `ValueError`。
- **最小单控件下发**：执行单个控件动作时，`ConnectionBroker` 仅向适配器下发单控件最小负载（例如 `{"ac_charge_watts": 1200}` 或 `{"request_full_upload": true}`），不再要求客户端凑齐整份 `switches` 字典；R5 UI 亦同步支持开关/滑块即时下发模式与显式编辑确认模式。
- **`core/discovery.py` 联合校验扩展**：当前 `CapabilityDeclaration`（L153-158）与 `DeviceProfile`（L175-185）均强制 `extra="forbid"` 与 `schema_version: Literal["2.0"]`；Phase 2/3 需扩展为 `schema_version: Literal["2.0", "3.0"]`，放行可选 `channel_constraints`、`control_schema` 及类型化 `MetricDescriptor` 字段。

---

## 3. 通用自动化规则引擎架构 (`core/automation.py`)

### 3.1 总体组件协作图

```text
+-----------------------+       MetricChangedEvent /       +-----------------------------------+
|  ConnectionBroker     |       LifecycleChangedEvent      |       AutomationEngine            |
|  (R3 多通道与租约仲裁)  +------------------------------->  |        (core/automation.py)       |
+-----------+-----------+       (via TelemetryBus)         |                                   |
            ^                                              | 1. TriggerEvaluator               |
            |                                              |    - metric_threshold (debounce/  |
            | acquire_lease("automation_engine")           |      hysteresis/cooldown)         |
            | execute_control(device, cap, ctrl, val)      |    - device_lifecycle_event       |
            |                                              |    - schedule (interval / cron)   |
            |                                              |    - manual_trigger               |
+-----------+-----------+                                  |                                   |
|  StateStore           |<--- 查询跨设备指标与滑动窗口 -----| 2. ConditionEvaluator (AST)       |
|  (内存快照 + 时间窗口) |                                  |    - AND / OR / NOT 布尔树        |
+-----------------------+                                  |                                   |
                                                           | 3. ActionExecutor                 |
                                                           |    - device.control               |
                                                           |    - system.notify (UI WS / Tray) |
                                                           |    - system.power (安全倒计时)    |
                                                           |    - system.delay / set_rule /    |
                                                           |      webhook                      |
                                                           +--------+-----------------+--------+
                                                                    |                 |
                                                                    v                 v
                                                           +----------------+ +-------------------+
                                                           | WsHub (/ws) +  | | Windows OS Shell  |
                                                           | R5 Unified UI  | | Toast / Power API |
                                                           +----------------+ +-------------------+
```

### 3.2 通用规则 DSL 模型 (`AutomationRule`)

每条自动化规则以标准 JSON/Pydantic 结构存储与传输：

```python
class AutomationRule(BaseModel):
    rule_id: str
    name: str
    description: str = ""
    enabled: bool = True
    status: Literal[
        "active",
        "paused_by_device_disconnect",
        "orphaned",
        "error",
    ] = "active"
    status_reason: Optional[str] = None
    execution_mode: Literal["single", "restart", "queued"] = "single"
    cooldown_sec: float = Field(default=0.0, ge=0.0)
    max_executions_per_hour: int = Field(default=60, ge=1, le=3600)
    triggers: list[TriggerSpec] = Field(min_length=1)
    condition: Optional[ConditionNode] = None
    actions: list[ActionSpec] = Field(min_length=1)
    created_at: float
    updated_at: float
```

### 3.3 触发器模型（Trigger Model）

支持 4 类通用触发原语，**均带防抖与抗震荡机制**：

1. **`metric_threshold`（设备数值阈值触发）**：
   - 字段：`logical_device_id`, `metric_id`, `operator` (`<` | `<=` | `>` | `>=` | `==` | `!=` | `changed` | `entered_range` | `exited_range`), `threshold` (或 `range_min`/`range_max`), **`duration_sec: float = 0.0`**（持续满足时长）, **`max_staleness_sec: float = 15.0`**（样本最大允许陈旧时间）, **`hysteresis: float = 0.0`**（恢复迟滞死区）, `cooldown_sec`。
   - **防抖（Debounce）与样本新鲜度/设备在位守卫**：当首次满足条件且来源设备处于 `Online` / `Degraded`、样本满足 `now - sample.updated_at <= max_staleness_sec` 时，启动 `pending_since` 定时器并记录 `armed=True`；在 `duration_sec` 期间每次采样或生命周期/心跳检查均校验条件连续成立、设备仍处于有效在线态且样本未陈旧（例如 `cloud_mqtt` 静默断流但 TCP 未立即关闭时超 `max_staleness_sec`），任一条件失效（数值回跳、样本陈旧或设备进入 `Offline`/`Disconnected`）即立即清零定时器；仅当连续有效满足满 `duration_sec` 时才真正发射触发！
   - **迟滞（Hysteresis）状态机（持久化防重启重触发）**：触发一次后将触发器置为 `latched=True`（同步持久化至 SQLite `automation_rule_state`），后续即使冷却时间到或守护进程重启，只要数值未回到恢复边界（例如 `<= 20` 触发且 `hysteresis = 3`，则必须回升至 `> 23` 才解除锁存 `latched=False`），彻底根除 `19% ↔ 20%` 边缘抖动引起的反复告警。
2. **`device_lifecycle_event`（设备/通道生命周期事件触发）**：
   - 字段：`logical_device_id`（支持通配符 `"*"` 或按 `plugin_id` 过滤）, `events: list[Literal["arrived", "online", "degraded", "disconnected", "offline", "channel_switched", "deleted"]]`。
   - 示例：当键盘切换到 `wired` 通道时自动应用特定配置；当主电源进入 `disconnected`/`offline` 时推送提醒。
3. **`schedule`（定时触发）**：
   - `mode: "interval"`（`every_sec`）或 `mode: "cron"`（标准 5 段 Cron 表达式 + 本地时区）。
4. **`manual_trigger`（手动与测试触发）**：
   - 支持 REST `POST /api/v1/automation/rules/{id}/trigger?dry_run=true`，供用户调试或前端快捷触发。

### 3.4 条件求值器（Condition Evaluator）

支持任意深度的布尔抽象语法树（AST）：
- **组合节点**：`{"op": "and" | "or", "children": [...]}`、`{"op": "not", "child": ...}`。
- **叶子节点类型**：
  1. `metric_compare`：`logical_device_id`, `metric_id`, `operator`, `value`（或引用另一台设备的指标 `rhs_device_id` + `rhs_metric_id`），配置 `on_missing: "false" | "skip" | "error"`（默认 `"false"`）。
  2. `device_state`：`logical_device_id`, `lifecycle_state_in: list[str]`, `transport_in: list[str]`。
  3. `time_window`：`start_hhmm`, `end_hhmm`, `weekdays: list[int]`。

### 3.5 动作执行器（Action Executor）与系统级安全防护

| Action `type` | 参数模型 | 执行语义与安全保障 |
|---|---|---|
| **`device.control`** | `logical_device_id`, `capability`, `control_id` (或 `command`), `value` / `action` / `params` | 1. 向 `ConnectionBroker` 申请/复用 `automation_engine` 租约（优先级 80，高于普通外呼）。<br>2. 经 `ControlRegistry` 校验类型与 `[min_value, max_value]` 范围钳位。<br>3. 检查目标通道是否满足能力约束；若设备当前处于 `Disconnected` 或通道不可用，立即记录执行失败 (`CHANNEL_UNAVAILABLE`) 并上报事件，绝不静默丢弃。 |
| **`system.notify`** | `title`, `message`, `level` (`info` \| `warning` \| `critical`), `channels` (`["ui_toast", "os_toast"]`), `actions?` | 1. 支持在 `title`/`message` 中使用安全模板变量（如 `{{device.display_name}}`, `{{metrics.battery_percent}}`, `{{metrics.remain_time_min}}`）。<br>2. 始终通过 `WsHub` 广播 `automation.notification`；若无活跃 UI 客户端或主窗体处于最小化/托盘态（`--tray-only`），自动降级/并行调用 Windows 原生通知或 `pystray` 托盘气泡提示。 |
| **`system.power`** | `action` (`shutdown` \| `hibernate` \| `sleep` \| `lock`), **`grace_sec`** (默认 `60`, `shutdown`/`hibernate` 强制 `>= 15`), **`cancelable: true`**, **`auto_cancel_on_recover: true`**, **`on_link_loss: "cancel" \| "keep"`** (默认 `"cancel"`), **`cancel_cooldown_sec`** (强制 `>= 300`), `reason` | **强制安全倒计时机制（Critical Safety Guard）**：<br>1. **禁止无提示瞬时关机**：进入执行后先创建可取消的 `PendingPowerAction(exec_id, rule_id, referenced_device_ids, action, grace_sec, execute_at, cancelable, on_link_loss, reason)`。<br>2. **全端倒计时广播**：通过 WS `automation.power_pending` 在 R5 UI 弹出置顶紧急倒计时横幅/模态条，同时发送系统级持久化托盘/Toast 告警（附带“立即取消”按钮）。<br>3. **紧急取消与人工取消后自动抑制**：`POST /api/v1/automation/actions/{exec_id}/cancel` 随时可中止倒计时；人工取消后**强制写入 `cancel_cooldown_sec >= 300s`（或直至触发条件退出迟滞恢复带）并持久化 `cooldown_until`**，即使原规则 `cooldown_sec=0` 也不会在下次 2s 轮询时立刻重触发。<br>4. **条件自愈自动撤回（`auto_cancel_on_recover=true`）**：在 `grace_sec` 倒计时期间按恢复判定条件（优先结合 `hysteresis` 恢复带，如 `charging == true` 或 `battery_percent > threshold + hysteresis`）持续监听，退出危险区时**自动撤回关机**并记录 `cancelled_by_recovery`。<br>5. **断链守卫（`on_link_loss="cancel"`）**：倒计时期间若关联设备失联进入 `Offline`（以及 `Disconnected`/`Deleted`），默认立即中止倒计时并记录 `cancelled_by_device_offline`，防止设备失联后基于陈旧缓存盲目关机。<br>6. 倒计时归零、设备仍在线且样本新鲜（`dry_run=false`）后，调用 Win32 `InitiateSystemShutdownExW` / `SetSuspendState` / `LockWorkStation`（保留 `AUTOMATION_POWER_DRY_RUN` 开关）。 |
| **`system.delay`** | `seconds` | 可随执行上下文中断的异步等待（例如设备删除或规则被禁用时立即唤醒终止）。 |
| **`automation.set_rule_enabled`** | `target_rule_id`, `enabled` | 动态启停另一条规则，支持阶段式联动（但受最大级联深度限制）。 |
| **`webhook`**（可选扩展） | `url`, `method`, `headers`, `body_template`, `timeout_sec` | 仅允许显式启用并配置允许目标（默认限制本地回环或白名单域名，防止 SSRF）。 |

### 3.6 循环防爆、持久化与 R3 生命周期联动

#### 1. 级联环路保护（Anti-Loop Protection）
- 每次动作执行传递 `ExecutionContext(exec_id, causation_id, depth)`：
  - 若规则 A 的 `device.control` 改变某状态触发规则 B，B 继承 `depth = A.depth + 1`；当 `depth > MAX_CASCADE_DEPTH`（默认 `5`）时强行熔断并置错。
  - 每条规则强制受 `cooldown_sec` 与滑动 1 小时 `max_executions_per_hour` 限流。

#### 2. SQLite 持久化表结构（合并于 `data/devices.db`）
```sql
CREATE TABLE IF NOT EXISTS automation_rules (
    rule_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    enabled INTEGER NOT NULL DEFAULT 1,
    status TEXT NOT NULL DEFAULT 'active',
    status_reason TEXT,
    definition_json TEXT NOT NULL,           -- 完整 AutomationRule JSON
    created_at REAL NOT NULL,
    updated_at REAL NOT NULL
);

-- 规则运行时锁存与冷却持久化状态（确保守护进程重启不丢失迟滞与取消抑制）
CREATE TABLE IF NOT EXISTS automation_rule_state (
    rule_id TEXT PRIMARY KEY,
    latched INTEGER NOT NULL DEFAULT 0,      -- 迟滞锁存标志，防止重启后立即重复触发
    pending_since REAL,                      -- 当前防抖起始时间戳
    cooldown_until REAL NOT NULL DEFAULT 0.0,-- 冷却/人工取消抑制截止时间戳
    last_triggered_at REAL,
    last_manual_cancel_at REAL,
    updated_at REAL NOT NULL,
    FOREIGN KEY (rule_id) REFERENCES automation_rules (rule_id) ON DELETE CASCADE
);

-- 规则引用的逻辑设备索引（支持 R3 断连/删除/合并时的 O(1) 级联处理）
CREATE TABLE IF NOT EXISTS automation_rule_refs (
    rule_id TEXT NOT NULL,
    logical_device_id TEXT NOT NULL,
    ref_role TEXT NOT NULL,                  -- 'trigger' | 'condition' | 'action'
    PRIMARY KEY (rule_id, logical_device_id, ref_role),
    FOREIGN KEY (rule_id) REFERENCES automation_rules (rule_id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS idx_rule_refs_device ON automation_rule_refs (logical_device_id);

-- 规则执行与安全审计日志
CREATE TABLE IF NOT EXISTS automation_executions (
    exec_id TEXT PRIMARY KEY,
    rule_id TEXT NOT NULL,
    trigger_type TEXT NOT NULL,
    trigger_snapshot_json TEXT NOT NULL,
    state TEXT NOT NULL,                     -- 'running' | 'pending_grace' | 'succeeded' | 'cancelled' | 'failed' | 'skipped'
    steps_json TEXT NOT NULL DEFAULT '[]',
    error_message TEXT,
    causation_id TEXT,
    depth INTEGER NOT NULL DEFAULT 0,
    started_at REAL NOT NULL,
    finished_at REAL
);
CREATE INDEX IF NOT EXISTS idx_exec_rule_time ON automation_executions (rule_id, started_at DESC);
```

#### 3. 与 R3 `Offline` / `Disconnected` / `Deleted` / `IdentityMerged` 及重启恢复的联动
- **当设备进入 `Offline`（物理拔出/BLE 超距/全通道链路丢失）**：
  1. 重置进行中的 `duration_sec` 防抖计时器（`pending_since = NULL`），停止基于陈旧 `StateStore` 样本触发规则。
  2. **未决电源安全联锁**：检查所有挂起中的 `PendingPowerAction`；若关联设备进入 `Offline` 且规则 `on_link_loss == "cancel"`（默认行为），**立即中止该挂起关机倒计时**，执行记录记为 `state='cancelled'`、`error_message='cancelled_by_device_offline'`，并向 UI/托盘广播 `automation.power_cancelled`（防止在 BLE 断线后用户实际已插上市电但后台仍基于陈旧 `5%` 快照误关机）。若规则显式设置 `on_link_loss="keep"`，仅在高级用户配置下继续倒计时。
- **当设备 `Disconnected`（用户主动断开）**：
  1. 若规则以该设备为 `metric_threshold` 源或 `device.control` 目标，规则状态切换为 `paused_by_device_disconnect`，重置进行中的防抖计时器；并立即中止任何关联该设备的挂起 `PendingPowerAction`（`cancelled_by_device_disconnect`）。
  2. 若规则监听的是 `device_lifecycle_event("disconnected")`，正常执行通知/清理动作。
  3. 当用户点击“重新连接”使设备恢复 `Online` 时，自动将 `paused_by_device_disconnect` 的规则恢复为 `active`。
- **当设备 `Deleted`（从设备列表删除）**：
  1. 通过 `automation_rule_refs` 查出所有关联规则，将其 `status` 设为 **`orphaned`**、`enabled = 0`、`status_reason = "Referenced device '{id}' was deleted"`。
  2. 中止任何关联该设备的挂起动作（`cancelled_by_device_deleted`），并通过 `automation.rule_status_changed` 与 `system.notify` 告知用户规则已失效等待重新绑定，**绝不导致引擎未捕获异常或僵尸任务继续关机**。
- **当设备发生 `IdentityMerged`（R3 规范化身份合并）**：
  - 自动将 `automation_rule_refs` 与 `definition_json` 中的旧 `hw:*` ID 重写为合并后的规范 `logical_device_id`，保证用户的已有规则无缝延续。
- **守护进程重启恢复（Daemon Restart Recovery）**：
  - 启动时从 `automation_rule_state` 恢复各规则的 `latched` 与 `cooldown_until`（防止低电或人工取消后重启进程立即重触发）；同时扫描遗留 `state='pending_grace'` 的 `automation_executions` 记录，统一安全标记为 `cancelled_by_daemon_restart`（绝不盲目补发关机）。

### 3.7 REST & WebSocket API 契约（供 R5 规则编排器消费）

| Endpoint / Event | 方法 / 事件名 | 用途 |
|---|---|---|
| 元数据发现 | `GET /api/v1/automation/sources` | 返回全平台按设备聚合的可导出 `MetricDescriptor`（含内置字段）与实时最新值 |
| 操作目标发现 | `GET /api/v1/automation/targets` | 返回全平台按设备聚合的 `ControlItem`（`button`/`toggle`/`slider`/`select`）与结构化能力约束 |
| 规则管理 CRUD | `GET/POST /api/v1/automation/rules`<br>`GET/PUT/DELETE /api/v1/automation/rules/{rule_id}` | 创建、校验（含边界/通道约束检查）、修改与删除规则 |
| 启停与手动测试 | `POST /api/v1/automation/rules/{rule_id}/enable`<br>`POST /api/v1/automation/rules/{rule_id}/disable`<br>`POST /api/v1/automation/rules/{rule_id}/trigger?dry_run=true` | 启停规则或试运行（Dry-Run 验证条件并模拟输出动作，不真正执行硬件写入或系统关机） |
| 执行历史与紧急取消 | `GET /api/v1/automation/executions`<br>`POST /api/v1/automation/actions/{exec_id}/cancel` | 查看审计日志；紧急中止正在宽限倒计时中的 `system.power` 或 `system.delay` 任务 |
| WS 实时事件 | `automation.rule_triggered`<br>`automation.execution_updated`<br>`automation.notification`<br>`automation.power_pending`<br>`automation.power_cancelled`<br>`automation.rule_status_changed` | 驱动 R5 UI 实时通知 Toast、置顶关机倒计时警示条与规则状态刷新 |

---

## 4. 端到端验证参考场景推演：电源阈值提醒与自动关机（EcoFlow DELTA 3）

> **声明**：以下两条规则 **100% 通过 R4 通用 JSON DSL 定义**，`core/automation.py` 不包含任何针对 EcoFlow 的特化分支逻辑。所用指标键名与控件键名均严格核对自 `plugins/ecoflow.delta3/devices/delta3.json` 与 `plugins/ecoflow.delta3/adapter.py:934-1118` 的真实实现。

### 4.1 契约映射核验（基于真实 `ecoflow.delta3` 能力）

- **真实可导出数据获取来源（Data Sources）**：
  - `battery_percent` (`int`, `%`, 范围 `0..100`) — `StatusReport.telemetry.battery_percent` (`adapter.py:1098`)
  - `charging` (`bool`) — `StatusReport.telemetry.charging` (`adapter.py:1066, 1099`)
  - `temperature_c` (`float`, `°C`) — `StatusReport.telemetry.temperature_c` (`adapter.py:1100`)
  - `output_power_w` (`float`, `W`)、`input_power_w` (`float`, `W`)、`ac_in_w` (`float`, `W`)、`ac_out_w` (`float`, `W`)、`dc_12v_w` (`float`, `W`)、`remain_time_min` (`int`, `min`)、`errcode` (`int`) — `StatusReport.telemetry.metrics` (`adapter.py:1074-1094`)
- **真实可操作控件对象（Action Targets）**：
  - `ac_charge_watts` (`slider`, `200..1500 W`) — `delta3.json:156-163`
  - `ac_output` (`toggle`, `bool`)、`xboost_enabled` (`toggle`, `bool`) — `delta3.json:120-143`
  - `request_full_upload` (`button`, 升级自 `delta3.json:220-224`)

### 4.2 场景 A：低电量阈值提醒与联动节流（Rule A）

#### 规则 JSON 定义
```json
{
  "rule_id": "rule_delta3_low_battery_warn",
  "name": "DELTA 3 低电量预警 (≤20%)",
  "enabled": true,
  "execution_mode": "single",
  "cooldown_sec": 600,
  "triggers": [
    {
      "type": "metric_threshold",
      "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
      "metric_id": "battery_percent",
      "operator": "<=",
      "threshold": 20,
      "duration_sec": 30,
      "hysteresis": 3
    }
  ],
  "condition": {
    "op": "and",
    "children": [
      {
        "type": "metric_compare",
        "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
        "metric_id": "charging",
        "operator": "==",
        "value": false
      },
      {
        "type": "device_state",
        "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
        "lifecycle_state_in": ["Online", "Degraded"]
      }
    ]
  },
  "actions": [
    {
      "type": "system.notify",
      "level": "warning",
      "title": "储能电源电量低至 {{metrics.battery_percent}}%",
      "message": "{{device.display_name}} 未在充电，当前总输出 {{metrics.output_power_w}} W，预计剩余 {{metrics.remain_time_min}} 分钟，请及时接入市电。",
      "channels": ["ui_toast", "os_toast"]
    },
    {
      "type": "device.control",
      "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
      "capability": "power_station_controls",
      "capability_type": "stateful_switch",
      "control_id": "ac_charge_watts",
      "value": 1200
    }
  ]
}
```

#### 运行时逐帧推演
1. **采集与扇出**：`ecoflow.delta3` 子进程通过 BLE `start_notify`（或 2s `poll_status`）上报 `battery_percent=20, charging=False, output_power_w=340.5, remain_time_min=42`。`ConnectionBroker` 更新 `StateStore` 并向 `TelemetryBus` 发射变更事件。
2. **防抖计时（`duration_sec=30`）**：`TriggerEvaluator` 在 `t=0s` 监测到 `battery_percent <= 20`，记录 `pending_since = t0`；若 `t=10s` 时因负载波动短暂回跳到 `21%`（或设备断链/样本超 `max_staleness_sec`），`pending_since` 立即清零；当 `battery_percent` 连续 30s 保持 `<= 20` 且样本新鲜后，在 `t=30s` 正式触发。
3. **条件与执行**：`ConditionEvaluator` 确认 `charging == False` 且设备处于 `Online`/`Degraded`。`ActionExecutor` 先渲染通知文本分别推向 R5 UI 与 Windows 系统托盘，随后以 `automation_engine` 租约经 `ControlRegistry` 将 `capability_id="power_station_controls"` 翻译为 `capability_type="stateful_switch"`（缺省 `capability_type` 时自动解析），经 `ConnectionBroker` 串行调用 `DeviceAdapter.set_state("stateful_switch", {"ac_charge_watts": 1200})`（预设快充功率），并将触发器置为 `latched=True`（持久化至 `automation_rule_state`，须回升至 `> 23%` 即 `20 + hysteresis(3)` 方可解除锁存）。

### 4.3 场景 B：极低电量自动安全关机（Rule B）

#### 规则 JSON 定义
```json
{
  "rule_id": "rule_delta3_critical_shutdown",
  "name": "DELTA 3 极低电量自动保护关机 (≤5%)",
  "enabled": true,
  "execution_mode": "single",
  "cooldown_sec": 1800,
  "triggers": [
    {
      "type": "metric_threshold",
      "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
      "metric_id": "battery_percent",
      "operator": "<=",
      "threshold": 5,
      "duration_sec": 60,
      "max_staleness_sec": 15,
      "hysteresis": 2
    }
  ],
  "condition": {
    "op": "and",
    "children": [
      {
        "type": "metric_compare",
        "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
        "metric_id": "charging",
        "operator": "==",
        "value": false
      },
      {
        "type": "device_state",
        "logical_device_id": "ecoflow.delta3:mac:588C8143898A",
        "lifecycle_state_in": ["Online", "Degraded"]
      }
    ]
  },
  "actions": [
    {
      "type": "system.notify",
      "level": "critical",
      "title": "电源即将耗尽 ({{metrics.battery_percent}}%) — 60 秒后自动关机",
      "message": "请立即保存工作或接入电源以取消自动关机。",
      "channels": ["ui_toast", "os_toast"]
    },
    {
      "type": "system.power",
      "action": "shutdown",
      "grace_sec": 60,
      "cancelable": true,
      "auto_cancel_on_recover": true,
      "on_link_loss": "cancel",
      "cancel_cooldown_sec": 300,
      "reason": "EcoFlow DELTA 3 battery_percent <= 5% while discharging"
    }
  ]
}
```

#### 运行时序与 3 种分支路径推演
```text
StateStore (DELTA 3)       AutomationEngine               WsHub / UI / Tray          Windows OS Power
      |                           |                              |                         |
      |-- batt=5%, chg=False ---->| [开始 60s 防抖 duration_sec]  |                         |
      |-- 持续60s <=5% ---------->| 创建 exec_id="ex_901"        |                         |
      |                           |-- system.notify(critical) -->| 弹窗 + 托盘紧急提示       |
      |                           |-- automation.power_pending ->| 60s 倒计时进度条 + 取消按钮|
      |                           |                              |                         |
  [分支1: 用户 60s 内未干预]        |                              |                         |
      |                           |-- grace_sec 到期且条件仍成立 ->|-------------------------|--> InitiateSystemShutdownExW
      |                           |-- 落盘 exec state="succeeded" |                         |
  [分支2: 用户点击"取消关机"]       |                              |                         |
      |                           |<- POST .../ex_901/cancel ----|                         |
      |                           |-- 中止任务 + power_cancelled ->| 提示已取消              |
      |                           |-- 落盘 exec state="cancelled" |                         |
  [分支3: 倒计时内插上市电]         |                              |                         |
      |-- chg=True, ac_in_w=850 ->| [auto_cancel_on_recover!]    |                         |
      |                           |-- 自动撤回 + power_cancelled ->| 通知"已接通充电,取消关机" |
```

### 4.4 异常与边界矩阵验证

| 边界/异常场景 | 引擎与 R3 协同行为 | 预期安全结果 |
|---|---|---|
| **监控或宽限期间 BLE/云端断连（`Offline`）或样本静默陈旧** | 若配置了 R3 `cloud_mqtt` 且 `channel_policy="concurrent"`，通道无缝切至云端继续读取 `battery_percent`/`charging`；若全部通道断开导致设备进入 `Offline`（或静默断流超出 `max_staleness_sec=15s`），`duration_sec` 防抖计时器立即重置，且正在进行的 `PendingPowerAction` 依 `on_link_loss="cancel"` 立即中止（`cancelled_by_device_offline`）。 | 永不因连接丢失后的陈旧 `5%` 快照而误关机；多通道可保活关键供电监控。 |
| **电量在 `19% ↔ 20%` 边界来回跳变 / 手动取消关机后或重启守护进程** | `duration_sec=30` 过滤瞬时跌落；触发后 `hysteresis=3`（需恢复至 `> 23%` 才重武装）+ `cooldown_sec=600` 双重封锁且持久化于 `automation_rule_state`；若用户在关机倒计时点击“取消关机”，强制写入 `cancel_cooldown_sec >= 300s`（或直至退出迟滞带）并持久化，重启不丢失。 | 最多告警 1 次，人工取消后或守护进程重启绝不会立即重触发关机。 |
| **60s 关机宽限期内用户主动断连/删除设备** | R3 触发 `Disconnected` / `Deleted` 生命周期事件；`AutomationEngine` 立即中止与该设备关联的挂起 `PendingPowerAction`（`cancelled_by_device_disconnect` / `cancelled_by_device_deleted`），并将规则置为 `paused_by_device_disconnect` 或 `orphaned`。 | 防止设备已被用户断开或遗忘后仍执行僵尸关机任务。 |
| **无桌面 UI 启动 (`--no-tray` / `--tray-only`)** | `AutomationEngine` 完全运行在 `core/` asyncio 事件循环中；`system.notify` 在无 WS 客户端时走 `pystray`/Windows Toast，仍可通过本地 REST API `/actions/{exec_id}/cancel` 撤回关机。 | 无头后台模式下电源保护 100% 可靠工作。 |
