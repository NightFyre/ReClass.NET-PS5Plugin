# ReClass.NET-PS5Plugin

Inspect live PS5 user-process memory in **ReClass.NET x64** using a running PS5Debug command service. The plugin supplies the process list, memory map, modules and bytes through ReClass.NET's native provider interface. Classes, pointer nodes, nested structures, projects and code generation use the host's built-in support.

<img width="1408" height="1040" alt="ReClass.NET displaying live PS5 memory" src="https://github.com/user-attachments/assets/a92d9ae3-8807-443a-b6dc-1106e5aba48e" />

## Install

| ReClass.NET host | DLL in the prebuilt ZIP | Windows runtime |
| --- | --- | --- |
| [TetzkatLipHoka v1.4.0.0 x64](https://github.com/TetzkatLipHoka/ReClass.NET/releases/tag/v1.4.0.0) | `Release\Tetzkat\PS5Plugin.dll` | .NET 10 Desktop Runtime x64 |
| [ReClassNET v1.2 x64](https://github.com/ReClassNET/ReClass.NET/releases/tag/v1.2) | `Release\Legacy\PS5Plugin.dll` | .NET Framework 4.7.2 or later 4.x |

Use the matching prebuilt DLL if you have the release ZIP, or build it from source below. Close ReClass.NET, copy the matching DLL into the host's `x64\Plugins\` directory, and start `x64\ReClass.NET.exe`. Keep the DLL's exact name because the host uses it to find the plugin entry point. Install one matching DLL per host. The main menu will include **PS5Debug**.

## Inspect and edit memory

1. Start the PS5Debug service that already works with PS5 Debug Studio, then launch the game or application. Use the PS5's IPv4 address and the command port, normally TCP **744**.
2. In ReClass.NET, open **PS5Debug → Connect…**. The plugin checks the debugger version and process-list reply before switching the native provider. The last successful address and port are saved locally.
3. Open ReClass.NET's standard **Attach to Process** picker and select the intended PID, such as `eboot.bin`. Leave **Load Symbols** unchecked for PS5 targets. The attachment selects a process for memory commands without suspending it.
4. Enter a class address using the normal expression syntax. For example, `<eboot.bin> + 20` is module-relative and `[[<eboot.bin> + 20] + 18] + 28` follows two native pointer reads. The Tetzkat fork also accepts `0x`-prefixed hex offsets. These offsets illustrate syntax. Use offsets from your own layout. Plain bracket dereferences and ordinary pointer nodes use eight-byte addresses in x64.
5. To edit, choose **PS5Debug → Enable writes for attached process** and confirm. Edit a value in a writable mapping. The same menu item disables writes again. Detaching, switching processes, reconnecting or hitting a failed write resets permission.
6. Reattach from the picker after a game restarts so ReClass.NET loads the new PID and module addresses. After a connection loss, use **PS5Debug → Reconnect…** first. **Disconnect** restores the built-in Windows provider.

Use the command connection on a trusted LAN. The basic port-744 protocol carries process data and write commands without encryption or peer authentication.

## Build in Visual Studio

1. Install the **.NET 10 SDK**. For IDE builds, use a Visual Studio version that supports .NET 10 with the **.NET desktop development** workload. Install the **.NET Framework 4.7.2 targeting pack** for the legacy build.
2. Copy the fork's managed `x64\ReClass.NET.dll` to `Dependencies\Tetzkat\ReClass.NET.dll`. For the legacy build, copy v1.2's `x64\ReClass.NET.exe` to `Dependencies\ReClass.NET.exe`. You can also pass an absolute managed assembly path as the MSBuild property `ReClassNetPath`.
3. Open `PS5Plugin.sln` and build **Release | x64** for the Tetzkat fork. To select the legacy host, build with `-p:ReClassHost=Legacy`.

From a PowerShell prompt at the repository root, for example:

```powershell
dotnet build PS5Plugin.sln --configuration Release -m:1
dotnet run --project Tests/PS5Plugin.Tests.csproj --configuration Release
dotnet build PS5Plugin.sln --configuration Release -m:1 -p:ReClassHost=Legacy
dotnet run --project Tests/PS5Plugin.Tests.csproj --configuration Release -p:ReClassHost=Legacy
```

Build output is under `bin\x64\Release\net10.0-windows` for the fork and `bin\x64\Release\net472` for the legacy host when building the solution. Pass the built plugin path after `--` to check its loader metadata.

The mock runner validates wire framing under fragmentation, process enumeration, map conversion, both write acknowledgements, readback, 64-bit pointer chains through the adapter, concurrent callers, and disconnect or restart behavior. The runner exits nonzero on failure.

For the Windows host integration test, put the release's matching `NativeCore.dll` beside the referenced managed host assembly. The test invokes ReClass.NET's own `RemoteProcess.ParseAddress` against the loopback mock:

```powershell
dotnet run --project Tests/PS5Plugin.Tests.csproj --configuration Release -p:HostIntegration=true
```

## Behavior and troubleshooting

| Symptom | What to check |
| --- | --- |
| **PS5Debug** is missing | Confirm the DLL's exact name, that it is in the x64 installation's `Plugins` folder, and that you copied the build for that host. |
| Connection fails | Check the IPv4 address, command port and whether the payload is running. Compare the endpoint that works in PS5 Debug Studio. A payload loader port and the debug event port serve different purposes. |
| The picker shows Windows processes | Connect from the PS5Debug menu to activate the provider. Use that menu to switch back to Windows so the plugin can detach before the host switches providers. |
| The picker is empty | Open **PS5Debug → Check process list…** to see the active provider, endpoint and the number of records the payload returned. Compare with PS5 Debug Studio's process refresh at the same endpoint. A positive PID is shown even if the payload omits its name. |
| A process is listed but cannot be attached | Its PID may have exited, or the payload could not supply a usable user-space map. Select the current PID and check the host log for a `[PS5Debug]` entry. |
| A pointer or module expression looks wrong | Reattach after a restart and compare the VM map with PS5 Debug Studio. Module bases come from the lowest matching named mapping, including the `executable` alias. Unnamed segments and ambiguous or truncated map names can limit module resolution. |
| Access is rejected | The full range must have read or write permission as appropriate. A missing or inaccessible read clears the requested buffer slice. A write also rechecks the current PID and map. |
| A write fails mid-request | Writes are disabled after a failed command. Read the location again before making another edit. A multi-byte write can have changed a prefix if the payload failed or the connection dropped. |

One TCP stream is shared by the provider. Commands are serialized, replies are read to their specified length, and short reads go directly into the ReClass.NET buffer. Process liveness and map checks are rate-limited during normal refresh. A lost or malformed reply closes the stream and invalidates the attachment. Each attachment gets a new handle, and a changed known main image base invalidates the current handle. The protocol has no process-generation token, so an identical PID, name and image base reused between observations can be indistinguishable.

PS5Debug-NG's basic read can acknowledge a request and return zero-filled or partial data if the underlying target memory changes after map validation. Payload variants using that behavior provide no per-read completion status. Module information comes from VM mappings rather than a loader module table. Process control, hardware breakpoints and debugger events are outside the memory provider.

The two DLLs build against their respective shipped x64 host assemblies. Loopback tests exercise the base protocol and the fork's address evaluator. The fork's Windows UI and live PS5 attachment still need a smoke test. Connect through the **PS5Debug** menu. To open a local dump, disconnect from PS5Debug so the host can select its built-in provider.

## Protocol references and credits

The plugin uses the base protocol shared by PS5Debug-NG and legacy libdebug. The client sends the little-endian 12-byte command header. Process records are 36 bytes, and VM map records are 58 bytes. Read and write requests use a 32-bit PID, 64-bit virtual address and 32-bit byte count. Writes require both the readiness status and the final result. These sizes and commands were checked in the references below.

- [ReClass.NET v1.2](https://github.com/ReClassNET/ReClass.NET/tree/v1.2) by KN4CK3R and contributors supplies the managed plugin API and native override interfaces. Its license is MIT.
- [TetzkatLipHoka/ReClass.NET](https://github.com/TetzkatLipHoka/ReClass.NET/tree/v1.4.0.0) supplies the .NET 10 host and fork-specific provider interface.
- [ReClass.NET-PCSX2Plugin](https://github.com/NightFyre/ReClass.NET-PCSX2Plugin/tree/30429469ffaca3b585ca0b1117fba6b7e6db3e0f) by NightFyre supplied the build and registration conventions. [MemoryPipePlugin](https://github.com/ReClassNET/ReClass.NET-MemoryPipePlugin/tree/0a82081309bf42a3867ce168906881ae5ed569a5) shows how a remote provider uses the managed callback API.
- [PS5 Debug Studio client](https://github.com/alfizari/PS5Debug-studio/blob/6c734d1f97497dd251482844a5b42f6db1e17a3c/ps5debug_client.py) and [PS5Debug-NG protocol](https://github.com/Pharaoh2k/ps5debug-NG/blob/8c399cf80ce9a70153ddf79316354b5b4fc765ec/PROTOCOL.md) describe the host and payload sides of the wire protocol. The NG handlers in [`proc.c`](https://github.com/Pharaoh2k/ps5debug-NG/blob/8c399cf80ce9a70153ddf79316354b5b4fc765ec/debugger/source/proc.c) show the actual response sequence.
- [Original PS5Debug](https://github.com/devcrono/ps5debug/tree/852171863f00ba25a8fb0a49b7b3a281bbee8ee4) credits Ctn and SiSTRo and documents its compatibility with [libdebug](https://github.com/jogolden/ps4debug/tree/b446dced06009705c6f8d70e79113637d1690210/libdebug/csharp) by golden. Legacy compatibility is based on that documented protocol and still needs a live check on a legacy payload.

The new plugin is distributed under [MIT](LICENSE), consistent with the PCSX2 plugin. The upstream host, clients and payloads retain their own licenses. The distribution contains the independent managed client and adapter.
