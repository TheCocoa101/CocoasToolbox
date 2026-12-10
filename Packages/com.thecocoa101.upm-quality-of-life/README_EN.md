🌐 [日本語](README.md) ([README_JP.md](README_JP.md)) | **English**

# UPM Quality of Life

A lightweight, Editor-only Unity Package Manager extension (`v0.1.1`, part of Cocoa's Toolbox) that improves readability, visual recognition, sorting, and bulk workflow inside the Unity Package Manager window. Works silently in the background with zero impact on your game builds.

![UPM Quality of Life Screenshot](Documentation~/images/preview.jpg)

> **Vibe Coding Notice**: This package was created through **Vibe Coding** (AI-assisted development). Please review and use it at your own discretion. Bug reports, feedback, and pull requests are welcome!

## Features

- **Automatic Preview Icons**: Displays full-bleed square preview thumbnails for Asset Store packages (My Assets), reusing Unity's local cache first and fetching missing thumbnails asynchronously in the background.
- **UPM Package Icons**: Supports Unity's `.icon.png`, `package.json` `"icon"` fields, local package icon assets, and built-in Unity Editor icons so you can recognize packages at a glance without relying only on names.
- **Multi-line Package Names**: Wraps long package names across 2–4 lines for improved readability, with full name, package ID, version, and publisher details on hover.
- **Customizable Icon Size & Layout**: Adjust icon size (`20px`–`96px`, presets `32 / 48 / 56 / 72px`), aspect fit (`Auto / Crop / Fit`), multi-line wrapping, and toggles live from the `Icons: 56px ▾` toolbar popover or `Edit > Preferences > Package Manager QOL` (`Tools > Cocoa's Toolbox > UPM Quality of Life`).
- **Overview 1st Image Preview**: Inserts the first high-resolution preview image from the `Images` tab directly into the `Overview` tab above the description. Click the preview image to jump straight to the `Images` tab.
- **Unity Version Check (`○ / △ / ×`)**: Displays a color-coded compatibility badge next to `Supported Unity Versions` comparing the package against your current project's Unity version (hover for all submitted versions):
  - **Green `○` (`Compatible` / `Compatible (In Range)`)**: Submitted for your current Unity `Major.Minor` stream, or your project version falls within the submitted version range.
  - **Yellow `△` (`Forward Compat` / `Patch Below Min`)**: Meets the minimum requirement via forward compatibility (older submission), or same `Major.Minor` with a lower patch number.
  - **Red `×` (`Incompatible` / `Legacy`)**: Project Unity version is below the minimum required `Major.Minor`, or the package targets legacy Unity 5.x or older.
- **RP Check (`BiRP / URP / HDRP`) (Incomplete)**: Disabled by default (opt-in via the toolbar popover or Preferences). Detects your project's active Render Pipeline (`BiRP`, `URP`, or `HDRP`) and checks package metadata/descriptions for pipeline compatibility.
- **Multi-Select Bulk Silent Import**: Select 2 or more Asset Store packages to bulk-import them sequentially with **no import confirmation dialog** (`Silent Import Ready` for downloaded packages, or `Download & Silent Import All` to download missing packages first). Persisted via `SessionState`, so queued imports resume automatically across script compilations and Domain Reloads.
- **Download & Import Queue Viewer**: Adds a `Queue (N) ▾` button to the Package Manager toolbar showing all active Asset Store downloads (started via multi-select, single download, or bulk import) with live progress bars, transferred size, Pause/Resume/Cancel controls, and the Bulk Silent Import queue.
- **Sort by Publisher Name (Products Alphabetical)**: Adds `Publisher ↑` (A–Z) and `Publisher ↓` (Z–A) to Unity's native `Sort:` dropdown and the QOL popover. Products within each publisher are sorted alphabetically (A–Z), with right-aligned publisher labels on each row and a local publisher cache.
- **Lightweight & Optimized**:
  - Editor-only assembly (`com.thecocoa101.upm-quality-of-life.Editor.asmdef` + `#if UNITY_EDITOR` guards) — completely excluded from player builds.
  - Bounded LRU memory cache + `Library/PackageManagerQOLCache` disk cache with automatic thumbnail downsampling.
  - Event-driven updates on virtualized `ListView` bindings and Package Manager events.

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
   Or pin to `v0.1.1`:
   ```text
   https://github.com/TheCocoa101/CocoasToolbox.git?path=Packages/com.thecocoa101.upm-quality-of-life#com.thecocoa101.upm-quality-of-life-v0.1.1
   ```

## Requirements

- Unity `2022.3` LTS (verified on `2022.3.22f1`)
- Unity 6 (`6000.x`) fallback reflection supported

## License

This project is licensed under the [MIT License](LICENSE.md).
