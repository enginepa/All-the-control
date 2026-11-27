# R2 架构设计：GitHub 开源本体、全插件私密库隔离与双架构运行时评估

> **文档状态**：Architecture Design (Planning Only — **不直接调整现有本地目录结构，不执行 `git init` / `commit` / `push`**)  
> **适用范围**：`d:\TAMP\control` 仓库拆分治理、安全防泄漏体系与 `runtime/python64/` vs `runtime/python32/` 演进规划  
> **对应需求**：`R2. GitHub 开源本体、全插件私密库隔离与双架构运行时评估`  
> **关联架构文档**：`docs/ARCHITECTURE.md`、`docs/architecture/01_DOCS_SYSTEM_AND_PROMPTS.md`、`03_DEVICE_MULTICONN_LIFECYCLE.md`、`04_AUTOMATION_ENGINE.md`、`05_UNIFIED_UI_AND_THEMING.md`

---

## 1. 仓库拆分总体架构（GitHub 开源本体 vs. 全量插件私密库）

### 1.1 双仓库拓扑决策：全量 `plugins/*` 统一纳入单一私密库

经对 `d:\TAMP\control` 进行只读全量盘点，当前工作区**尚未初始化 Git**（无 `.git/`、无 `.gitignore`，仅存在 `data/.gitkeep` 占位文件），但包含三类性质截然不同的资产：开源基座代码、包含厂商逆向/二进制/云端协议的硬件插件、以及本机运行期状态与便携 Python 环境。

本架构明确采用**“双仓库硬隔离”**模型，并设定不可动摇的归属红线：

1. **仓库 A — GitHub 开源本体库（`tamp-control`，Public）**：
   - 承载平台级无关硬件的通用基座：`core/`、`runtime/*.py`（SDK、进程宿主与 UI SDK）、`ui/`、`themes/`（内置 `themes/{winui3,md3,miuix}/` 主题包）、`locales/`、`docs/`、`plugins/README.md`、`data/.gitkeep`、`start.bat`、`requirements*.txt`、运行时引导脚本与 CI 防泄漏门禁。
2. **仓库 B — 全量插件私密库（`tamp-control-plugins`，Private）**：
   - **所有现存与未来的硬件驱动插件（`plugins/*`，包括 `ecoflow.delta3`、`inphic.mouse`、`langtu.l1` 以及后续新增插件）必须全部统一纳入这一个私密仓库独立管理**。
   - **明确禁止**“仅将 `ecoflow.delta3` 单独拎出私有化、而把鼠标/键盘插件留在开源本体”的半隔离方案。

### 1.2 现存全量 3 个插件均必须纳入私密库的事实依据

| 插件 ID | 架构 / 传输 | 含有的敏感 / 逆向 / 专有资产（已实证） | 严禁进入开源本体的原因 |
|---|---|---|---|
| **`ecoflow.delta3`** | `x64` / BLE + 云端 | 1. `native/ecoflow_keydata.bin`（65,280 B，提取自官方 Android APK `lib/arm64-v8a/libnative-lib.so` 的 `login_key` 255×256 密钥查找表，vaddr `0x2a83ec`）。<br>2. `native/README.txt`（记录 APK v6.18.0 JNI 符号、密钥派生公式及本机路径 `<LOCAL_USER_DIR>\Downloads\app-release-zh.apk`）。<br>3. `adapter.py`（逆向得到的 `0x5A5A` 会话帧、`secp160r1` ECDH、`0xAA` V3 CRC8/CRC16、`Pd335Sys`/`Pd335BmsBp` Protobuf 字段表）。<br>4. `ui_window.py`（硬编码各区云端 REST 域名与设备绑定/证书探测逻辑，读写 `account.json`）。 | 包含厂商专有加密查找表二进制、APK 逆向细节、专有协议帧结构与云端鉴权交互细节，存在知识产权与合规风险。 |
| **`inphic.mouse`** | `x86` / USB HID（有线 + 2.4G） | 1. `native/x86/hiddriver_1.dll`（81,408 B，PE `0x014C`）与 `native/x86/hidapi.dll`（84,480 B，PE `0x014C`）——直接从官方 INPHIC HUB 驱动提取的闭源 32 位 DLL。<br>2. `adapter.py`（逆向得到的 `Cmd 0x0C`、`Cmd 0x04` 56B DPI 包、`Cmd 0x05` 15B 灯效包、校验规则及 36 字节 `HidDeviceInfo` 绑定）。<br>3. `devices/*.json`（9 款型号精确参数与固件特征）。 | 直接再分发闭源第三方厂商二进制 DLL，且内含完整逆向协议报文字典。 |
| **`langtu.l1`** | `x64` / USB HID（有线 + 2.4G） | 1. `native/README.txt`（记录 `C:\Program Files\LANGTU-L1\DeviceDriver.exe` PE 分析结论）。<br>2. `adapter.py`（逆向得到的 `device_type=201` `kb-k600t` HID 报告协议、由 `layouts/kb-k600t.xml` 提取的 `KEY_USAGE_MAP` 与 `LIGHT_MODES`）。 | 包含针对厂商官方程序 `DeviceDriver.exe` 的逆向分析记录与专有报文协议表。 |

