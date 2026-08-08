# Changelog

## 1.1.0-rc3 - 2026-08-07

- Fixed queue mouse-wheel scrolling while preserving recycling virtualization and added an always-visible scrollbar.
- Added a localized destination-path row that shows the target folder while downloading and the verified full file path after completion.
- Added the portable root layout with `FastLoad - Çalıştır`, `İndirilen Videolar`, a shareable ZIP, and development sources under `developers`.

## 1.1.0-rc2 - 2026-08-07

- Reworked queue-card hierarchy so the active transfer, status, percentage, speed, remaining time, transferred/total size, output mode, and selected quality are visible at a glance.
- Preserved metadata estimates through download startup and propagated exact/estimated progress certainty into localized presentation text.
- Replaced the layout-changing settings expander with a closed-by-default anchored flyout.
- Fixed partially themed native controls with semantic Light/Dark templates and synchronized framework theme behavior.
- Clarified the URL → output type → quality → Add & download workflow, empty state, success/error feedback, and global footer metrics.
- Preserved recycling virtualization and the existing downloader/scheduler architecture; expanded deterministic coverage to 101 cases.
- Preserved exact/estimated certainty through stream aggregation, persistence, and global progress; reset retry telemetry safely; tightened final-extension and output-path validation.
- Removed private-path-bearing PDB symbols from portable packages and derived release versioning from the central build properties.

## 1.1.0-rc1 - 2026-08-07

- Fixed suppressed live progress by enabling yt-dlp progress explicitly and replacing the mismatched tab protocol with marker-prefixed JSON frames.
- Added typed metadata previews, actual available video heights, exact-height MP4 selection, and audio-only MP3 output with Best/320/256/192/128 Kbit/s presets.
- Added combined multi-stream progress, verified final-path handling, English/Turkish localization, bounded thumbnails, and a redesigned accessible native WPF queue.
- Added persisted preference migration, LocalAppData runtime bootstrap/update recovery, and expanded deterministic coverage beyond the previous 61 tests.
- Added an isolated versioned release pipeline with TRX enforcement, single-file versus multi-file launch measurements, stronger smoke gates, and complete checksums/reports while preserving the 1.0 release.
- Added pinned Deno 2.9.5 for yt-dlp's required JavaScript challenge runtime and validated real live MP4, 192 Kbit/s MP3, deduplication, concurrency, pause/resume, and cancellation against Blender open movies.

## 1.0.0 - 2026-08-07

- Added the single-screen FastLoad WPF download queue.
- Added safe yt-dlp/FFmpeg process integration, structured progress, cancellation, retries, and continuation.
- Added persistent queue recovery and byte-weighted global progress.
- Added a reproducible self-contained Windows x64 portable release pipeline with pinned, hashed tools and third-party notices.
