# ANDREMU

**Windows x64 · 0.6.0 Alpha · MIT**

Run Android virtual devices, launch apps and capture reproducible bug reports from one Windows desktop manager. ANDREMU uses the Android SDK Emulator and ADB. The native app uses WinForms and requires no browser engine.

[Install](#install) · [Build from source](#build-and-test) · [Release notes](CHANGELOG.md) · [Security](SECURITY.md)

![ANDREMU Studio on Windows before a device is configured](docs/studio.png)

## If the Android home screen stops responding

On Home, try Wake screen, then Direct control. Click the preview to tap, drag to swipe, and use Refresh to see changes. This view uses screenshots and ADB, so it is slower than the normal window. If the preview responds but the emulator window stays frozen, the guest can still process input. If both fail, save what you can and choose Restart in Safe boot. This skips Quick Boot and preset changes without wiping data. A locked device still requires its usual unlock. Report the exact Player → Check input result with any bug report.

## Try these first

- Press **Ctrl+K**. Search for a command, device or recent app. Use the arrow keys and Enter to run it, or Esc to dismiss.
- Open **Apps → Refresh list**, select a package and choose **Pin to Home**. Each instance has eight slots. Launching a pinned app can start the device.
- In **Studio**, copy a screenshot, save a PNG, record a silent MP4 or make a four-frame contact sheet. Recording begins when you confirm the file location. Keep orientation fixed. Support depends on the guest encoder.
- In **Player**, open the searchable app drawer, switch to fullscreen or enable the Android UI FPS overlay. F11 leaves fullscreen. Games using other rendering paths can show N/A. See [player details](docs/player.md) and [app drawer](docs/drawer.md).
- Enable **Instant resume** in Settings to reconnect or Quick Boot the selected device on normal startup. Missing or invalid saves can require a cold boot.

For Android 13 choose **API 33** in Setup. Select the One UI 5-inspired preset or Minimal while creating the device. To change it later, stop the device and choose Instances → Edit → Android 13 interface. These presets adjust Android settings. Samsung firmware, apps and launcher are excluded.

**Alpha.** Fresh setup targets Android 17 (API 37.2). API 37.0 is also selectable. Existing devices retain their images. Use current command-line tools and emulator builds for minor API versions. The manager, tests and installer can be built locally. Real Android boot, app compatibility, low-end hardware performance and restore from production disks still need hardware verification. Use disposable devices and trusted apps for evaluation.

## Install

1. Use Windows 10 or 11 x64 with the [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0). The portable ZIP and setup use the same shared runtime.
2. Compare the release SHA-256 with a trusted copy. Run the per-user setup or extract the entire portable ZIP and open **Andremu.exe**. The build is unsigned. No Android components are bundled.
3. Install a 64-bit JDK 17+ (21 recommended). On **Setup**, choose a trusted writable SDK folder, apply the path and select a default x86_64 image. Use **Install Android SDK**, review the terms and select **Verify files**. A complete existing SDK works offline. See [SDK setup](docs/setup.md).
4. In **Diagnostics**, check acceleration. Enable Intel VT-x or AMD-V/SVM in firmware and Windows Hypervisor Platform in Windows Features if needed. Reboot after changing settings. ANDREMU makes no system changes here.
5. Choose **Configure device** and **Create and start**. Android opens in its own resizable emulator window. Wait for Android to report completion before installing an APK. **Stop** closes the emulator normally. Save work before restoring a snapshot or powering off.

The target is a 4 GiB dual-core PC. This is a design goal, not a verified minimum. For initial evaluation use 8 GiB or more, four logical processors, an SSD with at least 16 GiB free, a current graphics driver and hardware virtualization. Setup checks for up to 9 GiB free for missing packages. Virtual disks, downloads and snapshots need additional space. Two GiB hosts are experimental and may lack enough free memory even to boot.

## Operating the manager

| Task | Where to go |
| --- | --- |
| Start, cold boot, safe boot, pause, power off or stop | Home |
| Create, rename, configure, clone, import, export, measure disk usage or delete | Instances |
| Install a signed APK or related split APKs | Home or Apps. Drop the files together for a single package. |
| Launch, inspect, clear or uninstall | Apps, then Refresh list. Permissions opens Android's own settings. |
| Create desktop or Start menu shortcuts | Apps. The shortcut starts or resumes its existing device and minimizes the manager on success. |
| Mouse and keyboard | Use the live emulator. Player adds navigation, volume, rotation, screenshot, file transfer and key mapping. |
| Free the fast start save | Instances, then Clear save on a stopped device. Apps, files and named snapshots stay. |
| Restore a checkpoint | Snapshots, then Refresh list on a running device. Restoring discards newer state. |
| Sample CPU, resident memory and process I/O | Performance. Android framework frame timings are under Apps. |
| Change theme, scale, spacing, Eco scheduling or screen rest | Settings |
| Inspect logs and export a minimal host report | Diagnostics |

App-specific keymaps use a single captured frame for placement. Refresh after rotation. Input is sent through ADB while the mapping pad is focused. Direct mouse and keyboard interaction stays in the emulator. No continuous screen capture runs.

Only install software you trust. The default image is AOSP without Google Play services. Java/Kotlin apps and matching native ABIs are the intended targets. ARM-only apps, integrity-restricted apps, proprietary services, Vulkan games and hardware-specific features may fail. There is no bundled translator or compatibility bypass.

## Performance choices

| Profile | Guest request | vCPUs | Display |
| --- | ---: | ---: | --- |
| Nano | 768 MiB | 2 | 540 × 960 |
| Lite | 1,536 MiB | 2 | 720 × 1,280 |
| Balanced | 2,048 MiB | 2 | 900 × 1,600 |
| Turbo | 4,096 MiB | 4 | 1,080 × 1,920 |
| Custom | 512–8,192 MiB | 1–8 | 320–3,840 per dimension |

Start with Lite on 4 GiB hosts and pick an older Android version. The SDK raises lower RAM values. Android 17 gets about 4 GiB in every profile, Android 13 needs less. Setup suggests Android 13 on PCs with under 12 GB. The configured disk size applies at creation. Use **auto** graphics first, **host** to explicitly request hardware rendering and **software** for compatibility. Eco scheduling lowers emulator CPU priority on request, on battery by default or under memory pressure. It cannot change Android's RAM allocation at runtime.

ANDREMU turns the Android screen off one minute after you minimize the emulator and on again when you open it. Games and automation that need the screen pause meanwhile. Change this under **Settings → Turn off unused Android screens**. New devices start without GPS and motion sensors except the one used for rotation. Change this under **Instances → Edit**.

## Data and recovery

Data lives in `%LOCALAPPDATA%\Andremu` even with the portable build. The SDK is separate. Uninstall through Windows Installed apps. Uninstall preserves devices, settings and the SDK. No cloud account or service is required by the manager.

- If Android will not start, verify the selected SDK and Java, inspect Diagnostics and try Cold boot. Safe boot skips snapshots, uses software rendering and disables audio. It preserves user data.
- If the manager crashes, reopen and choose Start to try reconnecting. Never remove lock files while a guest might be running. Preserve unregistered device folders for recovery.
- Export only a stopped, previously booted device. The archive includes raw data, encryption key and SD card files when present. It excludes RAM snapshots and shared images. Keep archives private. Flattening overlays requires the SDK's qemu-img.exe and sufficient temporary disk space. Only import archives you trust. Validate restored data before deleting the original.
- For a failed install, check ABI, required API, available storage, APK signatures and whether all splits are present. The Android package manager makes the final decision.
- See [runtime behavior](docs/runtime.md) in source, or runtime.md in the portable folder.

## Build and test

Use the .NET 8.0.424 SDK on Windows x64, PowerShell 7 and [Rust](https://rustup.rs) with the Visual Studio C++ build tools. The build compiles `rust/` into `andremu_core.dll`, which reads usage, measures and clears disk saves, calculates frame rate and decides when a screen rests. The native projects have no third-party NuGet packages and the Rust code has no third-party crates. Run from the source root.

```powershell
dotnet run --project Native
dotnet run --project Checks -c Release
./scripts/Release.ps1 -Measure
```

The release script builds Debug and Release, runs tests, checks setup extraction and rollback, and produces a Windows installer, portable ZIP, source ZIP and a versioned SHA-256 file under release. The optional switch records a 15-second manager sample. Source builds keep the original Electron distribution in dist untouched.

For a real guest test supply an installed SDK, trusted APK and exact package identifier. Use a disposable test account. The test removes its own device after shutdown and retains local measurements and screenshots.

```powershell
dotnet run --project Checks -c Release -- --live "C:\Android\Sdk" "C:\Tests\Example.apk" org.example.app "system-images;android-37.2;default;x86_64" 2
```

To test screen rest, frame rate and save clearing on a throwaway device, use `--core "<SDK>" "<image>" off`.

Launch a known installed app from the command line with `Andremu.exe --launch <instance-ID> <package>`. The ID is the file stem of the device manifest under the data folder's avd directory. Use the shortcut buttons to avoid manual ID entry.

The optional local Electron companion uses the existing package lock. Run `npm ci` and `npm start` from source only if you want this second UI. It builds the native backend and requests a same-user pipe for the current launch. This preview retains the older Electron toolchain for development only. No Electron runtime is included in the native release.

For verification scope see [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md). See [CONTRIBUTING.md](CONTRIBUTING.md) and [THIRD_PARTY.md](THIRD_PARTY.md) before contributing or distributing a build.
