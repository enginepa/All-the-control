# 硬件驱动插件清单规范（`manifest.json` & 设备文件规范 v2.0）

本文档定义了本地硬件控制基座（Hardware Control Base Daemon）中硬件驱动插件的目录布局、v2.0 **“单入口协议引擎 + N 个设备配置文件 + 多语言本地化（i18n）”** 架构、`manifest.json` 与 `devices/*.json` 的字段语义及校验规则（完全向后兼容 v1.0 单文件清单）。

---

## 1. 插件目录结构规范（v2.0）

所有插件必须部署在工作区 `plugins/` 目录下，且每个插件独占一个以插件 `id` 命名的子目录：

```text
plugins/
└── <plugin_id>/
    ├── manifest.json          # [必填] 插件元数据、运行时路由、依赖声明与目录索引
    ├── adapter.py             # [必填] 主入口协议引擎（继承 runtime.sdk.DeviceAdapter）
    ├── devices/               # [v2.0 推荐] 设备支持文件目录（每个型号一个 JSON）
    │   ├── <model_a>.json     # 型号 A 的 match 规则、capabilities、defaults 与 profile_params
    │   └── <model_b>.json     # 型号 B 的 match 规则、capabilities、defaults 与 profile_params
    ├── locales/               # [v2.0 推荐] 插件多语言翻译资源目录
    │   ├── zh_CN.json         # 简体中文翻译（插件名、设备名、能力、开关、选项、遥测指标、按键）
    │   └── en_US.json         # 英文翻译
    └── native/                # [可选] 原厂闭源 DLL 及第三方原生依赖库目录
        ├── *.dll              # 通用或单架构 DLL（建议按架构放入 x64/ 或 x86/ 子目录）
        ├── x64/               # arch="x64" 时由 instance_host 自动注册 os.add_dll_directory
        └── x86/               # arch="x86" 时由 instance_host 自动注册 os.add_dll_directory
```

> **运行时路径隔离说明**：
> - `instance_host.py` 在加载插件 `adapter.py` 之前，会自动调用 `os.add_dll_directory` 将 `plugins/<plugin_id>/native` 以及当前架构对应的 `native/x64` 或 `native/x86` 加入 DLL 安全搜索路径，并向 `DeviceContext` 注入 `devices_dir`、`locales_dir`、`device_profile_id` 与 `device_profile`。
> - 插件代码中应通过内置 `ctypes`（如 `ctypes.WinDLL` / `ctypes.CDLL`）加载原生库，严禁污染系统 `PATH` 或 `System32`。

---

## 2. `manifest.json` 字段详解（v1.0 & v2.0）

### 2.1 基础元数据与 v2.0 索引字段

| 字段 | 类型 | 必填 | 默认值 | 说明 |
| --- | --- | --- | --- | --- |
| `schema_version` | `string` | 是 | `"2.0"` | 清单规范版本号，支持 `"1.0"` 与 `"2.0"`。 |
| `id` | `string` | 是 | - | 全局唯一插件标识符，匹配正则 `^[a-z0-9][a-z0-9._-]{1,63}$`，建议与目录名一致。 |
| `name` | `string` | 是 | - | 人类可读的插件默认名称（可由 `locales/<lang>.json` 的 `plugin.name` 本地化）。 |
| `version` | `string` | 是 | - | 插件版本号，遵循 SemVer（如 `"2.0.0"`）。 |
| `description` | `string` | 否 | `""` | 插件功能与支持硬件的简要描述（可由 `plugin.description` 本地化）。 |
| `author` | `string` | 否 | `""` | 插件作者或维护组织。 |
| `entry` | `string` | 否 | `"adapter.py"` | 相对于插件目录的 Python 适配器主入口文件路径。 |
| `entry_class` | `string \| null` | 否 | `null` | 入口模块中继承 `DeviceAdapter` 的类名；为 `null` 时由 `instance_host.py` 自动探测唯一具体子类。 |
| `devices_dir` | `string` | 否 | `"devices"` | 存放 `*.json` 设备支持文件的子目录名（v2.0）。 |
| `default_device_profile` | `string \| null` | 否 | `null` | 共用接收器/回退场景下默认选用的设备 Profile ID。 |
| `locales_dir` | `string` | 否 | `"locales"` | 存放 `<locale>.json` 多语言翻译文件的子目录名。 |
| `default_locale` | `string` | 否 | `"zh_CN"` | 插件内部默认语言标识。 |

### 2.2 架构路由、运行模式与生命周期策略

