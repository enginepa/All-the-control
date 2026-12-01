<div align="center">
  <img src="src/ATC.App/Assets/atc.ico" alt="All The Control 图标" width="96">
  <h1>All The Control (ATC)</h1>
  <p>面向 Windows 11 的模块化多硬件统一控制基座与自动化控制台</p>
  <p>
    <a href="README.md">简体中文</a> | <a href="README.en.md">English</a>
  </p>
  <p>
    <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8.0-512BD4">
    <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4">
    <a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/License-GPL--3.0-blue.svg"></a>
  </p>
</div>

<!-- UI 预览占位：将截图复制到 docs/images/ 并替换下方文件名。 -->
![ATC 深色界面预览](docs/images/atc-ui-dark.png)
![ATC 浅色界面预览](docs/images/atc-ui-light.png)

可通过下文的 `--capture-ui` 命令生成界面截图与 `ui_audit.json`；从输出中选择深色和浅色截图，放入 `docs/images/` 后替换以上占位链接。

## 为什么选择 ATC

多品牌外设、户外电源等设备往往各自要求安装常驻后台软件，带来重复资源占用，也难以跨设备共享状态或建立联动。ATC 提供一个本地控制基座，设备厂商适配由独立插件承担。

- **双架构隔离宿主**：`ATC.Host.x64` 与 `ATC.Host.x86` 分别作为进程运行，通过 Named Pipe 上的 JSON-RPC 2.0 传递控制与状态消息，并可用 Seqlock 共享内存传输高频帧数据。插件程序集按架构加载；单个宿主实例异常时，隔离边界可避免直接拖垮桌面主程序。
- **多模设备融合与物理仲裁**：将有线、USB HID、2.4G 接收器、蓝牙 HID 与 BLE 连接归一到逻辑设备生命周期，支持自定义分组、手动合并/拆分及首选通道切换。
- **插件 UI 与扩展窗口**：通过 `AssemblyLoadContext` 动态加载外部 .NET 插件；插件可声明控制选项卡和独立扩展窗口，并提供 `locales/` 多语言资源。
- **本地遥测自动化与可取消电源保护**：规则可按 `设备名:遥测键` 绑定触发源，并配置迟滞、持续时间与冷却；动作可联动设备，也可启动可取消的关机、休眠或睡眠倒计时。
- **Windows 桌面体验与本地网关**：提供深浅色主题、窗口背景样式、原生托盘与单实例唤醒。HTTP REST + WebSocket 网关默认监听 `127.0.0.1`，默认要求 Token（`/health` 健康检查除外），并可在设置页关闭。

## 架构概览

```mermaid
flowchart LR
    App[ATC.App<br/>WPF 桌面控制台] -->|本地调用| Core[ATC.Core<br/>设备调度与自动化]
    Core <-->|Named Pipe<br/>JSON-RPC 2.0| X64[ATC.Host.x64]
    Core <-->|Named Pipe<br/>JSON-RPC 2.0| X86[ATC.Host.x86]
    Core -.->|高频帧数据<br/>Seqlock 共享内存| X64
    Core -.->|高频帧数据<br/>Seqlock 共享内存| X86
    Plug64[外部 .NET 插件程序集<br/>x64] -->|AssemblyLoadContext| X64
    Plug86[外部 .NET 插件程序集<br/>x86] -->|AssemblyLoadContext| X86
```

`ATC.App` 与 `ATC.Core` 是桌面程序中的不同项目组件；宿主进程加载相应架构的外部插件程序集。详见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

> **文档状态：** `docs/ARCHITECTURE.md` 目前仍包含旧的 TAMP/Python/Qt 方案描述，与当前 .NET 8/WPF 实现不完全一致。上图及本 README 的运行时描述以当前源码为准，该架构文档需要后续校准。

## 快速开始

### 普通用户

1. 在 Windows 10/11 上安装 .NET 8 Windows Desktop Runtime。使用 x86 插件时，还需要对应架构的 .NET 运行时。
2. 获取并解压绿色便携包，启动其中的 ATC 桌面程序。便携包依托本机运行时，不需要安装独立厂商后台软件。
3. 将插件放入 `plugins/<插件 ID>/`，目录中提供 `manifest.json` 和插件程序集；按插件要求一并放置设备配置、语言资源及原生依赖。
4. ATC 的 SQLite 数据库、设置和日志位于程序目录的 `data/`（数据库为 `data/atc.db`，日志位于 `data/logs/`）。插件凭据的具体存放位置由插件实现和说明决定；使用前请检查该插件的数据处理方式。

### 开发者：构建与验证

在仓库根目录使用 PowerShell。首次构建可先还原依赖：

```powershell
dotnet restore .\ATC.sln
dotnet build .\ATC.sln --no-restore -m:1 --disable-build-servers
```

运行集成验证基线：

```powershell
dotnet exec .\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll
```

测试通过时输出 `DOTNET_ALL_TESTS_PASSED`。导出 UI 截图和审计结果：

```powershell
dotnet exec .\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --capture-ui .\artifacts\ui-capture
```

截图命令会在目标目录生成 PNG 和 `ui_audit.json`；这些输出可用于挑选 README 预览图。UI 捕获在 Windows 桌面环境运行。

## 插件开发