> **附带开源合规示例替代**：若开源本体希望展示插件写法，应在 `docs/PLUGIN_SPEC.md` 或 `docs/guides/` 中仅保留虚构的 `acme.mouse` 文档示例（与真实厂商协议完全解耦）。

---

## 2. 本体与插件之间的架构边界与前置解耦清单

在执行物理仓库拆分前，必须先厘清并消除当前代码中残留的**越界依赖**与**契约漏斗**。

### 2.1 当前已实证的边界违规项（Audit Findings）

| 编号 | 违例位置（精确文件与行号） | 现存违规事实 | 拆分后风险 |
|---|---|---|---|
| **V1a** | `plugins/ecoflow.delta3/ui_window.py:36-37` | 直接执行 `from ui.plugin_windows import PluginWindowHost` 与 `from ui.theme import ThemeTokens`，并在第 13–34 行直接继承 `PySide6.QtWidgets.QDialog`。 | 私密插件强耦合开源本体 `ui/` 内部实现与 `QtWidgets` 类签名；本体重构 UI 引擎或更换主题 Token 结构（R5）时会直接破坏私密插件。 |
| **V1b** | `ui/plugin_windows.py:215-217`<br>`ui/main_window.py:591`<br>`core/discovery.py:225, 268-281` | `PluginWindowManager._resolve_entry_path()` 硬编码 `plugins_root = (self._main.workspace_root / "plugins").resolve()`，`ui/main_window.py:591` 硬编码打开 `(self.workspace_root / "plugins").resolve()`，且 `PluginManifest.to_public_dict()` 排除了 `plugin_dir`（`exclude=True`）。 | 将 `plugins/*` 移至 `TAMP_PLUGINS_DIR` 后，`ui/` 在本地工作区找不到插件目录，`ecoflow_account` 等 `scope="both"` 窗体与“打开插件目录”按钮全部失效，且直接在 `ui/` 进程内 `importlib` 违背进程/仓库隔离。 |
| **V2** | `plugins/ecoflow.delta3/native/README.txt:4`<br>`plugins/langtu.l1/native/README.txt:4` | 分别记录 `<LOCAL_USER_DIR>\Downloads\app-release-zh.apk`（含研发本机个人用户目录路径）与 `C:\Program Files\LANGTU-L1\DeviceDriver.exe`。 | 即使在私密库中，个人本地磁盘用户名路径也属于环境信息泄露，需在入库前脱敏。 |
| **V3** | `data/plugins/ecoflow.delta3/account.json` | 1,365 B 运行期文件存放于工作区 `data/`，内含实时 `token`、`user_id`、`devices`、`sn_owner_map`、`mqtt_summary`。 | 若缺少严格的 `.gitignore` 规则，极易在 `git add .` 时把用户真实账号凭据推上仓库。 |
| **V4** | `core/discovery.py:158` vs `runtime/sdk.py:163-168` | `CapabilityDeclaration.schema_def` 仅为无类型 `dict[str, Any]`，未与 `runtime/sdk.py` 共享模型联合校验；`stateful_switch` 缺失 `button` 原语，`telemetry.metrics` 缺失 `MetricDescriptor`。 | 本体与私密插件各自演进时容易产生静默字段不兼容，且无法被 R4 自动化引擎与 R5 统一 UI 消费。 |

### 2.2 目标解耦架构与强制边界规则

拆分后的依赖方向必须形成**严格的单一有向无环图（DAG）**：

```text
  [ Open-Source Core Repo ]                    [ Private Plugins Repo ]
  ┌───────────────────────────┐                ┌────────────────────────────┐
  │ core/ (FastAPI, Discovery,│                │ plugins/<plugin_id>/       │
  │  Registry, Broker, Sched, │  JSON-RPC/SHM  │  ├── manifest.json         │
  │  Automation, I18n)        │◄──────────────►│  ├── adapter.py            │
  │                           │   & Pydantic   │  ├── devices/*.json        │
  │ ui/ (Unified UI & Themes) │   Discovery    │  ├── locales/*.json        │
  └────────────┬──────────────┘                │  └── native/<arch>/        │
               │                               └─────────────┬──────────────┘
               ▼                                             │ (ONLY allowed imports)
  ┌───────────────────────────┐                              │
  │ runtime/                  │◄─────────────────────────────┘
  │  ├── sdk.py (Stable ABI)  │
  │  ├── ui_sdk.py [Planned]  │  <-- 替代直接 import ui.*
  │  └── instance_host.py     │
  └───────────────────────────┘
```

**前置解耦清单（执行拆分/发布前必须完成或纳入 R3/R4/R5 实施排期）**：

