# Android execution and recovery

ANDREMU uses the Android SDK Emulator's QEMU engine, guest drivers, native player window, audio stack, NAT and snapshot implementation. Android Studio is unnecessary. Use the Windows x64 SDK tools and compatible x86_64 image described in [Setup](setup.md).

## Start a session

1. Open Setup, select the SDK and create an instance. Check diagnostics for the emulator's own acceleration report.
2. On Home choose **Cold boot** for the first run. Allow extra time for Android to initialize the writable partition. An SDK prompt may need attention in its own window.
3. When Android reports boot completion, use the native player for touch, mouse, keyboard and window resizing. The manager sends additional commands to the selected serial. The only image captures are explicit screenshot and keymap requests.
4. Save work before closing. **Stop** requests a normal emulator window close so the SDK can save Quick Boot state. Without a usable window the fallback is the matched console's exit command. **Power off** asks the running guest to shut down through Android init. **Force stop** can corrupt storage and is a last resort.

| Start option | Behavior |
| --- | --- |
| Start | Reconnect a verified survivor, otherwise allow the SDK to load a compatible Quick Boot state. The SDK may cold boot instead. |
| Cold boot | Ignore Quick Boot on startup. Keep the data partition and allow the SDK to save state on exit. |
| Safe boot | Disable Quick Boot loading and saving, use software graphics and mute audio. This is a host compatibility mode. Android third-party apps remain installed and enabled. |

**Clear save** on Instances removes only the Quick Boot state of a stopped device. Android then starts normally with its apps, files and named snapshots. ANDREMU flushes Android's files to the virtual disk before it closes a device. Turn off **Fast start** when editing a device to stop saving this state.

An emulator window left minimized for one minute has its Android screen turned off. ANDREMU turns it on when the window opens, before guest commands and before closing. This helps when an app keeps drawing. An idle home screen gains little.

The default CPU policy requires acceleration. If the acceleration probe fails, check VT-x or AMD-V/SVM in firmware, Windows Hypervisor Platform and any pending reboot. ANDREMU never changes those settings. Explicit software CPU mode sets the documented opt-in only in the child process. Android classifies that path as unsupported and slow. The SDK can reject it. Software graphics is a separate choice. A nonzero startup exit with an apparent renderer failure prompts one automatic retry using Safe boot.

Treat memory values as guest requests. Android documents 1536–8192 MB for the command-line RAM override. Smaller requests are written only in the AVD configuration. The emulator may raise or reject them. In local tests API 37 guests started with 4096 MB and API 35 guests with 2560 MB. This floor depends on the target line in the AVD's .ini file, which ANDREMU corrects because avdmanager writes android-0 for minor API levels. Check the actual guest with adb shell and /proc/meminfo. The guest's MemTotal excludes reserved regions and differs from the host working set.

## Control and isolation

- Session coordinates one instance. It serializes guest commands with lifecycle changes. StartAsync waits for the selected console to return its expected AVD name, then checks the exact sys.boot_completed value over ADB. A visible window alone cannot complete startup. The readiness limit is four minutes with acceleration and twelve minutes in software CPU mode. Cancellation or timeout leaves any surviving guest available for inspection and explicit shutdown.
- The manager reserves an even console port and adjacent ADB port from 5554–5585. It checks loopback availability and keeps an exclusive file lease for each instance and port. The emulator must still bind the ports itself. Another process can win that race. A conflicting console name fails startup.
- SDK tools receive explicit paths and individual arguments. ADB calls include the selected emulator serial. Inherited ADB server routing overrides are cleared so SDK defaults use localhost. ANDREMU does not switch ADB to network mode, configure forwarding, disable console authentication or kill the shared ADB server. Other local tools may use that same server. Use a trusted SDK and local Windows account.
- Camera and host audio input are disabled in managed device settings. Review the SDK player's own **Extended controls → Settings** before handling sensitive text, since its clipboard preference can persist separately. Guest NAT can access the network. The VM is unsuitable as an isolation boundary for hostile code.
- Runtime messages are limited to 200 lines of 1,200 characters in memory. Treat console logs as private. Command output is capped at 4 MiB and a requested PNG at 48 MiB. Short guest commands time out after 30 seconds, file transfers and package installs after five minutes. Cancelling an ADB client does not guarantee a transaction already accepted by Android was rolled back.
- On Windows the monitor follows a matching SDK QEMU child when available. It verifies the parent PID, executable directory and process start time. If the SDK hides its worker, host telemetry may cover only the launcher. The configured graphics choice does not identify a driver chosen internally by auto mode.

