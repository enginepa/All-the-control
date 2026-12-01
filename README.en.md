<div align="center">
  <img src="src/ATC.App/Assets/atc.ico" alt="All The Control icon" width="96">
  <h1>All The Control (ATC)</h1>
  <p>A modular multi-device control foundation and automation console for Windows 11</p>
  <p>
    <a href="README.md">简体中文</a> | <a href="README.en.md">English</a>
  </p>
  <p>
    <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8.0-512BD4">
    <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4">
    <a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/License-GPL--3.0-blue.svg"></a>
  </p>
</div>

<!-- UI preview placeholders: copy screenshots to docs/images/ and update these filenames. -->
![ATC dark UI preview](docs/images/atc-ui-dark.png)
![ATC light UI preview](docs/images/atc-ui-light.png)

Run `--capture-ui` as shown below to generate UI screenshots and `ui_audit.json`. Select dark- and light-theme screenshots from the output, place them in `docs/images/`, and replace the placeholder links above.

## Why ATC?

Multi-brand peripherals and portable power stations often require separate, always-running vendor applications. This duplicates resource usage and makes cross-device automation difficult. ATC provides a local control foundation while keeping hardware-specific integrations in separate plugins.

- **Isolated x64 and x86 hosts**: `ATC.Host.x64` and `ATC.Host.x86` run as separate processes. Named Pipe JSON-RPC 2.0 carries control and status messages; Seqlock shared memory can carry high-frequency frame data. Plugin assemblies are loaded for the matching architecture, and host-process isolation limits the impact of an individual host failure on the desktop application.
- **Multi-transport device fusion and arbitration**: Wired, USB HID, 2.4 GHz receiver, Bluetooth HID, and BLE endpoints participate in a unified logical-device lifecycle, with custom groups, manual merge/split, and preferred-transport switching.
- **Plugin UI and extension windows**: External .NET plugins are loaded through `AssemblyLoadContext`. Plugins can declare control tabs and standalone extension windows, and provide localized resources in `locales/`.
- **Local telemetry automation and cancellable power protection**: Rules can bind to a `device name:telemetry key` pair and configure hysteresis, sustained duration, and cooldown. Actions can coordinate devices or start a cancellable shutdown, hibernate, or sleep countdown.
- **Windows desktop experience and local gateway**: The app includes light/dark themes, window backdrop styles, a native tray icon, and single-instance wake-up. The HTTP REST + WebSocket gateway listens on `127.0.0.1` by default and requires a token by default, except for the `/health` health check. It can be disabled in Settings.

## Architecture

```mermaid
flowchart LR
    App[ATC.App<br/>WPF desktop console] -->|in-process calls| Core[ATC.Core<br/>device scheduling and automation]
    Core <-->|Named Pipe<br/>JSON-RPC 2.0| X64[ATC.Host.x64]
    Core <-->|Named Pipe<br/>JSON-RPC 2.0| X86[ATC.Host.x86]
    Core -.->|high-frequency frame data<br/>Seqlock shared memory| X64
    Core -.->|high-frequency frame data<br/>Seqlock shared memory| X86
    Plug64[External .NET plugin assembly<br/>x64] -->|AssemblyLoadContext| X64
    Plug86[External .NET plugin assembly<br/>x86] -->|AssemblyLoadContext| X86
```

`ATC.App` and `ATC.Core` are separate project components in the desktop application; host processes load external plugin assemblies for their architecture. See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

> **Documentation status:** `docs/ARCHITECTURE.md` still contains descriptions of an older TAMP/Python/Qt design and does not fully match the current .NET 8/WPF implementation. The diagram and runtime descriptions here follow the current source; the architecture document needs a future update.

## Quick start

### For users

