# Third-party notices

FastLoad invokes the following separately distributed command-line programs. Exact immutable URLs and SHA-256 values are recorded in `vendor/manifest.json`; complete license texts are distributed in the portable package's `licenses` directory.

## yt-dlp 2026.07.04

- Project: https://github.com/yt-dlp/yt-dlp
- Binary: official `yt-dlp.exe` release asset
- Primary license: Unlicense
- Additional terms: the PyInstaller executable contains third-party components under their respective licenses. See `licenses/yt-dlp-THIRD_PARTY_LICENSES.txt`.

## FFmpeg N-125978-g95c43d7df7

- Project: https://ffmpeg.org/
- Windows build provider: https://github.com/BtbN/FFmpeg-Builds
- Build release: `autobuild-2026-08-06-13-39`
- Variant: static Windows x64 LGPL build, excluding GPL-only and nonfree components
- License: LGPL-2.1-or-later; see `licenses/FFmpeg-COPYING.LGPLv2.1.txt` and `licenses/FFmpeg-LICENSE.md`.
- Corresponding source/build scripts: https://github.com/BtbN/FFmpeg-Builds/tree/autobuild-2026-08-06-13-39 and https://github.com/FFmpeg/FFmpeg/commit/95c43d7df7

BtbN's build scripts are MIT-licensed; see `licenses/BtbN-FFmpeg-Builds-LICENSE.txt`.

## Deno 2.9.5

- Project: https://github.com/denoland/deno
- Binary: official `deno-x86_64-pc-windows-msvc.zip` release asset
- Purpose: local JavaScript challenge runtime for yt-dlp; Deno runs the bundled EJS solver with restricted permissions
- License: MIT; see `licenses/Deno-LICENSE.md`.
