🌐 [日本語](README.md) ([README_JP.md](README_JP.md)) | **English**

# UPM Quality of Life

A lightweight, Editor-only Unity Package Manager extension (`v0.2.0`, part of Cocoa's Toolbox) that improves readability, visual recognition, sorting, and bulk workflow inside the Unity Package Manager window. Works silently in the background with zero impact on your game builds.

![UPM Quality of Life Screenshot](Documentation~/images/preview.jpg)

> **Vibe Coding Notice**: This package was created through **Vibe Coding** (AI-assisted development). Please review and use it at your own discretion. Bug reports, feedback, and pull requests are welcome!

## Features

- **Automatic Preview Icons**: Displays full-bleed square preview thumbnails for Asset Store packages (My Assets), reusing Unity's local cache first and fetching missing thumbnails asynchronously in the background (with GPU-only thumbnails and automatic corrupt disk-cache self-healing).
- **UPM Package Icons**: Supports Unity's `.icon.png`, `package.json` `"icon"` fields, local package icon assets, and built-in Unity Editor icons.
- **Multi-line Package Names**: Wraps long package names across 2–4 lines with full name, package ID, version, and publisher details on hover.
- **Customizable Icon Size & Layout**: Adjust icon size (`20px`–`96px`, presets `32 / 48 / 56 / 72px`), aspect fit (`Auto / Crop / Fit`), multi-line wrapping, and toggles live from the `Icons: 56px ▾` toolbar popover or `Edit > Preferences > Package Manager QOL` (`Tools > Cocoa's Toolbox > UPM Quality of Life`).
- **Overview 1st Image Preview**: Inserts the first high-resolution preview image from the `Images` tab directly into the `Overview` tab above the description. Click the preview image to jump straight to the `Images` tab.
- **Unity Version Check (`○ / △ / ×`)**: Displays a color-coded compatibility badge next to `Supported Unity Versions`:
  - **Green `○` (`Compatible` / `Compatible (In Range)`)**: Submitted for your current Unity `Major.Minor` stream or within the submitted range.
  - **Yellow `△` (`Forward Compat` / `Patch Below Min`)**: Meets the minimum requirement via forward compatibility, or same `Major.Minor` with a lower patch number.
  - **Red `×` (`Incompatible` / `Legacy`)**: Below the minimum required `Major.Minor`, or targets Unity 5.x or older.
- **RP Check (`BiRP / URP / HDRP`) (Incomplete)**: Disabled by default (opt-in via popover or Preferences). Detects your project's active Render Pipeline and estimates package compatibility.
- **Multi-Select Bulk Silent Import & Retry**: Select 2+ Asset Store packages to bulk-import them sequentially with **no import confirmation dialog** (`Silent Import Ready` / `Download & Silent Import All`). Persisted via `SessionState` across script compilations and Domain Reloads, supports paused/decrypting downloads, logs per-item failure reasons, and provides **Retry Failed**.
- **Download & Import Queue Viewer (`Queue (N) ▾`)**: Inspect active downloads and the bulk import queue with live progress bars, transferred size, Pause/Resume/Cancel/Cancel All, Retry Failed, preserved scroll position, and `Escape` dismissal.
- **Sort by Publisher Name**: Adds `Publisher ↑` (A–Z) and `Publisher ↓` (Z–A) to Unity's native `Sort:` dropdown and the QOL popover (products sorted A–Z within each publisher).

## How To Use

1. Once installed, simply open **Window > Package Manager** — preview icons, multi-line names, compatibility badges, and toolbar buttons (`Icons ▾` / `Queue ▾`) activate automatically.
2. **Customize Display**: Click **`Icons: 56px ▾`** in the Package Manager toolbar to change icon size, fit mode, multi-line names, checks, publisher sorting, or clear caches on the fly.
3. **Bulk Silent Import**: In `My Assets`, select 2 or more packages (`Ctrl` / `Shift` click) and click **`Silent Import Ready`** or **`Download & Silent Import All`** in the right pane.
4. **Manage Queue & Retries**: Click **`Queue (N) ▾`** to monitor progress, pause/resume/cancel downloads, or click **`Retry Failed`** for any failed items.
5. **Preferences & Cache Stats**: Open **`Tools > Cocoa's Toolbox > UPM Quality of Life`** (or `Edit > Preferences > Package Manager QOL`) to inspect live RAM/disk cache usage, manage active bulk imports, or configure all options.

## Installation

### Via VCC / ALCOM (Cocoa VPM List)

1. Open the repository page and click **Add to VCC / ALCOM** (first time only):
   - **Web Page**: `https://thecocoa101.github.io/CocoasToolbox/`
   - **VPM Repository URL**: `https://thecocoa101.github.io/CocoasToolbox/index.json`
2. In your VCC / ALCOM project, click **`+`** next to **UPM Quality of Life** (`com.thecocoa101.upm-quality-of-life`).

### Via Unity Package Manager (Git URL)

1. Open **Window > Package Manager** in Unity.
2. Click the **`+`** button in the top-left corner and select **Add package from git URL...**.
3. Enter the repository URL:
   ```text
   https://github.com/TheCocoa101/CocoasToolbox.git?path=Packages/com.thecocoa101.upm-quality-of-life
   ```
   Or pin to `v0.2.0`:
   ```text
   https://github.com/TheCocoa101/CocoasToolbox.git?path=Packages/com.thecocoa101.upm-quality-of-life#com.thecocoa101.upm-quality-of-life-v0.2.0
   ```

## Requirements

- Unity `2022.3` LTS (verified on `2022.3.22f1`)
- Unity 6 (`6000.x`) fallback reflection supported

## License

This project is licensed under the [MIT License](LICENSE.md).
