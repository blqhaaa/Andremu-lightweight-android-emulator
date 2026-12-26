# Android runtime setup

ANDREMU uses the Android SDK Emulator with an x86_64 virtual phone and the SDK's paired kernel, ramdisk and system partitions. The recommended image is Android 17 (API 37.2), default variant. This avoids a Play account and provides broader API coverage than API 30. A newer guest may demand more memory. Test older releases in isolation with trusted software and check patch dates before use. The guest ZIP is separate from the Windows distribution.

## Windows

1. Install a 64-bit JDK 17+ (21 recommended). Set JAVA_HOME to the JDK folder or put its bin directory on PATH. Restart ANDREMU if you changed the environment. Setup checks for java.exe. Use `java -version` to check the release.
2. In Setup, select a trusted, writable, local SDK folder. Discovery checks ANDROID_HOME, ANDROID_SDK_ROOT and the standard Android SDK under Local App Data. Do not select a directory from an untrusted archive. SDK tools run with your Windows account.
3. Pick API 37.2, default, x86_64. Choose **Install Android SDK**, review the [Android SDK agreement](https://developer.android.com/studio/terms), and respond to each prompt. The installer reserves a free-space budget of 9 GiB on a fresh SDK drive. Leave additional space for VM disks and snapshots. Stop other SDK installers before setup.
4. Choose **Verify files** after installation. Configure and start a device. Check diagnostics if boot fails. Use the Android launcher before testing an APK with a known x86_64 build.

For preinstalled SDKs, the accepted layout is:

```text
cmdline-tools/latest/bin/avdmanager.bat
cmdline-tools/latest/bin/sdkmanager.bat
cmdline-tools/latest/lib/
emulator/emulator.exe
platform-tools/adb.exe
system-images/android-37.2/default/x86_64/
```

A complete numbered tools folder such as 19.0 also works. Installed google_apis and google_apis_playstore x86_64 variants can be selected subject to their own terms. Automatic downloads request only default images. For offline use, prepare an SDK on a connected machine using the same account and appropriate license terms. Transfer only components you are entitled to use. No network request is needed for discovery or hashing.

### Manual installation and repair

If Google is unreachable or the automatic installer fails, use the [official command-line tools](https://developer.android.com/studio#command-tools), extract the contents under the layout above and run these PowerShell commands in a new shell. Substitute your actual root.

```powershell
$env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"
$manager = "$env:ANDROID_HOME\cmdline-tools\latest\bin\sdkmanager.bat"
& $manager --list --channel=0
& $manager --install "platform-tools" "emulator" "system-images;android-37.2;default;x86_64"
& "$env:ANDROID_HOME\emulator\emulator.exe" -accel-check
```

Read license prompts in the terminal. Keep HTTPS enabled. The [sdkmanager](https://developer.android.com/tools/sdkmanager) and [avdmanager](https://developer.android.com/tools/avdmanager) interfaces are deprecated upstream. Fresh setup uses pinned tools to install cmdline-tools;latest from the stable channel. Keep existing SDK tools and the emulator up to date for decimal API levels. Recheck that both scripts are installed when upgrading. If interrupted, retry after closing other installers. If a folder is incomplete and the SDK Manager considers the component installed, repair it through Android's SDK Manager or choose a clean SDK folder. Preserve your existing AVD data. Avoid replacing a running VM's image.

### Trust and integrity

* Bootstrap downloads [Windows build 13114758](https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip) over HTTPS. The pinned SHA-256 from [Kotlin's Gradle verification metadata](https://github.com/JetBrains/kotlin/blob/master/gradle/verification-metadata.xml) is `98b565cb657b012dae6794cefc0f66ae1efb4690c699b78a614b4a6a3505b003`. Check the digest independently before changing this pin. Extraction validates paths, sizes and link attributes in a temporary directory, then moves the verified tool folder into place.
* Package downloads, repository validation, unpacking and license handling use the selected SDK Manager. The stable channel resolves current package revisions, so different installation dates may yield different binaries. Record the SDK's source.properties files with benchmark results. No emulator or image hash is pinned by ANDREMU.
* Setup records SHA-256 hashes of installed guest image and kernel files when it downloads a missing image. Verification compares against the local SDK receipt. This detects changes, including legitimate SDK upgrades. Anyone able to change the SDK can also change the receipt. Pre-existing images without a receipt are explicitly unverified.
* The app does not download the JDK, accept agreements automatically or modify host hypervisor settings. Full setup depends on access to Google's repositories and your consent.

## Linux guest engineering build

The experimental [build script](../guest/build.sh) pins Android 14 tag android-14.0.0_r43 because this [Goldfish product set](https://android.googlesource.com/device/generic/goldfish/+/refs/tags/android-14.0.0_r43/AndroidProducts.mk) includes x86_64 phone and slim targets. This historical userdebug image is for controlled testing. The normal Windows path uses the SDK's stock image. Custom guest integration and resource savings are unverified.

Use a separate x86_64 Ubuntu 22.04 build machine with 64 GiB RAM and at least 400 GB free per build tree. Install the packages in [AOSP build requirements](https://source.android.com/docs/setup/start/requirements), including Repo 2.4+, Git, Python 3 and the native build dependencies. Configure your Git identity and verify `repo version`. Place ANDREMU outside the build tree. Launch from a new empty directory on a case-sensitive filesystem.

```bash
mkdir -p "$HOME/aosp-andremu"
cd "$HOME/aosp-andremu"
JOBS=8 bash /path/to/ANDREMU/guest/build.sh lowram
sha256sum -c images-lowram.sha256
```

The lowram profile temporarily adds AOSP's own Go product defaults to the phone target. It retains the platform HALs and kernel. The stock profile provides a comparison build. The slim profile uses AOSP's separate slim target. Build each in a fresh directory. The script records the resolved source manifest, writes separate output trees, then invokes emu_img_zip per [AOSP AVD instructions](https://source.android.com/docs/setup/test/avd). Pinned sources alone do not guarantee byte-identical output. After a power loss, inspect .andremu-original.mk and the local product diff before continuing.

Before any distribution, test the AOSP build on Linux with the lunch target and OUT_DIR used in the script. Start `emulator -no-snapshot` in the build environment. With only this test device attached, check `adb shell getprop sys.boot_completed`, `adb shell getprop ro.config.low_ram`, `adb shell getprop ro.product.cpu.abilist`, and `adb shell dumpsys meminfo`. Check graphics, input, package installation, WebView and accessibility on each profile. Publish no image without reviewing licenses, security patches and compatibility. ANDREMU does not import arbitrary AOSP ZIPs.