1. **新增 `runtime/ui_sdk.py` 并解除 `ui/` 本地插件路径硬编码（消除 V1a + V1b，最高优先级）**：
   - 定义稳定接口 `PluginUiHostProtocol`（同时导出 `UiHostProtocol = PluginUiHostProtocol` 类型别名；提供 `t()`、`load_plugin_data()`、`save_plugin_data()`、`delete_plugin_data()`、`send_device_command()`、`update_device_config()`、`open_external_url()`、`show_status()`、`refresh_main_ui()` 及兼容方法 `get_plugin_data_dir()`、`get_locale()`、`theme_summary()`）、只读不可变主题快照 `UiThemeSnapshot` 及**声明式 SDUI Schema**（表单、向导步骤、只读表格、状态弹窗）。
   - **解决 V1b（禁止 `ui/` 硬编码 `workspace_root / "plugins"`）**：`core/` 通过 `/api/v1/plugins` 暴露已解析的插件根目录/SDUI 元数据（供本地桌面过渡桥与“打开插件目录”消费），`ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 不再直接拼接 `workspace_root / "plugins"`；同时在 Phase 1–3 过渡期间，`ui/app.py` 保留 `QtWidgets.QApplication` 托管 `LegacyQtDialogBridge` 与系统托盘。
   - **目标态（Phase 4 SDUI 守护进程托管）**：`scope="both"`/`"plugin"` 窗口（如 `ecoflow_account`）完全在 **`core/` 守护进程托管的插件 UI Host 子进程** 中执行 `PluginUiHostProtocol`（不依赖已连接设备 `InstanceHost`，也不在 `ui/` 进程内 `importlib`），`ui/` 仅通过 `GET /api/v1/plugins/{id}/ui/{wid}`、`POST /api/v1/plugins/{id}/ui/{wid}/action` 与 WS `plugin.ui_updated` 交互；且 `save_plugin_data("account.json", ...)` / `refresh_main_ui()` 自动触发 `DiscoveryManager.notify_plugin_data_changed(plugin_id)` 立即刷新 `cloud_mqtt` 合成发现（见 R5 `05_UNIFIED_UI_AND_THEMING.md` §3.4）。
   - 将 `plugins/ecoflow.delta3/ui_window.py` 迁移为仅导入 `runtime.ui_sdk`（零 `from ui.*`、零 `from core.*`），长期转为纯声明式 SDUI 规范。
2. **明确核心发现无硬编码原则**：
   - 核查确认 `core/` 不允许硬编码任何插件 ID（如 `"ecoflow.delta3"`、`"inphic.mouse"`、`"langtu.l1"`）；所有插件发现、Profile 匹配、Capabilities、Locales、SDUI 均由 `DiscoveryManager` 读取 `manifest.json` + `devices/*.json` 动态驱动。
3. **统一 `runtime/sdk.py` 联合契约（消除 V4）**：
   - `core/discovery.py` 在扫描阶段直接调用 `runtime/sdk.py` 导出的类型化 `MetricDescriptor` 与 `ControlSchema`（`button`/`toggle`/`slider`/`select`）以及多通道声明校验，确保私密插件独立开发时仅靠本地校验即可确认兼容开源本体。
4. **脱敏 `native/README.txt` 并严格分离运行时数据目录（消除 V2/V3）**：
   - 将 `<LOCAL_USER_DIR>\Downloads\app-release-zh.apk` 脱敏为 `<official-ecoflow-apk-v6.18.0>`；确保所有插件均通过 `DeviceContext` / `PluginUiHostProtocol`（别名 `UiHostProtocol`）提供的 `data/plugins/<plugin_id>/` 路径读写用户数据，严禁写回 `plugins/` 目录。

---

## 3. 私密插件加载机制对比与推荐方案

在“开源本体”与“全量插件私密库”拆分为两个独立 Git 仓库后，运行时与开发态需要一种既不污染本体 Git 状态、又能让 `core/discovery.py` 无缝加载 `plugins/*` 的挂载机制。

### 3.1 三种加载机制深度对比

| 评估维度 | 方案 1：Git Submodule (`plugins/` 作为私有子模块) | 方案 2：同级兄弟仓库 + 多路径发现（`TAMP_PLUGINS_DIR` / `plugins.paths`） | 方案 3：签名/私有离线插件包（`.tamp-plugin` Zip / Wheel 解包器） |
|---|---|---|---|
| **工作机制** | 开源库 `.gitmodules` 将私密库挂在某目录（注意：若直接挂 `plugins/` 则会覆盖开源 `plugins/README.md`，通常需挂在 `plugins_private/`）。 | 两个完全独立的平行目录（如 `d:\TAMP\control` 与 `d:\TAMP\tamp-control-plugins`）。`DiscoveryManager` 按优先级扫描 `TAMP_PLUGINS_DIR` 环境变量、配置文件 `plugins.paths` 及本地 `./plugins/`（`core/discovery.py:505` 已跳过 `.git` 隐藏目录！）。 | 将私密插件打包为带 `manifest.json` 与 SHA-256 校验摘要的 `.zip` / `.tamp-plugin` 归档，通过 UI/CLI 安装解压至 `data/installed_plugins/` 或 `%LOCALAPPDATA%/TAMP/Control/plugins/`（兼容扫描旧路径 `%LOCALAPPDATA%/TAMP/plugins/`）。 |
| **开源库污染风险** | **中-高**：开源库中必须记录子模块 URL 与 Commit SHA（每次私密插件提交都需在本体库更新 gitlink 提交，极易泄露私有开发节奏或私有仓库地址）。 | **极低（最优）**：开源库中**零**任何私密仓库 URL、SHA 或路径痕迹；本地开发也可配合 Windows 目录联接（`mklink /J`）或环境变量零改动联调。 | **极低**：开源本体仅包含通用的签名验证与包解压器代码。 |
| **多插件热重载与调试体验** | **中**：切换分支或拉取需 `git submodule update --remote`，且开源/私密跨仓提交琐碎。 | **极优**：开发者直接在兄弟目录编辑并提交私密库，调用 `POST /api/v1/plugins/reload` 秒级热重载；CI/本地一键切换多套插件集。 | **较差（开发期）**：每次改动都需重新打包安装，适合终端分发而非日常源码开发。 |
| **终端用户/分发部署体验** | **差**：要求用户具备 Git 与私密库 SSH/PAT 权限。 | **中**：需同时复制或配置两个目录。 | **极优**：单文件拖放或自动更新导入，支持完整性校验与版本回滚。 |

### 3.2 推荐方案：开发态“兄弟双仓 + 多目录发现” + 分发态“插件目录/签名包”双模加载

推荐采用 **“方案 2（开发主力）+ 方案 3（发布分发）”** 的演进组合：

1. **核心代码轻量扩展点（`core/discovery.py`）**：
   - 将当前单一 `self.plugins_dir` 扩展为有序搜索列表 `plugin_search_dirs: list[Path]`，解析优先级为：
     1. 启动参数 `--plugins-dir` / 环境变量 `TAMP_PLUGINS_DIR`（支持 `;` 分隔多路径）；
     2. 用户配置文件 `data/runtime_config.json` 中的 `plugins.paths`；
     3. 默认工作区 `./plugins/`（兼容当前单目录习惯）及用户安装目录 `%LOCALAPPDATA%/TAMP/Control/plugins/`（可向后兼容扫描旧路径 `%LOCALAPPDATA%/TAMP/plugins/`）。
   - **充分利用已验证现有逻辑**：`core/discovery.py:505`（`if not sub.is_dir() or sub.name.startswith(".") or sub.name == "__pycache__": continue`）已天然跳过 `.git`、`__pycache__` 等隐藏目录。这意味着即便在过渡期直接将私密仓库克隆或目录联接至 `plugins/`（或直接指向兄弟目录 `..\tamp-control-plugins`），`.git/` 也不会干扰插件扫描。
   - 冲突消解策略：若多个搜索路径存在相同 `manifest.id`，按搜索优先级保留首个并记录告警日志，避免隐式覆盖。
2. **发布/分发形态**：
   - 终端离线发行包可将私密插件打包为受签名/哈希校验的 `.tamp-plugin`（Zip）归档，经 UI “导入插件包”或 CLI 解包到隔离目录，结合 `DiscoveryManager` 的路径逃逸检查（`core/discovery.py:569-574`）与权限审计加载执行。

---

## 4. 防误提交、忽略规则与密钥/敏感资产防护体系

### 4.1 开源本体库（`tamp-control`）`.gitignore` 完整设计

当前工作区没有任何 `.gitignore` 文件，且 `runtime/` 目录同时混合存放了**核心 Python 源码**（`runtime/__init__.py`、`sdk.py`、`instance_host.py`）与**体积达 377.40 MB 的便携 Python 二进制环境**（`runtime/python64/` 与 `runtime/python32/`）。因此**绝对不能**整目录忽略 `runtime/`、`plugins/` 或 `data/`，必须使用精准的“忽略 + 例外放行”策略：

```gitignore
# ==============================================================================
# TAMP Control (Open-Source Core) — .gitignore
# ==============================================================================

# --- 1. Python 字节码与本地虚拟环境 ---
__pycache__/
*.py[cod]
*$py.class
*.egg-info/
.venv/
venv/
.pytest_cache/
.mypy_cache/
.ruff_cache/

# --- 2. 全量私密插件硬隔离（仅保留开源占位文档） ---
plugins/*
!plugins/README.md
!plugins/.gitkeep

# --- 3. 本机运行期数据、设备库与用户凭据（仅保留目录占位） ---
data/*
!data/.gitkeep
data/devices.db*
data/ui_settings.json
data/runtime_config.json
data/plugins/
**/*.token
**/*.key
**/*.pem
**/account.json
.env
.env.*