| 字段 | 类型 | 必填 | 默认值 | 说明 |
| --- | --- | --- | --- | --- |
| `arch` | `"x64" \| "x86"` | 是 | - | **解释器架构路由标识**。`"x64"` 强制由 `runtime/python64/python.exe` 拉起；`"x86"` 强制由 `runtime/python32/python.exe` 拉起，用于隔离 32 位原厂闭源 DLL。 |
| `run_mode` | `"persistent" \| "on_demand"` | 是 | - | **实例调度模式**：`persistent`（设备发现后常驻热运行）或 `on_demand`（收到控制/查询指令时冷启，闲置超时销毁）。 |
| `idle_timeout_sec` | `integer` | 否 | `60` | 仅对 `run_mode="on_demand"` 生效，无待处理 RPC 且无活动超过该秒数后自动销毁子进程（最小值 `5`）。 |
| `shm` | `object` | 否 | `{enabled: false, buffer_bytes: 65536, fps_limit: 60}` | 零拷贝共享内存配置（可由设备文件中的 `shm` 字段按型号覆盖）。 |
| `restart_policy` | `object` | 否 | `max_retries=5` | `persistent` 实例崩溃退避重启策略。 |

### 2.3 环境与原生依赖声明（`dependencies`）

| 字段 | 类型 | 必填 | 默认值 | 说明 |
| --- | --- | --- | --- | --- |
| `dependencies.pawnio` | `boolean` | 否 | `false` | 是否强依赖 Windows `PawnIO` 内核驱动服务处于 `RUNNING` 状态。 |
| `dependencies.native_dlls` | `string[]` | 否 | `[]` | 相对于 `plugins/<plugin_id>/native/`（或 `native/<arch>/`）必须存在的原生 DLL 列表。 |
| `dependencies.python_packages` | `string[]` | 否 | `[]` | 额外所需的 Python 包 PEP 508 依赖声明列表。 |
| `dependencies.os_min_build` | `integer \| null` | 否 | `null` | 可选最低 Windows Build 版本号要求（如 `19041`）。 |

### 2.4 硬件发现、双模归一化与物理资源仲裁

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `match` | `object \| null` | v1.0 必填 / v2.0 可选 | 包含 `usb_hid`、`ble` 与 `logical_id_strategy`。v2.0 下若 `devices/*.json` 非空，匹配规则可完全下沉至各设备支持文件，按 `(-match_priority, id)` 优先级顺序匹配。 |
| `resource_lock_key` | `string \| null` | 否 | 物理通道仲裁锁键模板（如 `"dongle:{vid}:{serial}"` 或 `"ble:{ble_address}"`），支持在单个 `devices/*.json` 中覆盖。 |
| `conflicting_processes` | `string[]` | 否 | 冲突的第三方后台进程名列表（不区分大小写）；支持与设备文件声明合并。 |
| `conflict_policy` | `"warn" \| "block"` | 否 | 冲突处理策略。 |
| `capabilities` | `object[]` | v1.0 必填 / v2.0 可选 | `rgb_matrix`、`keymap`、`telemetry`、`stateful_switch` 能力契约。v2.0 下由具体命中的 `devices/<id>.json` 提供专属能力契约。 |

---

## 3. 设备支持文件规范（`devices/<model>.json`）

当同一协议家族包含多款型号（或共用同一 2.4G 接收器 / BLE 服务）时，每个型号独占一个 JSON 文件：

| 字段 | 类型 | 必填 | 默认值 | 说明 |
| --- | --- | --- | --- | --- |
| `schema_version` | `"2.0"` | 否 | `"2.0"` | 设备配置规范版本。 |
| `id` | `string` | 是 | - | 插件内唯一设备型号标识（`^[a-z0-9][a-z0-9._-]{1,63}$`）。 |
| `name` | `string` | 是 | - | 设备显示名称（可由 `locales/<lang>.json` 的 `device.<id>.name` 覆盖）。 |
| `description` | `string` | 否 | `""` | 设备简要描述（可由 `device.<id>.description` 覆盖）。 |
| `match_priority` | `integer` | 否 | `100` | 匹配优先级（数值越大越优先）。共用 2.4G 接收器或泛化回退规则建议设为较低优先级（如 `50`），专用有线 PID 或精确序列号前缀设为 `100`。 |
| `match` | `object` | 是 | - | 结构同 `PluginMatch`（`usb_hid`、`ble`、`logical_id_strategy`）。 |
| `resource_lock_key` | `string \| null` | 否 | `null` | 覆盖 `manifest.json` 的资源锁键模板。 |
| `conflicting_processes` | `string[] \| null` | 否 | `null` | 追加该型号特有的冲突进程名。 |
| `shm` | `object \| null` | 否 | `null` | 覆盖 `manifest.json` 的共享内存配置。 |
| `capabilities` | `object[]` | 是 | - | 该型号专属的 `capabilities` 声明数组（至少 1 项，如不同型号的 `max_value`、支持的灯效或特有开关）。 |
| `defaults` | `object` | 否 | `{}` | 首次发现设备时写入 `devices.db` 并同步给适配器的默认配置键值。 |
| `profile_params` | `object` | 否 | `{}` | 供 `adapter.py` 消费的硬件协议差异参数（如 `wired_pid`、`model_byte`、`sn_prefix`、`max_dpi`、`has_oled`、`ac_charge_max_w` 等）。 |

