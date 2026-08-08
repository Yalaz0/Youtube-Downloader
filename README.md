# Youtube-Downloader

FastLoad is a single-screen Windows download queue for YouTube media that you own or are authorized to save. It resolves previews, manages several transfers, and bundles yt-dlp, FFmpeg, and Deno to deliver practical high-quality MP4 video or MP3 audio without requiring Python, .NET, or media tools on the destination computer.

> Download only content you own or are authorized to save.

## Use the portable release

FastLoad supports 64-bit Windows 10 and Windows 11. Extract the complete `FastLoad-v1.1.0-rc3-win-x64-portable.zip` and run `FastLoad.exe`; keep any supporting files in the extracted folder. Unsigned builds may show a Windows SmartScreen warning.

The owner-facing distribution root keeps `FastLoad - Çalıştır`, `İndirilen Videolar`, and the shareable ZIP side by side. A fresh portable launch from `FastLoad - Çalıştır` defaults downloads to the sibling `İndirilen Videolar` folder. Existing saved folder preferences remain respected.

Paste one supported YouTube URL per line. A single link resolves into a preview after a short pause; **Paste** resolves immediately. Choose the output folder and **Add & Download**, or use Add Only from settings. Ctrl+Enter adds and starts. Duplicate media IDs are ignored, and a playlist link presents an inline choice between the current video and the entire playlist.

For MP4, **Best available** selects the highest practical MP4-compatible source without a needless lossy transcode. The quality menu contains only heights actually advertised by that video. Choosing a height requests that exact source and never upscales or silently falls back if it disappears. Video and audio streams may download separately, after which FFmpeg stream-copies them into the final MP4 when compatible.

For MP3, FastLoad downloads only the best audio stream and converts it with FFmpeg. Choose Best, 320, 256, 192, or 128 Kbit/s. A high MP3 bitrate cannot restore quality absent from YouTube's already lossy source.

Each queue card shows its thumbnail, title, selected output, size when known, combined transfer percentage, speed, ETA, and phase. Stopping an active item preserves yt-dlp partial files; resuming uses continuation. Queue state survives restart, and interrupted transfers return in a safe resumable state. Existing unrelated files are never overwritten. Use Open or Show in Folder only after FastLoad has verified the final path within the chosen output directory.

Theme follows Windows by default and can be set to light or dark. English and Turkish can be switched at runtime. The interface supports keyboard navigation, visible focus, high contrast, reduced motion, display scaling, and a virtualized large queue.

## Storage and privacy

Downloads go to the folder shown in the header; the user's Videos folder is the default. Queue state, preferences, logs, versioned runtime tools, and a bounded thumbnail cache are under `%LocalAppData%\FastLoad`. Runtime extraction and yt-dlp updates are staged, hash-verified, atomically promoted, and recoverable; an update failure retains the known-good version.

FastLoad accepts supported `youtube.com` and `youtu.be` HTTPS links only. It does not collect analytics, credentials, or browser cookies and does not bypass DRM, paywalls, authentication, age gates, geographic restrictions, or other access controls. Private, deleted, unavailable, or unauthorized content fails with a friendly local error. Extractor compatibility can still change when YouTube changes.

## Build from source

The reproducible build requires Windows x64 and .NET SDK 10.0.302. The clean release convention uses `%LocalAppData%\FastLoadBuild`:

```powershell
Set-Location "$env:LOCALAPPDATA\FastLoadBuild"
.\scripts\Build-Release.ps1 -MetadataSmokeUrl <authorized-https-youtube-url>
```

The release-candidate run verifies at least 102 deterministic tests with no failures or skips. The script also verifies pinned assets, audits dependencies, compares self-contained single-file and multi-file startup, removes private-path-bearing PDB symbols, smoke-tests the selected package and a fresh ZIP extraction, and writes `artifacts/release-v1.1.0-rc3` with notices, evidence, and SHA-256 sums. It never removes prior versioned releases.

To refresh a production dependency, first verify an immutable official release, checksum, license, and redistribution terms, then update the manifest/notices and run:

```powershell
.\scripts\Fetch-Dependencies.ps1 -Force
.\scripts\Build-Release.ps1 -MetadataSmokeUrl <authorized-https-youtube-url>
```

See [architecture](docs/ARCHITECTURE.md), [execution plan](docs/EXEC_PLAN.md), [release procedure](docs/RELEASE.md), and [performance record](docs/PERFORMANCE.md).