# --- 4. 便携 Python 二进制分发环境（保留 runtime/*.py 核心源码！） ---
runtime/python64/
runtime/python32/
runtime/*.zip

# --- 5. 二进制原生库、逆向固件包与日志拦截 ---
*.dll
*.exe
*.bin
*.apk
*.so
*.pyd
*.log
logs/

# --- 6. IDE / OS 临时文件 ---
.vscode/
.idea/
Thumbs.db
Desktop.ini
```

### 4.2 全量插件私密库（`tamp-control-plugins`）`.gitignore` 与内容卫生规则

私密库需要追踪 `plugins/<plugin_id>/` 的源码、`devices/*.json`、`locales/*.json` 以及确实必需的插件只读资产（如 `ecoflow_keydata.bin` 与 `inphic.mouse/native/x86/*.dll`），但**严禁**追踪运行期凭据、本地日志与缓存：

```gitignore
# ==============================================================================
# TAMP Control Plugins (Private Repository) — .gitignore
# ==============================================================================

__pycache__/
*.py[cod]
.pytest_cache/

# 严禁将用户账号、Token、SQLite、设备快照带入插件源码仓
**/account.json
**/*.token
**/*.key
**/*.pem
**/*.db
**/*.db-shm
**/*.db-wal
**/.env
**/logs/
**/*.log

# 严禁将逆向原文件（完整 APK、官方安装包 exe）提交进仓库
*.apk
*.msi
*.7z
*.rar
!native/**/*.bin
!native/x86/*.dll
!native/x64/*.dll
```

### 4.3 纵深防泄漏门禁（Pre-commit + Gitleaks + CI Guardrails）

仅靠 `.gitignore` 无法防止开发者使用 `git add -f` 或在代码中硬编码 Token/路径。必须部署三层纵深防护：

1. **本地 `pre-commit` 钩子（强制拦截）**：
   - 开源库配置 `.pre-commit-config.yaml`：
     - 启用 `detect-private-key`、`check-added-large-files`（阈值 `500 KB`，直接阻断误提交的 DLL/Python 包/BIN）。
     - 自定义本地脚本钩子 `forbid-private-plugins-and-secrets`：拒绝任何匹配 `^plugins/(?!README\.md$|\.gitkeep$)`、`^data/(?!\.gitkeep$)`、`^runtime/python(32|64)/` 或扩展名为 `.dll/.bin/.apk/.db` 的暂存文件，并扫描正则 `D:\\Users\\|C:\\Users\\|ecoflow\.com.*token`（允许文档脱敏示例除外）。
2. **密钥与隐私扫描（`.gitleaks.toml`）**：
   - 配置自定义规则检测 EcoFlow/云端 `token`、`mqtt_summary` 密钥、Base64 私钥与本地路径模式，同时在私密库中启用常规密钥扫描（仅对已登记的只读常量表 `ecoflow_keydata.bin` 路径做显式 allowlist）。
3. **GitHub Actions CI 阻断门禁（`.github/workflows/core-repo-guard.yml`）**：
   - 每次 PR 与 `push` 自动执行上述全量树扫描 + Gitleaks，若开源本体中出现任何真实插件代码、闭源二进制或本机用户信息，立即红牌失败（Fail Closed）。

---

## 5. 完整本地资产迁移与仓库归属清单（Plan Only）

> **声明**：本节为未来执行仓库初始化与拆分时的**计划清单（Runbook）**。本次设计任务严格遵守工作边界，**未对 `d:\TAMP\control` 执行任何文件移动、删除、重命名或 Git 命令**。

### 5.1 全量资产归属分类表

| 当前本地路径（`d:\TAMP\control\...`） | 规模 / 现状（已核实） | 目标归属分类 | 迁移前必要处理动作（Plan） |
|---|---|---|---|
| `core/`（`__init__.py`, `main.py`, `discovery.py`, `registry.py`, `scheduler.py`, `i18n.py`） | 6 文件，3,705 行 | **开源本体库** | 后续按 R3/R4 演进；在 `discovery.py` 增加多路径插件发现。 |
| `runtime/__init__.py`、`runtime/sdk.py`、`runtime/instance_host.py` | 3 文件，1,454 行 | **开源本体库** | 后续新增 `runtime/ui_sdk.py`；升级 `MetricDescriptor` 与 `ControlSchema`。 |
| `ui/`（`__init__.py`, `app.py`, `api_client.py`, `main_window.py`, `plugin_windows.py`, `theme.py`, `widgets.py`） | 7 文件，4,723 行 | **开源本体库** | 后续按 R5 重构统一 UI 与主题引擎。 |
| `themes/`（规划 `themes/{winui3,md3,miuix}/` 内置主题包） | 规划新增内置目录 | **开源本体库** | 随 R5 纳入开源本体仓；用户自定义主题存放于 `data/themes/`（受 `data/*` `.gitignore` 自动忽略）或 `%LOCALAPPDATA%/TAMP/Control/themes/`。 |
| `locales/`（`en_US.json`, `zh_CN.json`） | 2 文件，各 195 行 | **开源本体库** | 保持对称翻译，随 R3/R4/R5 扩充键空间。 |
| `docs/`（`PLUGIN_SPEC.md`, `architecture/*` 等） | 现有 1 文件 + 本次新增文档 | **开源本体库** | 后续按 R1 补齐 `contracts/`、`guides/`、`prompts/`、`adr/`。 |
| `plugins/README.md` | 1 文件，26 行 | **开源本体库** | 精简为占位与文档入口指针（由 `.gitignore` `!plugins/README.md` 放行）。 |
| `data/.gitkeep`、`start.bat`、`requirements.txt`、`requirements-x86.txt` | 4 文件 | **开源本体库** | 保留追踪；补充根目录 `README.md`、`.gitignore` 与运行时引导脚本。 |
| `plugins/ecoflow.delta3/`（`manifest.json`, `adapter.py`, `ui_window.py`, `devices/*.json`, `locales/*.json`, `native/README.txt`, `native/ecoflow_keydata.bin`） | 全部插件文件 | **全量插件私密库** | 1. 脱敏 `native/README.txt:4` 本机路径；<br>2. 将 `ui_window.py:36-37` 解耦为 `runtime.ui_sdk`。 |
| `plugins/inphic.mouse/`（`manifest.json`, `adapter.py`, 9 个 `devices/*.json`, `locales/*.json`, `native/x86/hidapi.dll`, `hiddriver_1.dll`） | 全部插件文件 | **全量插件私密库** | 原样迁入私密库；中期评估移除 32 位 DLL（见第 6 节）。 |
| `plugins/langtu.l1/`（`manifest.json`, `adapter.py`, `devices/l1_k600t.json`, `locales/*.json`, `native/README.txt`） | 全部插件文件 | **全量插件私密库** | 原样迁入私密库（核查 `native/README.txt` 仅含通用安装路径 `C:\Program Files\...`，无个人用户名）。 |
| `data/devices.db`（28,672 B）、`data/ui_settings.json`（55 B）、`data/plugins/ecoflow.delta3/account.json`（1,365 B） | 本机状态与账号 Token | **忽略的本机状态（不入任何库）** | 严格保留在运行机器本地并受 `.gitignore` 拦截。 |
| `runtime/python64/`（312.69 MB）、`runtime/python32/`（64.71 MB） | 便携 Python 3.11.9 | **忽略的运行期二进制（引导构建）** | 不入 Git；开源本体提供 `scripts/bootstrap_runtime.ps1` 从官方 embeddable zip + `requirements*.txt` 自动重建，或随 Release 压缩包分发。 |

### 5.2 非破坏性分阶段迁移执行手册（Runbook）

未来正式执行仓库分离时，应严格按以下顺序操作，全程保障 `d:\TAMP\control` 可随时回滚与运行：

1. **Phase 0 — 全量备份与快照校验**：
   - 将 `d:\TAMP\control`（排除可重建缓存）做只读备份；确认 `data/plugins/ecoflow.delta3/account.json` 与 `data/devices.db` 已在工作目录之外留存副本。
2. **Phase 1 — 解除代码强耦合与隐私脱敏**：
   - 实现 `runtime/ui_sdk.py` 并重构 `plugins/ecoflow.delta3/ui_window.py` 移除 `ui.*` 导入（`V1a`）；
   - 修复 `ui/plugin_windows.py:215-217` 与 `ui/main_window.py:591` 对 `workspace_root / "plugins"` 的硬编码（`V1b`），改由 `core/` `/api/v1/plugins` 暴露已解析插件路径与 SDUI 元数据（过渡期 `ui/app.py` 保留 `QApplication` 托管 `LegacyQtDialogBridge`）；
   - 脱敏 `plugins/ecoflow.delta3/native/README.txt` 第 4 行个人路径（`V2`）；
   - 在 `core/discovery.py` 增加 `TAMP_PLUGINS_DIR` / `plugins.paths` 多目录扫描支持。
3. **Phase 2 — 创建并初始化全量插件私密库（`tamp-control-plugins`）**：
   - 在同级目录创建 `d:\TAMP\tamp-control-plugins`（建议平铺存放 `ecoflow.delta3/`、`inphic.mouse/`、`langtu.l1/`）；
   - 写入第 4.2 节私密库 `.gitignore`，迁移 3 个插件目录并确认不包含任何 `account.json` 或 `.pyc`；
   - 本地运行 `git status` 逐文件复核后，推送至私有 GitHub 远端。
4. **Phase 3 — 初始化开源本体库（`tamp-control`）与防泄漏验证**：
   - 在 `d:\TAMP\control` 写入第 4.1 节 `.gitignore`、`.pre-commit-config.yaml` 与 `.gitleaks.toml`；
   - 将工作区内 `plugins/ecoflow.delta3`、`inphic.mouse`、`langtu.l1` 移出至兄弟私密库（或移走后通过 `TAMP_PLUGINS_DIR=..\tamp-control-plugins` 指向），执行 `git init` 后检查 `git status --ignored`；
   - **强制门禁**：`git ls-files` 中只能出现开源白名单文件，严禁出现任何 `plugins/<id>/`、`runtime/python*/`、`data/devices.db`、`account.json`、`*.dll`、`*.bin`；运行 `gitleaks detect` 确认 0 告警后再推送至公开 GitHub。
5. **Phase 4 — 双仓联调回归**：
   - 设置 `TAMP_PLUGINS_DIR=d:\TAMP\tamp-control-plugins`（或配置 `data/runtime_config.json`），执行 `start.bat` 验证 3 个插件正常加载、x64/x86 进程路由与热重载全部通过。

---

## 6. 双架构便携 Python 3.11.9（`runtime/python64/` vs `runtime/python32/`）成因分析与演进评估

### 6.1 现状成因：精确实证分析

经直接运行两套解释器并核查 `pip list`、PE 文件头与调度代码，仓库同时包含两套便携 Python 3.11.9 的精确事实与技术根因如下：

| 对比维度 | `runtime/python64/` | `runtime/python32/` |
|---|---|---|
| **Python 构建** | `3.11.9 AMD64`（Windows Embeddable，`python.exe` PE `0x8664`，103,192 B） | `3.11.9 32-bit Intel`（Windows Embeddable，`python.exe` PE `0x014C`，101,656 B） |
| **路径注入** | `python311._pth`（6 行）包含 `..\..`，自动将工作区根目录加入 `sys.path` | `python311._pth`（6 行）包含 `..\..`，自动将工作区根目录加入 `sys.path` |
| **磁盘占用** | **312.69 MB**（仅 `PySide6` 目录即占 **208.89 MB**） | **64.71 MB**（精简无界面宿主） |
| **已安装包清单** | `fastapi 0.165.0`、`uvicorn 0.54.0`、`websockets 17.4`、`PySide6_Essentials 6.12.0`、`bleak 3.1.0` + `winrt-*`、`hidapi 0.15.0`、`pywin32 312`、`psutil 7.2.2`、`pystray 0.19.5`、`pillow 13.0.0`、`pydantic 2.14.4`（对应 `requirements.txt`） | **仅 3 个顶层包**：`pydantic 2.14.4`、`pywin32 312`、`hidapi 0.15.0`（以及传递依赖，对应 `requirements-x86.txt`；**零 Qt / 零 FastAPI / 零 bleak**） |
| **实际承载组件** | `start.bat:12` 启动的主控守护进程（`core/main.py`）、Qt 桌面界面（`ui/`）、以及 `x64` 插件（`ecoflow.delta3`、`langtu.l1`） | **仅被 `plugins/inphic.mouse` 独占使用**（`core/scheduler.py:134-138` 按 `arch="x86"` 路由） |

**核心技术根因（Why `python32/` Exists）**：

1. **Windows 进程位宽硬约束**：在 Windows 操作系统中，64 位进程（AMD64 `0x8664`）与 32 位 DLL（x86 `0x014C`）位于不同的指针长度、调用约定（`__stdcall` `@N` 修饰 vs x64 单一调用约定）与 WoW64 子系统边界之上，64 位 Python 调用 `LoadLibrary` 加载 32 位 DLL 必然直接抛出 `WinError 193`（`ERROR_BAD_EXE_FORMAT`）。
2. **`inphic.mouse` 的 32 位闭源依赖**：`plugins/inphic.mouse/native/x86/` 下存放着从官方 INPHIC HUB 驱动提取的两个 32 位 x86 PE（`0x014C`）DLL——`hiddriver_1.dll`（81,408 B）与 `hidapi.dll`（84,480 B）。`plugins/inphic.mouse/adapter.py:538-663` 显式定义了 36 字节 32 位指针布局的 `HidDeviceInfo` 结构体（`assert ctypes.sizeof(HidDeviceInfo) == 36`），并绑定了 32 位 `@N stdcall` 导出函数（如 `_hid_enumerate@8`）。
3. **优雅的现有进程隔离机制**：为了在不把整个主控与 Qt 降级为 32 位的前提下运行 32 位闭源 DLL，平台采用了**跨进程位宽隔离**：
   - `core/scheduler.py:134-138` 的 `resolve_python_executable(arch)` 将 `ArchType.X86` 路由至 `runtime/python32/python.exe` 启动 `runtime.instance_host`；
   - 跨位宽进程间通过**位宽中立的通信契约**（`runtime/sdk.py:432-672`）交换数据：控制面走回环 TCP 换行分隔 JSON-RPC 2.0，高频帧数据面走定长 40 字节小端结构头 `SharedMemoryFrameBuffer`（`struct.Struct("<4sIQQIIII")`）。
   - 反观 `ecoflow.delta3`（纯 Python + 系统 `bcrypt.dll` + `bleak`）与 `langtu.l1`（纯 Python + 系统 `hid.dll`/`setupapi.dll`/`kernel32.dll`），均已原生运行在 `x64` 之上。

### 6.2 后续演进三大方案对比评估

| 演进方案 | 方案描述 | 优点 | 缺点 / 风险 | 适用场景 |
|---|---|---|---|---|
| **方案 A：维持捆绑双架构（现状延续）** | 核心仓库/发行包始终默认携带完整的 `python64`（312.69 MB）与 `python32`（64.71 MB），`DiscoveryManager` 启动即检查两者存在性。 | 零改造工作量；开箱即运行 `inphic.mouse`。 | 1. 即使仅使用 `ecoflow`/`langtu` 的用户也必须下载维护 64.71 MB 的 32 位 Python 及重复 `pydantic`/`pywin32`/`hidapi`；<br>2. 将 32 位依赖暴露给所有开源本体贡献者。 | 仅适合早期内部原型，不适合开源本体长期分发。 |
| **方案 B：保留核心 `arch` 隔离契约 + 按需懒加载/解耦 `python32`（短期推荐）** | 1. 源码仓（Git）通过 `.gitignore` 同时排除 `python64/` 与 `python32/`（改由引导脚本按需拉取）；<br>2. `core/discovery.py` 不再把缺失 `python32` 视为系统环境告警，仅当**已扫描到的插件显式声明 `arch="x86"`** 时，才在 `check_plugin_dependencies()` 提示缺失或触发一键按需下载构建 `runtime/python32/`；<br>3. 核心 `arch="x86"\|"x64"` 跨进程路由与架构中立 SHM/RPC 契约**永久保留**。 | 1. **开源本体与默认发行包瘦身至单架构 x64**；<br>2. 保留未来快速包装“尚未完成全协议逆向的 32 位闭源厂商 DLL 插件”的战略能力（无需先啃完逆向才能接入设备）；<br>3. `inphic.mouse` 现网立即可用无中断。 | 仍需维护 `requirements-x86.txt` 与按需安装引导逻辑。 | **开源化拆分初期与中长期插件生态兜底的最优解**。 |
| **方案 C：彻底消除现存插件对 `python32` 的依赖（中期推荐）** | 将 `plugins/inphic.mouse` 中的 32 位 `hiddriver_1.dll` / `hidapi.dll`（本质均只封装标准 Win32 HID `CreateFile` / `HidD_SetFeature` / `ReadFile` / `WriteFile`）重构为纯 64 位 Python + 系统 `hid.dll`/`setupapi.dll`/`kernel32.dll`（或 `python64` 已内置的 64 位 `hidapi 0.15.0`），将 `inphic.mouse` 升级为 `"arch": "x64"`。 | 1. 全部现存 3 个插件统一为纯 `x64`，实际运行不再需要拉起第二套 Python 环境；<br>2. 彻底脱离对两个闭源第三方 32 位 DLL 的二进制依赖，安全性与可维护性大幅提升。 | 需要对 `inphic.mouse` 9 款型号做有线 Feature 与 2.4G Report 回归测试（尤其是 `hiddriver_1.dll` 内部特征报文的纯 HID 复现验证）。 | **当前私密插件库自身的技术债清偿目标**。 |

### 6.3 最终架构评估结论

综合**仓库轻量开源**、**现网设备零回归**与**未来第三方闭源驱动兼容性**三项指标，推荐采用 **“短期实施方案 B + 中期推进方案 C”** 的双阶段演进路线：

1. **Git 仓储层面（立即确立）**：开源本体 Git 仓库**不提交**任何 `runtime/python64/` 或 `runtime/python32/` 二进制目录，仅保留 `requirements.txt`、`requirements-x86.txt` 与自动化环境引导脚本（`scripts/bootstrap_runtime.ps1`）。
2. **核心架构层面（永久保留能力，默认单架构运行）**：
   - **保留** `core/scheduler.py` + `runtime/sdk.py` 中基于 `arch="x86" | "x64"` 的跨进程位宽隔离机制（该设计成本极低且高度内聚，是接入遗留 32 位闭源硬件 SDK 的重要安全阀）。
   - 将 `runtime/python32/` 降级为**可选（Optional / Lazy-Provisioned）插件运行时**：无 `arch="x86"` 插件时，本体桌面端与发行包无需携带 `python32`；仅当用户挂载需要 32 位环境的私密插件时按需引导安装。
3. **私密插件层面（中期技术债清理）**：参照 `langtu.l1` 范式，排期将 `inphic.mouse` 从 `native/x86/*.dll` 迁移至 64 位系统 HID `ctypes` / 64 位 `hidapi`（`"arch": "x64"`），使全部存量插件实现纯 64 位无第三方二进制依赖运行。

---

## 7. R2 规划验收自检表

- [x] 明确全量 `plugins/*`（`ecoflow.delta3`、`inphic.mouse`、`langtu.l1` 及未来全部插件）统一归入单一私密库，**未**单独拎出 `ecoflow.delta3`。
- [x] 完整列出已验证的本体/插件边界违例（`ecoflow.delta3/ui_window.py:36-37`、`native/README.txt` 本机路径、`account.json` 凭据）及 `runtime/ui_sdk.py` 解耦清单。
- [x] 对比 Git Submodule、兄弟双仓 + `TAMP_PLUGINS_DIR`、离线签名包三种机制，并给出推荐双模加载方案。
- [x] 给出开源本体与私密库完整 `.gitignore`（精准保留 `runtime/*.py`、`plugins/README.md`、`data/.gitkeep`）、Pre-commit / Gitleaks / CI 防泄漏规则。
- [x] 给出完整本地资产归属表与非破坏性迁移 Runbook（严格规划态，未修改任何本地文件或执行 Git 命令）。
- [x] 基于实测数据（`python64` 312.69 MB vs `python32` 64.71 MB、`inphic.mouse` 32 位 PE `0x014C` DLL 与 36B 结构体）解释双架构 Python 成因，并完成三方案评估与两阶段演进建议。
