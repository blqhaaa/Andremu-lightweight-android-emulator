# ANDREMU 0.6.0 Alpha

Windows checks cover settings, SDK fixtures, session lifecycle, the companion pipe, offline navigation, quick search, recording commands, invalid output handling and contact sheet geometry. The screenshot in the README is the offline Studio page. Live Android recording, app pin launches, FPS readings and fullscreen require a provisioned SDK and hardware testing. GitHub-hosted CI has not been run here.

## 0.3.2


Fixed shutdown when a QEMU worker exits before its launcher. The two-process Windows fixture reproduced the original ExitCode exception and passed after retaining a handle. Added shutdown elapsed time and preset switching on stopped Android 13 devices. A live SDK guest remains unverified.

## 0.3.1

Two Android 13 presets added for new devices only. Guest commands verified with fixtures. Actual rendering and overlay availability remain unverified.

New in this alpha: monochrome desktop and companion, variable Windows typography, decimal SDK image IDs, API 37.2 and 37.0 choices, stable tool installation on fresh setup, and a guest major API check after boot. Local checks use fixtures. A live Android 17 boot still requires a provisioned SDK. Previous performance figures below refer to 0.2.0.

Windows x64 engineering preview. Real guest execution remains an open release gate.

## Checklist

- [x] Inspect original portable distribution, ASAR, source, SDK availability and dependencies. Keep the original distribution.
- [x] Replace required browser process with a native manager. Retain the optional companion as source.
- [x] Implement trusted SDK discovery, guided setup, user license prompts, verification, AVD creation and validated hardware settings.
- [x] Implement launch, boot checks, crash detection, matching-survivor reconnection, pause, power off, stop and explicit force stop.
- [x] Connect device controls, package library, shortcuts, keymap placement, file transfer, snapshots, diagnostics and resource measurements.
- [x] Build native code and run automated checks against local processes and fixtures.
- [x] Package installer and archives, verify installer in temporary storage and rebuild the extracted source.
- [ ] Verify a real Android first boot, native display, touch, keyboard and APK activity on a provisioned system.
- [ ] Validate backups with actual encrypted SDK guest disks and repeat recovery after emulator updates.
- [ ] Qualify a clean Windows installation, upgrades and removal using a second account.
- [ ] Validate 2 and 4 GiB hosts, low-end GPUs, long sessions and experimental AOSP products.

## Verified here

The native test runner passed configuration recovery, disk space and lock checks, raw disk export/import, the avdmanager argument fixture, ZIP path rejection, SDK prompt consent and refusal, image change detection, APK and ABI validation, input scaling, HWUI parsing, process lifecycle and acceleration fixtures, snapshot incompatibility, orphan recovery, priority hysteresis, process counters, native navigation, theme changes and local duplex pipe checks. A process fixture is a test of the controller protocol. It cannot verify a working Android guest.

## Performance

The packaged manager averaged 55.14–55.16 MiB resident and 10.07–10.08 MiB private resident in two 15-second runs. Measured startup was 484–566 ms and normalized CPU was 0.043–0.077%.

An initial 15.17-second manager-only sample on Windows x64 with 12 logical processors and about 31 GiB RAM recorded 563 ms to Shown, 54.26 MiB average total resident, 9.93 MiB private resident, 14.08 MiB private commit and 0.0515% normalized CPU. Disabling tiered compilation gave 54.56 MiB resident and was not retained. The total resident target below 50 MiB was missed. Approximately 44 MiB was shareable in this run. This does not establish how many pages were shared with another process. The measurement includes sampling overhead. The first run excluded the single-instance listener. Subsequent packaged measurements include it. See docs/verification.md in the source package.

No Android memory, FPS, resume, launch, latency or idle results are claimed.

## Blockers and partial functionality

- No Android SDK Emulator or complete compatible image was found. HTTPS connections to dl.google.com failed in the workspace. ADB bundled in other products does not provide the required SDK. No license was accepted and no third-party VM was modified. The complete live path and actual repository download remain unverified.
- Windows host reports a hypervisor. The separate SDK acceleration probe, host GPU rendering, audio, input, NAT, app permissions and graphics fallback still require real hardware trials.
- SDK-managed rendering uses a separate window. Shortcuts reuse the VM. Keymaps use focused, single-touch ADB gestures over a one-shot capture. No seamless per-app windows, live overlay, independent input driver, controller remapping, mouse look, simultaneous touches or native icon extraction.
- Eco is a process-priority controller. No claim of dynamic ballooning, custom frame pacing, lossless hibernation, live resolution scaling, automatic GPU switching beyond the SDK and startup fallback, thermal control or measured battery savings.
- No built-in ARM translation, Play services, personal account integration, public ADB, automatic host security changes, updater, APK association, host notification forwarding, disk compaction or automatic cloud sync. No host-enforced offline mode or port-forwarding UI. The emulator has independent network and clipboard preferences.
- Linux build recipes are experimental. AOSP was not compiled. No Linux, macOS or ARM64 desktop release. Package revisions resolved by sdkmanager can change. Preview binaries are unsigned.
- No independent clean-machine installation, CI runner, competitive comparison or multi-hour stability trial was run. A local test cannot replace these gates.

## Priorities

1. Provision the SDK and use Checks --live with a known test APK. Verify window input, restore and storage across two cycles.
2. Run the measurement matrix on a 4 GiB laptop. Check for memory clamping, actual acceleration and paging. Optimize the measured bottleneck.
3. Validate encrypted disk restore, interruption recovery and safe rollback. Test lifecycle and sleep on more than one graphics driver.
4. Evaluate the pinned AOSP guest on Linux, audit the resulting system and third-party notices, then qualify signed distribution.


## 0.6.0 live checks

Verified on one Ryzen 5 7600X PC with disposable Android 13 and Android 17 devices: boot with two Nano cores and sensors off, live frame rate, screen rest and wake, closing while resting, clearing the fast start save with settings and files kept. An animated page in a minimized window used 55 % (Android 13) and 123 % (Android 17) of one core, and 5 to 6 % while resting. An idle home screen showed no clear gain. Reading one process sample fell from 2 to 3 ms to 0.02 ms. 2 and 4 GiB hosts remain unverified.
