# Screencast Keys

Show keyboard shortcuts, mouse clicks, and wheel input in the Unity Editor while recording or presenting.

**[Add to VCC / ALCOM](https://n1ades.github.io/vpm-listing/)** · **[Download Release](https://github.com/N1ades/Screencast-Keys/releases/latest)** · Unity 2022.3 LTS

![Unity Scene View showing Ctrl + Shift + K, a held right mouse button with Shift + W, and two wheel-up events grouped as x2](docs/unity-scene-view.jpg)

## Install

### VRChat Creator Companion (VCC) / ALCOM

1. Open the **[Nyades VPM Listing](https://n1ades.github.io/vpm-listing/)** and click **Add to VCC**, or add `https://n1ades.github.io/vpm-listing/index.json` manually in **Settings → Packages → Add Repository**.
2. Add **Screencast Keys** (`dev.nyades.screencast-keys`) to your project.
3. Enable the overlay with **Tools → Nyades → Screencast Keys**.

### Unity Package (`.unitypackage`)

1. Download `ScreencastKeys-v*.unitypackage` from [Releases](https://github.com/N1ades/Screencast-Keys/releases/latest).
2. In Unity, choose **Assets → Import Package → Custom Package** and select the downloaded file.
3. Enable the overlay with **Tools → Nyades → Screencast Keys**.

## Features

- Displays keyboard shortcuts, mouse clicks, held right-mouse combos, and scroll wheel events grouped as `x2`, `x3`, and so on.
- OS-appropriate modifier labels: `Win` / `Alt` on Windows, `Cmd` / `Option` on macOS, `Super` / `Alt` on Linux.
- Supports JIS and international keyboard symbol keys without interfering with IME input.
- Editor-only (`Nyades.ScreencastKeys.Editor.asmdef`) — adds zero runtime overhead or avatar build impact.

[Google Material Symbols attribution and Apache 2.0 license](Assets/Nyades/Screencast%20Keys/Editor/Material%20Symbols/NOTICE.txt)
