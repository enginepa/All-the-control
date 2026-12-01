---
name: atc-plugin-generator
description: Generate or port a hardware adapter plugin for All The Control (ATC) using its current .NET SDK, manifest, and host architecture. Use when a user asks an agent to create, migrate, or validate an ATC hardware plugin.
---

# ATC plugin generator

Create a maintainable ATC hardware plugin for the user's own device or device family. Follow the repository's current C# SDK contracts, preserve a clear protocol evidence trail, and validate the plugin before delivery.

## Sources of truth

Before designing or editing a plugin:

1. Read the repository's `AGENTS.md`, `docs/PLUGIN_SPEC.md`, `src/ATC.Sdk/Adapters/AtcPluginAttribute.cs`, `src/ATC.Sdk/Adapters/IDeviceAdapter.cs`, and the relevant SDK models and host loader.
2. Compare the prose and examples in `docs/PLUGIN_SPEC.md` with the current source. That document currently contains legacy Python terms such as `adapter.py`, `runtime.sdk.DeviceAdapter`, and Python runtime/package fields. These do not describe the current C# plugin loader. Record the mismatch in the work summary and never generate a Python adapter or invent C# members from those examples.
3. For API names, signatures, manifest properties, and loading behavior, use the checked-out source as authoritative. Re-read the current files when working in a different repository revision.
4. Do not assume that a plugin schema field, helper, UI contract, or device capability exists unless it is defined in the current source.

## Start by choosing a generation mode

If the user has not already selected a mode, ask them to choose one before inspecting or generating implementation details. Explain the tradeoffs without selecting on their behalf.

### Mode A — Pure protocol implementation (recommended; suitable for open-source contribution)

- Implement the protocol in pure C# using public documentation, user-provided captures, device documentation, or a compatible open-source implementation.
- Do not depend on proprietary vendor binaries.
- Keep protocol evidence and supported-model information with the plugin documentation.
- Encourage the user to contribute a clean implementation to the ATC community through a pull request.

### Mode B — Wrapper around an original vendor DLL (personal local use)

- Proceed only when the user explicitly selects this mode and is authorized to inspect and use the locally installed driver.
- Limit inspection to the relevant installed driver directory and user-approved files. Identify exported symbols or managed assembly interfaces and build a narrowly scoped P/Invoke or managed interop wrapper.
- Load native dependencies only through the plugin's architecture-specific host (`ATC.Host.x86` or `ATC.Host.x64`) and the current plugin loader's native dependency layout. Do not copy DLLs into system directories or alter global `PATH`.
- **Explicit warning to the user:** a plugin produced by this mode must never be uploaded to a public repository together with the original closed-source vendor DLL. Do not commit, attach, publish, or include proprietary DLLs, vendor binaries, or other restricted files in a public contribution. Keep the wrapper and required binary files local unless their redistribution is explicitly permitted.
- Do not bypass licensing, access controls, or security mechanisms. If the DLL interface cannot be used lawfully or safely, stop and ask the user for another source or mode.

### Mode C — Port from another ecosystem

- Migrate from a Home Assistant integration, an open-source Python/TypeScript library, or a documented mobile protocol definition into C# contracts from the current `ATC.Sdk`.
- Check the source project's license and attribution requirements before reusing code or protocol data. Prefer reimplementing behavior from documented interfaces over copying incompatible implementation code.
- Record the upstream project, relevant version, license, and protocol references in the generated plugin documentation.

## Required workflow

### 1. Inventory the hardware family

- Ask for the model family, transports, available devices, and relevant public documentation or user-provided evidence.
- Identify every supported model, not just the unit currently connected.
- Extract VID/PID pairs and other identifiers from the appropriate driver `.inf`, device-description tables, protocol documents, or other authorized evidence. Record the source for every identifier.
- Build a model-capability matrix covering, as applicable, transports, match identifiers, profile ID, telemetry, controls, firmware/protocol differences, and architecture-specific dependencies.
- Keep model-specific match rules and capability declarations in per-model profiles where the current manifest/profile loader supports them. Do not hard-code a single VID/PID, model byte, or capability set as if it represented the whole product family.

### 2. Design detection and safe lifecycle behavior