1. On Windows 10/11, install the .NET 8 Windows Desktop Runtime. Using x86 plugins also requires the matching runtime architecture.
2. Download and extract the portable package, then launch the ATC desktop application. The package uses the locally installed runtime and does not require separate vendor background applications.
3. Place plugins under `plugins/<plugin-id>/` with a `manifest.json` and plugin assembly. Include device profiles, localization resources, and native dependencies as required by each plugin.
4. ATC stores its SQLite database, settings, and logs in `data/` beside the application (`data/atc.db` and `data/logs/`). The location of plugin credentials depends on each plugin's implementation and documentation; review its data handling before use.

### For developers: build and validation

Run these commands in PowerShell from the repository root. Restore dependencies on the first build:

```powershell
dotnet restore .\ATC.sln
dotnet build .\ATC.sln --no-restore -m:1 --disable-build-servers
```

Run the integration validation baseline:

```powershell
dotnet exec .\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll
```

A successful run prints `DOTNET_ALL_TESTS_PASSED`. Export UI screenshots and the audit report with:

```powershell
dotnet exec .\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll --capture-ui .\artifacts\ui-capture
```

The capture command writes PNG files and `ui_audit.json` to the target directory. Use the images for the README previews. UI capture requires a Windows desktop session.

## Developing plugins

Plugins use `[AtcPlugin]` and `IDeviceAdapter` from `ATC.Sdk`. The following **read-only skeleton demonstrates SDK lifecycle wiring only**; it does not communicate with real hardware. Implement and verify the actual device handshake, telemetry reads, and error handling before connecting hardware.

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

An adapter class needs a parameterless constructor, and its attribute `pluginId` should match the plugin manifest ID. `PluginManifest` supports fields such as `runtime: "dotnet"`, `arch`, `entry_assembly`, `devices_dir`, `locales_dir`, `control_tabs`, and `ui_windows`. Model support and capabilities should cover the device family rather than hard-coding one device.

Check the actual interfaces in [src/ATC.Sdk](src/ATC.Sdk), then read [docs/PLUGIN_SPEC.md](docs/PLUGIN_SPEC.md).

> **Specification status:** `docs/PLUGIN_SPEC.md` still contains older `adapter.py` and Python runtime formats that do not match the current C# plugin loader. Treat it as a historical checklist that needs alignment; use the SDK source and current loader as the authority for APIs and manifest fields. Do not copy its Python entry-point examples.

## Local API and integrations

The local gateway provides `GET /health`, `/api/v1/devices/*`, and the WebSocket endpoint `/ws`; REST also includes instance and plugin routes. `/health` is an unauthenticated health check. Other REST routes and WebSocket connections require a valid token by default. The default bind address is `127.0.0.1`; allowing loopback requests without a token is a configurable option. The Settings page has a master switch that stops the gateway from listening.

External automation clients should connect locally and send credentials with `Authorization: Bearer <token>`. Do not expose the gateway directly to the public internet.

## Privacy, security, and disclaimer

- The ATC core does not report usage telemetry to project services and does not require an internet connection to start or control local devices. Core settings, the SQLite database, logs, and gateway token are kept in the local `data/` directory.
- External plugins may call vendor cloud services or other network endpoints. Their actual network activity and credential storage are plugin-specific; review the plugin documentation before use. Do not commit tokens, account files, or private device data to public repositories.
- This is an independent open-source hardware control foundation and is not officially affiliated with any hardware brand. Automated power actions and writes to hardware parameters can cause data loss, device faults, or other damage. Verify the protocol and device state, assess the risks, and assume responsibility before enabling them.

## Roadmap and contributing

Contributions are welcome in these areas:

- Pure-protocol C# plugins based on public protocol documentation or verifiable evidence;
- Simplified Chinese, English, and other translations;
- Reproducible automation scenarios, tests, and developer documentation.

When opening an issue, include the device model, connection type, reproduction steps, and relevant logs, with tokens, account data, and personal information removed. Keep pull requests focused and describe protocol sources, supported models, and validation commands/results. Changes that write to hardware should include a safety rationale. Please read the [LICENSE](LICENSE) before contributing.