### 运行时型号识别与动态切换

- 基座 `DiscoveryManager` 在扫描时根据 `devices/*.json` 匹配最具体的 `device_profile_id`，并在启动 `instance_host.py` 时通过 `DeviceContext.device_profile_id` 与 `DeviceContext.device_profile` 传入适配器。
- 对于共用 2.4G 接收器或仅能在握手/OSD 后获知精确子型号的硬件，适配器可在 `init()` 返回字典或 `StatusReport.active_device_profile_id` 中上报最新识别到的型号 ID，基座调度器会自动更新 `devices.db` 并实时切换前端 UI 显示的能力契约。
- `runtime.sdk` 内置跨架构（x86/x64 通用）辅助函数 `load_plugin_device_profiles()` 与 `resolve_device_profile()`，供 `adapter.py` 直接调用。

---

## 4. 插件多语言资源规范（`locales/<locale>.json`）

插件可通过 `locales/zh_CN.json`、`locales/en_US.json` 提供全套本地化文本，基座网关（`core/i18n.py`）会在 `/api/v1/plugins`、`/api/v1/devices` 与 WebSocket `snapshot` 中按请求语言或全局语言自动注入本地化结果：

| 翻译键模式 | 作用目标 |
| --- | --- |
| `plugin.name` / `plugin.description` | 插件名称与描述 |
| `device.<profile_id>.name` / `device.<profile_id>.description` | 具体型号的名称与描述 |
| `capability.<cap_name>`（或 `capability.<cap_type>`） | 能力显示名（注入 `display_name`） |
| `switch.<switch_id>.label` | `stateful_switch` 开关控件标签 |
| `switch.<switch_id>.options.<opt>` / `option.<opt>` | 枚举型开关下拉选项显示文本（注入 `option_labels`，提交时仍保留原始枚举值） |
| `metric.<metric_name>` | `telemetry` 指标表格第一列显示名（注入 `metric_labels`） |
| `key.<key_id>` | `keymap` 预设按键显示标签（注入 `key_labels`，提交时仍保留原始 `key_id`） |

---

## 5. 完整 v2.0 插件示例（单入口 + 多设备 + i18n）

### `plugins/acme.mouse/manifest.json`

```json
{
  "schema_version": "2.0",
  "id": "acme.mouse",
  "name": "ACME Dual-Mode Mouse Series",
  "version": "2.0.0",
  "description": "ACME 有线与 2.4G 双模鼠标家族插件",
  "author": "Hardware Integration Team",
  "entry": "adapter.py",
  "entry_class": "AcmeMouseAdapter",
  "arch": "x86",
  "run_mode": "persistent",
  "shm": {
    "enabled": true,
    "buffer_bytes": 4096,
    "fps_limit": 10
  },
  "dependencies": {
    "pawnio": false,
    "native_dlls": ["AcmeHid.dll"],
    "python_packages": [],
    "os_min_build": 19041
  },
  "devices_dir": "devices",
  "default_device_profile": "acme_pro",
  "locales_dir": "locales",
  "default_locale": "zh_CN",
  "resource_lock_key": "dongle:{vid}:{serial}",
  "conflicting_processes": ["AcmeSuite.exe"],
  "conflict_policy": "warn"
}
```

### `plugins/acme.mouse/devices/acme_pro.json`

```json
{
  "schema_version": "2.0",
  "id": "acme_pro",
  "name": "ACME Pro",
  "description": "ACME Pro 26000 DPI 双模游戏鼠标",
  "match_priority": 50,
  "match": {
    "usb_hid": [
      { "vid": "0x1D57", "pid": "0xFA95", "usage_page": "0x000B", "usage": "0x0000", "transport_hint": "wired" },
      { "vid": "0x1D57", "pid": "0xFA65", "usage_page": "0xFF00", "usage": "0x0001", "transport_hint": "dongle_24g" }
    ],
    "ble": [],
    "logical_id_strategy": {
      "namespace": "acme.mouse",
      "fields": ["serial_number", "feature_signature", "mac_address", "vid_pid_path"]
    }
  },
  "capabilities": [
    {
      "type": "telemetry",
      "name": "mouse_telemetry",
      "schema": { "supports_battery": true, "poll_interval_ms": 2000, "metrics": ["polling_rate_hz", "battery_percent"] }
    },
    {
      "type": "stateful_switch",
      "name": "mouse_controls",
      "schema": {
        "switches": {
          "polling_rate_hz": { "label": "回报率", "value_type": "enum", "value": 1000, "options": [125, 500, 1000, 4000] },
          "dpi_stage_1": { "label": "DPI 1", "value_type": "int", "value": 800, "min_value": 50, "max_value": 26000 }
        }
      }
    }
  ],
  "defaults": { "polling_rate_hz": 1000, "dpi_stage_1": 800 },
  "profile_params": { "wired_pid": "0xFA95", "model_byte": "0x95", "max_dpi": 26000 }
}
```