- Use only current SDK APIs. The present adapter contract is `ATC.Sdk.Adapters.IDeviceAdapter`; its lifecycle includes `InitAsync`, `RefreshAsync`, `RequestTelemetryAsync`, `SetControlAsync`, `RenderFrameAsync`, `PollStatusAsync`, `AttachEndpointAsync`, `DetachEndpointAsync`, and `DisposeAsync`. Confirm exact parameter and return types in the checked-out `IDeviceAdapter.cs` before coding.
- At connection initialization/handshake, dynamically identify the actual model and supported capabilities from observed device data. Use the current `AdapterContext` and profile models, and report a resolved profile through `AdapterInitResult.ActiveDeviceProfileId` or the current status model when appropriate.
- Represent unsupported operations explicitly. Do not return success-shaped results for commands that were not sent or verified.
- Make cancellation, disconnect, disposal, and repeated initialization safe. Do not block lifecycle methods indefinitely on device I/O.

### 3. Apply the hardware-write safety gate

- Begin with read-only discovery and telemetry. Build and verify that path before enabling any control writes or power operations.
- Open write controls one at a time only after the read-only path is stable and the command semantics are understood.
- In the code comment adjacent to every hardware parameter write or power-control command, cite its protocol source: document URL and section, specification revision/page, or a capture/evidence reference and the observed command fields. Explain any inferred values.
- Validate ranges, enumerations, model capability, device state, and cancellation before sending writes. Never silently widen a supported range or send an undocumented command.
- If evidence is insufficient to establish a safe command, leave it unsupported and report the gap rather than guessing.

### 4. Implement package files using current contracts

- Use `[AtcPlugin(pluginId, architecture, displayName)]` as declared in the current `ATC.Sdk.Adapters` namespace; verify the constructor and `ArchKind` values in source.
- Implement `IDeviceAdapter` exactly as defined in the current SDK. The adapter must be concrete, discoverable, and constructible by the loader; confirm the current loader's constructor and attribute-discovery requirements.
- Use the current `PluginManifest` and device-profile model. Verify properties such as `runtime`, `arch`, `entry_assembly`, `devices_dir`, `locales_dir`, `capabilities`, `control_tabs`, and `ui_windows` against source before emitting a manifest. Do not copy legacy Python manifest examples.
- Declare only the models, capabilities, UI tabs, extension windows, and native dependencies the implementation actually supports.
- Keep public protocol references and translations with the plugin. Keep local-only credentials and vendor binary dependencies out of public source control.

### 5. Verify the plugin end to end

Before delivery, complete all of the following:

1. Re-read `docs/PLUGIN_SPEC.md` as a checklist, mark the items that still apply to the current implementation, and call out stale or contradictory Python requirements rather than satisfying them literally.
2. Build the plugin and the base solution. From the repository root, the current baseline command is:

   ```powershell
   dotnet build .\ATC.sln --no-restore -m:1 --disable-build-servers
   ```

   If dependencies have not been restored, run `dotnet restore .\ATC.sln` first.
3. Run the current integration baseline:

   ```powershell
   dotnet exec .\tests\ATC.Tests\bin\Debug\net8.0-windows10.0.19041.0\ATC.Tests.dll
   ```

   Confirm `DOTNET_ALL_TESTS_PASSED`. This validates the base suite; it does not by itself prove the new hardware protocol works.
4. Verify the new plugin's actual manifest and entry assembly are discovered by the host for the declared architecture. Where the existing test fixture does not include the new plugin, add or run an appropriate isolated/simulated host-load check rather than claiming the baseline covers it.
5. Test initialization, successful read-only polling/refresh, expected unsupported controls, cancellation, disconnect, reconnect, endpoint behavior if implemented, and disposal. Confirm no unhandled exception or stuck host remains.
6. With physical hardware, keep initial validation read-only. Report the exact device/profile, transport, tested telemetry, and any untested write operations. Never claim a hardware write is safe merely because the plugin builds.

## Delivery summary

Report:

- Selected mode and protocol sources/license references;
- Supported model/VID/PID/capability matrix and explicitly unsupported models/features;
- Plugin files and host architecture;
- Build, base-suite, plugin-load, and lifecycle validation results;
- Any unresolved protocol, credential-storage, or hardware-write risks.

For Mode B, repeat the public-repository restriction in the final summary and clearly identify proprietary files that must remain local.
