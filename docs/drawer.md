# Android app drawer

Start the device and open the drawer. It asks the current Android user’s package manager
for activities advertising both MAIN and LAUNCHER. One entry appears per package, including
system apps. Type part of a package ID and press Enter to launch the first match.
Escape closes the drawer. The native app launch path remains responsible for confirming
the Android launch result.

The Android drawer button appears when the guest resolves the ALL_APPS intent. The
launcher decides how to present it. Some images do not provide this handler.

The desktop grid uses package IDs and attempts to show real legacy launcher PNGs from
the first 64 packages. The guest reads its own base APK with unzip. Only a bounded
base64-encoded PNG crosses ADB. Images stay in memory while the window is open.
Closing the drawer cancels further reads. This is a filename-based fallback, so an
icon can differ from an adaptive or activity-specific icon. Missing tools, unreadable
APKs, alternate filenames, split-only assets, vectors and WebP-only packages leave the
entry text-only. Use Android’s own launcher for its complete rendering and local labels.
