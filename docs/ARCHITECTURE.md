# Architecture

The WPF project deliberately uses .NET 10's built-in `Application.ThemeMode` integration so
framework-owned controls switch with FastLoad's semantic Light/Dark tokens. The SDK still labels
this API with `WPF0001`; that diagnostic is suppressed only in `FastLoad.App.csproj`, with no
analyzer suppression in Core or Infrastructure.

FastLoad uses three projects with one-way dependencies:

```text
FastLoad.App (WPF/MVVM)
        |         \
        v          v
FastLoad.Core <- FastLoad.Infrastructure
```

`FastLoad.Core` owns queue records, state rules, URL and filename policies, quality selection, retry classification, and progress math. It has no WPF or process dependency. `FastLoad.Infrastructure` owns JSON persistence and direct child-process execution behind replaceable abstractions. `FastLoad.App` owns the single WPF window, bindings, commands, scheduling, and UI-rate coalescing.

URLs are normalized and restricted before queue insertion. Playlist links are expanded only after the inline current-video/entire-playlist choice. A bounded scheduler takes eligible items in queue order. Each active item owns its cancellation token and child process. Pause stops only that owned process tree and preserves partial files; Resume restarts yt-dlp with continuation. Pause is disabled during finalization, and cancellation waits for a safe boundary there. Transient failures receive bounded exponential backoff with jitter. yt-dlp and FFmpeg receive every argument through `ProcessStartInfo.ArgumentList`; no shell interprets a URL.

Metadata retrieval produces typed title, channel, duration, HTTPS thumbnail, source-format, stream-size, and available-height data before scheduling. yt-dlp emits marker-prefixed JSON progress/post-process/final frames on explicitly enabled newline progress output. Both stdout and stderr are drained asynchronously and source-tagged. The infrastructure parser tolerates missing/additional fields and feeds a core stream aggregator seeded from the selected plan. Aggregation is by stream/format ID, represents exact versus estimated totals, resets for retry/resume, and cannot report 100% until all expected transfers are complete. WPF receives coalesced snapshots at 8 Hz rather than interpreting process text.

The persisted queue is JSON under `%LocalAppData%\FastLoad`. Saves use a temporary file, preserve a backup, and atomically replace the live state. Startup validates input defensively, quarantines corrupt state, reconciles completed paths, and normalizes interrupted active states to resumable work. Process IDs, cookies, and credentials are never persisted.

Stable persisted output identifiers distinguish MP4 video from MP3 audio. Best-available MP4 has no resolution ceiling and prefers streams deliverable in MP4 without a lossy transcode. Exact video heights come only from current MP4-compatible plans with compatible audio and never upscale or silently fall back. MP3 selection downloads audio only, maps Best/320/256/192/128 to explicit FFmpeg extraction settings, and embeds metadata.

The initial portable payload—yt-dlp, FFmpeg/FFprobe, and the required Deno JavaScript runtime—is pinned and hash-verified. Runtime bootstrap extracts to `%LocalAppData%\FastLoad\runtime\<version>` through a locked temporary directory and atomic promotion. The background yt-dlp updater uses the official release/checksum mechanism, stages and smoke-tests a candidate, switches atomically, and retains the previous known-good version; it never modifies `FastLoad.exe`.

The WPF layer is split into header/settings, intake/preview, virtualized queue cards, empty state, and global status. Semantic resource dictionaries provide light/dark/high-contrast colors, focus, typography, spacing, and reduced-motion-aware transitions. A bounded HTTPS thumbnail service decodes at display size, freezes images, and uses memory plus LocalAppData disk LRUs. English and Turkish resource services switch at runtime while protocol parsing remains invariant.
