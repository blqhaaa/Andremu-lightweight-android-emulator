# Changelog

## 0.6.0 Alpha

- Move resource readings, disk measurement, save clearing, frame rate and screen rest decisions to a small Rust library with no third-party crates.
- Turn the Android screen off one minute after its window is minimized and on again when it is opened. Settings can disable this or extend it to background windows.
- Add Clear save on Instances. It frees the fast start save, up to about 4 GB per device, and keeps apps, files and named snapshots.
- Add a per-device choice to skip the fast start save.
- Create new devices without GPS and motion sensors. Rotation still works and existing devices do not change.
- Give Nano two processor cores. Existing devices keep their setting until edited.
- Suggest Android 13 on PCs with less than 12 GB of memory and show the memory Android really uses.
- Fix the FPS overlay, which could not find the front app on current Android versions, and read it with one command instead of two.

## 0.5.1 Alpha

- Fix Android 17 devices that had no touchscreen or froze with "System UI isn't responding". The SDK tool recorded their Android version as 0. Existing devices are repaired on the next start.
- Warn about host memory using the size the emulator actually needs. Android 17 uses about 4 GiB in every profile.
- Set touchscreen and keyboard lid configuration explicitly on managed phones.
- Probe Android input dispatch after boot. Home offers screen wake, direct ADB control and a safe restart without wiping app data.
- Safe boot skips preset changes and disables Vulkan in addition to bypassing snapshots and using software rendering.

## 0.5.0 Alpha

- Search commands, devices, pinned packages and recent launches with Ctrl+K.
- Pin up to eight packages on each device's Home page.
- Copy screenshots, record silent 5, 10 or 20 second MP4 clips and compose four-frame PNG contact sheets in Studio.
- Return to solid monochrome windows. Remove the separate Glass package and improve disabled button contrast.
- Include versioned SHA-256 files in Windows CI artifacts.

## 0.4.0 Alpha

Added fullscreen, the optional Android UI FPS counter, searchable app drawer, startup resume and a three-step setup screen.

## 0.3.2 Alpha

Fixed closing a session when the emulator worker exited before the launcher and enabled editing Android 13 presets on stopped devices.