## Recovery

Quick Boot can reattach after the manager exits unexpectedly. A small record next to the AVD descriptor contains the last ready process ID, creation time, port and graphics choice. Reconnection requires a matching live process from the selected SDK, loopback console listener ownership, a matching AVD name and a ready or paused guest. A stale PID alone cannot authorize control. If an SDK build reports a different worker, or the manager exited before writing the record, close the previous emulator window yourself. Avoid deleting locks on a live instance. Process crashes release ANDREMU's locks automatically.

Named snapshots include app data. Restore replaces later changes. Back up the stopped device separately. Names are restricted to 1–64 ASCII letters, digits, underscores and dashes, with no leading dash. Quick Boot's default_boot name and Windows device names are reserved. ANDREMU refuses to overwrite a known save. Saving writes a pending marker, requests the SDK snapshot, checks the resulting inventory and records a fingerprint of hardware settings, selected graphics, CPU mode and SDK package metadata. Restoring a known interrupted or incompatible save is blocked. Deleting a snapshot requires the emulator's confirmation and a refreshed inventory. The SDK handles actual disk and RAM format validation. Native snapshots without an ANDREMU marker rely on the SDK's own checks. A fingerprint is neither a backup nor a checksum of the entire virtual disk.

## Verification

Run the Checks project from the repository root. RuntimeTests launches temporary copies of the test executable in a private fixture directory. They exercise argument handling, failure paths, graphics retry, locks, serial binding, snapshots, shutdown and live-process recovery. They never boot Android.

For a real-device acceptance run on a prepared host, follow these steps.

1. Record OS, CPU, GPU and driver, free memory, SDK versions, image ID, selected profile and acceleration report. Create a disposable device. Save the actual serial displayed on Home.
2. Cold boot and compare ANDREMU's readiness with the following PowerShell checks. Replace the paths and serial with observed values.

~~~powershell
$adb = Join-Path $env:ANDROID_HOME 'platform-tools\adb.exe'
$serial = 'emulator-5554'
& $adb -s $serial emu avd name
& $adb -s $serial shell getprop sys.boot_completed
& $adb -s $serial shell getprop ro.product.cpu.abilist
& $adb -s $serial shell cat /proc/meminfo
~~~

3. Confirm the console name matches the instance ID and the boot property is 1. Check touch, typing, wheel, rotation, resizing and navigation. Install a trusted compatible test APK and verify a visible in-app action. Compare the package identifier with the Apps list.
4. Save a named snapshot after changing a test setting. Change the setting again. Restore the snapshot, check the older value and delete that snapshot. Pause and resume. Stop, then Start and confirm persistent app data. Repeat with Power off and Cold boot.
5. On a disposable instance, test recovery by closing only the manager process unexpectedly while leaving the player open. Reopen ANDREMU and choose Start. Confirm there is one player, the PID is unchanged and the expected device responds. Stop it and verify disk operations become available.
6. If sufficient RAM is available, start two instances and confirm navigation and shutdown affect only the targeted instance. Record observed timings and failures. A Quick Boot attempt alone does not prove a snapshot loaded. Check the emulator's log.

## Upstream references

- [Emulator command-line options](https://developer.android.com/studio/run/emulator-commandline)
- [Acceleration and software graphics](https://developer.android.com/studio/run/emulator-acceleration)
- [Console protocol and snapshot operations](https://developer.android.com/studio/run/emulator-console)
- [Android Debug Bridge](https://developer.android.com/tools/adb)
- [Windows TCP listener ownership](https://learn.microsoft.com/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedtcptable)
