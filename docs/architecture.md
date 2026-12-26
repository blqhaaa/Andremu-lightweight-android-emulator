# Architecture and decisions

ANDREMU manages a local Windows session. The source root originally contained a 0.1.0 Electron shell. Its packaged ASAR and portable executable remain in the original dist folder. The original interface only changed views. The native manager retains device-oriented navigation and uses WinForms backed by the .NET runtime already available on this development PC. It does not initialize Chromium. The separate companion, added later in the workspace, can connect on request.

## Boundaries

| Component | Contract |
| --- | --- |
| Native/Setup | Sdk discovers local installations, streams approved downloads, prompts through a UI callback, and verifies local image hashes. Only this subsystem needs network access from the manager. |
| Machine and Store | Machine validates profiles and generates AVD settings. Store owns the instance manifest, paths, SDK creation subprocess and storage locks. Each ID is am_ plus 32 hexadecimal characters. Display names never become commands. |
| Archive | Export from a stopped VM, flatten managed overlays to raw data and copy selected partitions into a checked archive. Restore creates a new AVD using local SDK tools. |
| Native/Runtime | Session holds a file lease, starts one SDK emulator, observes exit and verifies the console identity and Android boot property. The SDK owns the accelerated renderer, virtual devices, NAT, audio and storage engine. |
| Native/Guest | Guest validates Android package names, prepares requests, parses responses and sends input only through the targeted session. FrameReport parses Android HWUI timestamps. Gesture normalizes points for the one-shot placement canvas. |
| Host and Governor | Windows counters, process and OS probes, bounded sampling and priority policy. Only sessions and the visible Performance view start the three-second timer. |
| Shell | Native WinForms views, user confirmation, session registry and cancellation. The UI can switch among running instances. Long user operations run one at a time. |
| API and companion | Current-user activation pipe for shortcuts. An explicit companion launch adds one duplex pipe with a random per-launch name. Both directions use length-prefixed UTF-8 JSON. Only named operations are permitted. Destructive actions use Windows prompts. The renderer cannot specify a destination for host writes. |
| Checks and Installer | Tests use their own app host for SDK fixtures. Production binaries do not contain these fixtures. Setup stages files, checks inventory and registers a per-user uninstaller. |

## Storage

Settings and device JSON live below Local App Data. Every device has its own SDK config and writable disk state. SDK system images are shared. Writes use temporary files with flush and replacement. The manifest is reapplied before startup. A failed operation may leave an unregistered folder or installation backup. The app preserves unregistered data for inspection. AVD folders must not be shared with another tool. Archive hashes detect corruption, they cannot authenticate a malicious disk image. Reconnect checks process identity, start time, SDK path, listening port ownership and the console name before taking control.

## Technology trade-offs

- The [Android Emulator](https://developer.android.com/studio/run/emulator-commandline) couples a QEMU backend with an appropriate Android kernel and virtual driver stack. Stock QEMU, VirGL and a hand-built generic disk would require a separately maintained guest conversion and testing effort. The SDK avoids an additional viewer, framebuffer copy and input transport. Host, auto and software are SDK requests. The driver determines available APIs. There is no independent Vulkan pipeline or shader cache here.
- Use [Windows Hypervisor Platform](https://developer.android.com/studio/run/emulator-acceleration) where available. Linux KVM and macOS Hypervisor.framework need native platform ports. [Waydroid](https://waydro.id/) depends on Linux container facilities. [Genymotion](https://docs.genymotion.com/usage/desktop/general_settings/) also delegates virtualization to a backend. Neither is required. Other commercial players are workflow references only. No competing product was benchmarked, embedded, modified or used as an image source.
- Rust, C++, Slint, egui and direct Win32 are possible alternatives if measurements justify replacing the UI. WinForms uses the installed Windows desktop runtime with no web rendering process. Most of the measured manager working set is shareable. Further optimization should separately measure first-paint time and private resident pages. The optional Electron client costs additional processes.
- Small per-device JSON files avoid a database service, migration tooling and native database libraries. A schema migration and stronger recovery journal should precede incompatible changes. SDK QCOW2 support remains internal to the emulator. No custom balloon driver, framebuffer, kernel driver or application binary translation is bundled.
- ARM-only packages require a compatible Android ABI or a separately licensed translator. Compatibility, integrity and native library behavior cannot be inferred from a CPU brand. Use a matching official build or hardware. Directly modifying a guest image can invalidate boot and snapshots.

## Release boundary

The native distribution is framework-dependent. The optional Electron build is a development convenience. Package the native executable with all companion files in the portable folder. The installer inventories only that flat payload. The Linux guest build is an experiment external to the Windows release.