插件使用 `ATC.Sdk` 中的 `[AtcPlugin]` 与 `IDeviceAdapter`。下面是一个**只演示 SDK 生命周期接线的只读骨架**，不会与真实硬件通信；接入设备前，必须实现真实握手、遥测读取和错误处理。

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

namespace Example.AtcPlugin;

[AtcPlugin("example.readonly", ArchKind.X64, "Example read-only adapter")]
public sealed class ExampleAdapter : IDeviceAdapter
{
    private string _logicalDeviceId = string.Empty;

    public Task<AdapterInitResult> InitAsync(AdapterContext context, CancellationToken ct = default)
    {
        _logicalDeviceId = context.LogicalDeviceId;
        return Task.FromResult(new AdapterInitResult
        {
            Ready = true,
            ActiveDeviceProfileId = context.DeviceProfileId,
        });
    }

    private TelemetrySnapshot EmptySnapshot() => new()
    {
        LogicalDeviceId = _logicalDeviceId,
        Status = DeviceStatus.Online,
    };

    public Task<TelemetrySnapshot> RefreshAsync(CancellationToken ct = default) =>
        Task.FromResult(EmptySnapshot());

    public Task<TelemetrySnapshot> RequestTelemetryAsync(
        IReadOnlyList<string>? metricKeys = null, CancellationToken ct = default) =>
        Task.FromResult(EmptySnapshot());

    public Task<Dictionary<string, object?>> SetControlAsync(
        ControlCommand command, CancellationToken ct = default) =>
        Task.FromException<Dictionary<string, object?>>(
            new NotSupportedException("This sample is read-only."));

    public Task RenderFrameAsync(
        ReadOnlyMemory<byte> frameData, FrameHeader header, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<DeviceStatusReport> PollStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(new DeviceStatusReport
        {
            Status = DeviceStatus.Online,
            Telemetry = EmptySnapshot(),
        });

    public Task<Dictionary<string, object?>> AttachEndpointAsync(
        string logicalDeviceId,
        TransportKind transport,
        Dictionary<string, object?> hardwareParams,
        Dictionary<string, object?>? config = null,
        CancellationToken ct = default) =>
        Task.FromException<Dictionary<string, object?>>(
            new NotSupportedException("This sample does not support endpoint aggregation."));

    public Task<Dictionary<string, object?>> DetachEndpointAsync(
        string logicalDeviceId, CancellationToken ct = default) =>
        Task.FromException<Dictionary<string, object?>>(
            new NotSupportedException("This sample does not support endpoint aggregation."));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

插件类须有无参构造函数，特性中的 `pluginId` 应与插件清单 ID 对应。`PluginManifest` 支持 `runtime: "dotnet"`、`arch`、`entry_assembly`、`devices_dir`、`locales_dir`、`control_tabs` 与 `ui_windows` 等字段；设备型号和能力应按系列拆分配置，而不是在代码中写死单一型号。

请从 [src/ATC.Sdk](src/ATC.Sdk) 核对真实接口，并阅读 [docs/PLUGIN_SPEC.md](docs/PLUGIN_SPEC.md)。

> **规范状态：** `docs/PLUGIN_SPEC.md` 当前仍包含 `adapter.py`、Python runtime 等旧格式，与主仓库当前 C# 插件加载实现不一致。请将该文档作为待校准的历史清单阅读；具体 API 和清单字段以 SDK 源码及当前插件加载器为准，不要照搬 Python 入口示例。

## 本地 API 与外部联动

本地网关提供 `GET /health`、`/api/v1/devices/*` 和 WebSocket `/ws`；REST 还包含实例及插件路由。`/health` 用于健康检查，不要求 Token；其他 REST 路由与 WebSocket 默认要求有效 Token。默认监听地址为 `127.0.0.1`，允许免 Token 的回环访问是可配置项。设置页提供网关总开关，可停止监听。

建议外部自动化客户端仅在本机连接，并通过 `Authorization: Bearer <token>` 发送凭据；不要将网关直接暴露到公网。

## 隐私、安全与免责声明

- ATC 基座不向项目服务上报使用遥测，不要求联网才能启动和控制本地设备；基座的设置、SQLite 数据库、日志和网关 Token 保存在本地 `data/` 中。
- 外部插件可选择调用厂商云服务或其他网络端点。使用这类插件时，实际联网行为及凭据存储由插件决定；请先阅读对应插件说明。不要将 Token、账号文件或设备隐私数据提交到公共仓库。
- 本项目是独立开源硬件控制基座，与任何硬件品牌均无官方关联。自动化电源控制及向设备写入硬件参数可能造成数据丢失、设备异常或其他损害；用户应先核实协议与设备状态，并自行评估和承担风险。

## 路线图与贡献

欢迎贡献：

- 通过公开协议文档或可复核证据实现的纯协议 C# 插件；
- 简体中文、英文及其他语言的翻译；
- 可复现的自动化场景、测试用例和开发文档改进。

提交 Issue 时请说明设备型号、连接方式、复现步骤和相关日志，并移除 Token、账号及个人信息。提交 PR 时请保持改动聚焦，说明协议来源、支持型号范围、验证命令和结果；涉及写入控制的改动应包含安全依据。贡献前请阅读 [LICENSE](LICENSE)。
