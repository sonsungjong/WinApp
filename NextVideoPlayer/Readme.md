# NextVideoPlayer

A lightweight, ad-free native Windows video player built with C++ (Win32 MVP), Direct2D, Direct3D 11, and `libmpv`.

## Features

- **Hardware-Accelerated Playback (`libmpv` / `d3d11`)**
  - Supports common video formats (`.mp4`, `.mkv`, `.avi`, `.wmv`, `.mov`, `.webm`, `.flv`, `.ts`, `.m4v`) with GPU-accelerated playback speed (`0.2x` to `16.0x`).
  - Borderless Direct2D control bar with seek scrubbing, volume slider/wheel, repeat, A-B loop, and cursor/bar auto-hide in fullscreen.
- **Subtitle Support**
  - Supports `.smi`, `.srt`, `.ass`, `.ssa`, `.vtt`, and `.sub` via drag-and-drop, context menu (`Ctrl+Shift+O`), Settings, or matching files in the same folder.
  - Built-in automatic `.smi` normalization handles legacy SAMI subtitles missing `<SAMI>` headers, leading comments/whitespace, or CP949/UTF-16 encodings without modifying the original file.
  - Sync adjustment (`±0.5s`), font scaling (`30%` to `300%`), vertical position control, and visibility toggle (`S`).
- **Playlist & Window Controls**
  - Floating Direct2D playlist window (`F3`) with search filtering, multi-selection, and synchronized fullscreen/TopMost z-order.
  - Bilingual UI switching (**Korean** / **English**) under **Settings → View → Language**.
  - Shortcuts: `Space` (Play/Pause), `Left`/`Right` (Seek), `Up`/`Down` & Mouse Wheel (Volume), `Enter`/`F11` (Fullscreen), `[` / `]` / `\` (A-B Loop), `Ctrl+O` (Open Video), `Ctrl+Shift+O` (Open Subtitle), `S` (Toggle Subtitles), `F3` (Playlist).
- **Local WebSocket / HTTP Control API**
  - Disabled by default (`ws://127.0.0.1:49152/api/v1` and built-in browser test page at `http://127.0.0.1:49152/`).
  - See [API/README.md](API/README.md) for the JSON protocol, configuration options, and PowerShell examples.

## Building & Packaging

- **IDE Build (`Release|x64`):** Building `NextVideoPlayer.vcxproj` in Visual Studio runs `setup_websocket.ps1` to verify/build `libwebsockets` and triggers `Packaging/Build-Packages.ps1` to generate Store MSIX and standalone MSI packages under `artifacts/packages/<version>/store/`.
- **One-Click Packaging:** Run `artifacts_packages.exe` or `Packaging/Build-Release.ps1` on the development PC to build, package, and verify outputs with `Packaging/Test-Packages.ps1`.
- **Metadata:** Application info displayed in **Settings → About** is maintained in `AppInfo.json` and embedded as an `RCDATA` resource at build time.

## Third-Party Components & Licenses

- `libmpv` (LGPLv2.1+ / ISC)
- `FFmpeg` (LGPLv3+ bundled in selected libmpv SDK)
- `libass` (ISC)
- `libplacebo` (LGPLv2.1+)
- `uchardet` (MPL 1.1 / LGPLv2.1+)
- [cJSON v1.7.19](https://github.com/DaveGamble/cJSON/tree/v1.7.19) (MIT, source included under `ThirdParty/cJSON`)
- `libwebsockets` (automated pinned build with SHA-256 verification; static-linked; license in `ThirdParty/libwebsockets/LICENSE.txt`)
- `NanumSquare` font (SIL Open Font License 1.1)
