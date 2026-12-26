# Native player

Fullscreen changes only the verified Windows player frame. The SDK keeps control of the guest surface and aspect ratio. Press F11 while the player has focus or use the manager control again to restore the previous style and placement. If another program already owns F11, fullscreen is unavailable. Some SDK builds constrain resizing. This is borderless window mode.

The optional UI FPS overlay is off by default. While the player is focused it queries the Android foreground package and its HWUI gfxinfo framestats, with at least 2.25 seconds between reads. It counts intervals between unflagged FrameCompleted timestamps in the newest window, over at most the last second of fresh frame data. A sample requires three frames and 100 ms of history. Initial, idle, stale and unsupported samples show N/A. These are Android UI completions. Vulkan, OpenGL games, video playback and host presentation may use different paths. Disable the overlay during benchmarks to avoid ADB overhead.

The automatic tests cover parsing and stale samples. For on-device acceptance, open a scrolling Android Settings list, toggle the overlay, move focus away and back and confirm the display hides and resumes. Toggle fullscreen twice, repeat with F11 and compare the restored window bounds and input mapping.
