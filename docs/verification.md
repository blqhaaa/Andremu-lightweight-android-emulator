# Verification report • 0.2.0

Tested on Windows x64, build 26300, 12 logical processors, about 31 GiB physical RAM, .NET SDK 8.0.424 and .NET 8 Desktop Runtime. Date of tests 2026-12-25. This development machine exceeds the intended low-end hardware target.

## Result

The native manager builds in Debug and Release. The local automated suite passed. The unsigned installer passed its isolated --verify path. A fresh extraction of the source archive built and ran the suite without the original workspace's node_modules or build output. A separately extracted portable executable completed the desktop benchmark. These tests used the installed Windows runtime. No machine-wide install or registry modification was performed.

The Android runtime itself has **not passed live acceptance**. No matching Android SDK Emulator and x86_64 system image were detected. HTTPS requests to Google's official SDK repository failed to establish a connection. Java 21 was present. A hypervisor presence check succeeded. The SDK's acceleration result is unknown. ADB files from unrelated products were left untouched.

## Desktop benchmark

Each sample file has an initial reading plus 15 samples about one second apart. The first run used the staged payload, the second the unpacked portable ZIP. Both used the application's benchmark mode with a new data directory and hidden launch. No device, Electron process or live performance page was required. The activation listener used its own per-process name. Timing spans Windows process creation to WinForms Shown. It is not a measurement of a rendered pixel or user interaction. CPU is process CPU time divided by measured elapsed time and logical processor count. The process I/O counters exclude the JSON report itself. Other workloads were running on this host.

| Metric | Staged app | Extracted ZIP |
| --- | ---: | ---: |
| Startup | 484 ms | 566 ms |
| Duration | 15.14 s | 15.16 s |
| Mean normalized CPU | 0.077% | 0.043% |
| Mean total resident | 55.16 MiB | 55.14 MiB |
| Mean private resident | 10.08 MiB | 10.07 MiB |
| Mean shareable resident estimate | 45.07 MiB | 45.07 MiB |
| Mean private committed | 14.20 MiB | 14.20 MiB |
| Peak sampled total resident | 55.61 MiB | 55.67 MiB |
| Read / written bytes during interval | 0 / 0 | 0 / 0 |

Raw data accompanies this report in manager-staged.json and manager-extracted.json. Total resident exceeded 50 MiB. Shareable means the difference between resident pages and the private working set from Windows process counters. It does not show simultaneous use by other processes. Commit is private allocation backed by the system. Neither quantity measures guest RAM or GPU memory. The performance screen samples the tracked emulator process when present, which can be a launcher on an unfamiliar SDK revision. Disk usage reports logical file lengths and Windows allocation estimates separately from virtual disk capacity.

## Automated coverage

- Configuration validation, corrupted preference recovery, low space handling, lock conflicts, hardware setting updates, deletion and independent raw test partition export/import.
- Command-line SDK package fixture with accepted and declined prompts, incomplete images, digest changes, invalid paths and unsafe ZIP entries.
- Runtime test processes exercise emulator startup arguments, local serial selection, wrong AVD rejection, boot completion, graphics fallback, pause/resume, shutdown, explicit force, reconnect, early exit, cancellation, snapshots and interrupted writes. All guests in these tests are fixtures.
- APK metadata, split selection, ABI checks, command targeting, key mapping coordinates, frame timestamp parser, priority and power hysteresis.
- Hidden WinForms window navigating all nine views, missing SDK gating, light/dark theme, small window, same-user named pipe, fragmented requests, oversized request rejection and settings validation.
- Installer payload integrity, upgrade, failure recovery, modified-file handling, repair and removal in disposable folders. True shell integration needs the separate procedure in Installer/README.md.

## Repeatable matrix

Run scripts/Release.ps1 -Measure to build and measure. Compare samples with scripts/Compare.ps1 -Baseline old.json -Candidate new.json on the same host, image, duration, workload and power mode. Use at least five repetitions before inferring a regression. The live test command is in README.md. It creates a new device and removes that test device after shutdown. The sample runner keeps reports and screenshots locally, so inspect them before sharing.

| Scenario | Procedure and expected evidence | Status |
| --- | --- | --- |
| A | Launch manager without guest and collect 16 readings. | Measured |
| B | Live test cold boot and launcher sample. Inspect actual guest MemTotal in Diagnostics. | Pending |
| C | Supply a lightweight APK. Verify package, resumed activity and capture. Interact and check app response. | Pending |
| D | Repeat with a compatible 3D app. Capture hardware-specific frame data separately where HWUI is unavailable. | Pending |
| E | Start a five-minute Performance recording and minimize the player. Repeat foreground. | Pending |
| F | Live test pause and resume, save snapshot, time restore, verify visible app state. | Pending |
| G | Set the final live test argument to 5. Confirm the package survives reboot. | Pending |
| H | On a 4 GiB machine use Lite. Record host free memory, guest memory, governor transitions and paging. | Pending |
| I | Run two disposable instances where capacity permits. Check distinct serials and separate writable files. | Pending |
| J | Use consecutive 30-minute recordings over several hours. Compare memory drift, stop the guest and measure recovered host memory. | Pending |

No CPU priority, snapshot, disk conversion, renderer or low-RAM benefit has been claimed on actual Android. Verify cold boot, touch, keyboard, clipboard, audio and network on each supported SDK before relying on this release.
