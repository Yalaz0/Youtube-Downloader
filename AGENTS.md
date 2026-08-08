# FastLoad — Codex Project Instructions

## Primary mission

Build and ship **FastLoad**, a polished, high-performance, single-screen Windows desktop application for downloading user-authorized YouTube media through a managed queue.

The finished product must be simple enough for a non-technical user to operate and portable enough for the owner to send to friends. The primary release artifact must be a self-contained Windows x64 executable or a portable ZIP whose only user-facing executable is `FastLoad.exe`.

This is an end-to-end implementation assignment. Do not stop after planning, scaffolding, mockups, partial code, or a proof of concept. Continue until the application builds, tests pass, the release artifact is produced, and the repository contains clear build and distribution documentation.

## Autonomy directive

Act as the lead engineer and make reasonable product and engineering decisions without repeatedly asking the user.

- Inspect the repository and environment first.
- If the repository is empty, initialize it.
- Resolve ordinary ambiguities using the priorities in this document.
- Research current official documentation when an API, package, build option, or dependency behavior may have changed.
- Prefer stable, actively maintained, well-documented dependencies.
- Pin all production dependencies and record their versions.
- Do not wait for approval between milestones.
- Do not ask the user to choose colors, folder names, class names, package versions, architecture patterns, or routine implementation details.
- If a non-essential capability is blocked, implement the safest fallback and document it.
- If code signing credentials are unavailable, produce a correctly functioning unsigned release and document optional signing steps. Do not stop the project.
- Never claim a build, test, benchmark, or package succeeded unless it was actually executed and verified.

## Legal and safety boundary

FastLoad is for content the user owns, content whose owner has authorized downloading, or content that may legally be downloaded.

The application must not implement or advertise:

- DRM circumvention.
- Paywall bypassing.
- Authentication bypassing.
- Age-gate bypassing.
- Geographic restriction bypassing.
- Browser-cookie extraction.
- Account credential collection.
- Private-video access without authorization.
- Any attempt to conceal abusive traffic or defeat platform security controls.

Restrict accepted URLs to supported YouTube hosts and schemes. Display a concise first-run or footer notice: **“Download only content you own or are authorized to save.”**

## Product priorities

When requirements conflict, use this order:

1. Correctness and user safety.
2. Reliable downloads and recovery.
3. Highest practical media quality without unnecessary transcoding.
4. Maximum useful network throughput without destabilizing the machine.
5. Responsive UI and low resource use.
6. Simplicity of the single-screen experience.
7. Visual polish.
8. Small package size.

Do not sacrifice reliability or quality for artificial benchmark numbers.

## Required technology baseline

Use the current stable **.NET 10 LTS**, C#, and WPF for Windows 10/11 x64 unless repository evidence proves another existing stack must be preserved.

Use:

- WPF with MVVM-style separation.
- Built-in .NET dependency injection only if it materially improves testability; avoid unnecessary framework weight.
- `System.Text.Json` for queue persistence unless a real requirement justifies SQLite.
- `HttpClient` with proper lifetime management.
- `ProcessStartInfo.ArgumentList`; never construct shell command strings.
- `yt-dlp` as the media extraction/download engine.
- FFmpeg/FFprobe for media inspection, muxing, and only-when-required conversion.
- xUnit or the repository's established .NET test framework.
- GitHub Actions on `windows-latest` for repeatable build and test automation.

Avoid Electron, embedded browsers, Python runtimes, web servers, telemetry SDKs, ad SDKs, and heavyweight UI component libraries.

Use native WPF styling, vector geometry, and system fonts. Prefer `Segoe UI Variable` with a safe fallback. Do not depend on downloaded web fonts.

## Required repository shape

Adapt existing structure when present. For a new repository, prefer:

```text
FastLoad.sln
AGENTS.md
README.md
LICENSE
THIRD_PARTY_NOTICES.md
CHANGELOG.md
Directory.Build.props
src/
  FastLoad.App/
  FastLoad.Core/
  FastLoad.Infrastructure/
tests/
  FastLoad.Core.Tests/
  FastLoad.Infrastructure.Tests/
  FastLoad.App.Tests/
scripts/
  Fetch-Dependencies.ps1
  Build-Release.ps1
  Smoke-Test.ps1
vendor/
  manifest.json
  licenses/
docs/
  EXEC_PLAN.md
  ARCHITECTURE.md
  PERFORMANCE.md
  RELEASE.md
artifacts/
```

Keep the core domain independent from WPF and external processes. Infrastructure must be replaceable by fakes in tests.

## Mandatory execution workflow

### 1. Inspect and plan

Before changing code:

- Inspect the repository, SDK availability, OS, architecture, Git status, and existing conventions.
- Read all applicable instruction files.
- Create `docs/EXEC_PLAN.md` as a living plan with milestones, decisions, risks, validation commands, and progress.
- Keep the plan updated throughout implementation.

Do not merely present the plan. Start execution immediately after the initial plan is written.

### 2. Use subagents deliberately

Use Codex subagents for independent work. Keep the main thread focused on decisions, integration, and final validation.

Start with parallel, mostly read-only agents:

1. **Architecture explorer** — inspect repository/toolchain, identify constraints, and propose a minimal architecture.
2. **Download-engine researcher** — verify current yt-dlp and FFmpeg behavior, progress output, format selection, resume behavior, and safe update strategy.
3. **UI/UX reviewer** — define the single-screen interaction, layout, states, keyboard behavior, accessibility, and visual system.
4. **Release and licensing reviewer** — verify self-contained publishing, third-party binary redistribution, notices, hashes, packaging, and optional signing.
5. **Test/performance planner** — define unit, integration, stress, recovery, and measurable performance checks.

Use built-in `explorer` agents for read-heavy investigation and `worker` agents for bounded implementation. Give every agent a precise scope and require a concise summary with file references and risks.

Wait for all initial agents, synthesize their findings, record decisions in `docs/EXEC_PLAN.md`, and then implement.

Parallel write work is allowed only when agents use isolated worktrees or strictly non-overlapping directories. Otherwise serialize implementation to prevent merge conflicts. The main agent owns cross-cutting interfaces and final integration.

After implementation, run a second review wave with separate agents for:

- Security and process-invocation review.
- Download correctness and recovery review.
- UI responsiveness and accessibility review.
- Performance and memory review.
- Packaging, licensing, and clean-machine readiness review.
- Test-gap and maintainability review.

Fix material findings, rerun validation, and record the result. Do not leave reviewer findings as an unimplemented checklist.

### 3. Work in vertical milestones

Implement in this order unless repository constraints require a change:

1. Solution, domain models, abstractions, and tests.
2. yt-dlp/FFmpeg process layer with structured progress parsing.
3. Persistent queue and recovery.
4. Scheduler, concurrency limits, pause/resume semantics, cancellation, and retries.
5. Single-screen WPF UI.
6. Engine dependency bootstrap/update and integrity checks.
7. Release packaging and scripts.
8. Stress, recovery, accessibility, and clean-machine validation.
9. Final review and release artifact.

Every milestone must leave the repository buildable.

## Single-screen UX specification

There must be one primary window and no multi-page navigation.

Recommended layout:

### Header

- App name: `FastLoad`.
- Current download folder with a compact folder button.
- Theme toggle: system/light/dark.
- Small overflow menu for non-primary settings and diagnostics.

### Add area

- Multiline URL input accepting one URL per line.
- `Paste` button.
- Primary `Add & Download` button.
- Compact format selector: `MP4 Video` and optional `MP3 Audio` if implemented reliably.
- Quality selector with `Best available` as default, plus `1080p`, `720p`, and `Audio only` when applicable.
- Compact concurrency selector: `Auto`, `1`, `2`, `3`, `4`.

Pressing Ctrl+V in the URL field must work normally. The Paste button may extract multiple URLs from clipboard text. Ctrl+Enter should add and start.

### Queue area

Use a virtualized WPF items control. It must remain responsive with at least 500 queue entries.

Each row shows only useful information:

- Queue number.
- Title or a safe shortened URL while metadata loads.
- Resolution, format, and estimated/final size when known.
- Progress bar and numeric percentage.
- Current speed.
- ETA.
- Status.
- Contextual actions: pause/resume, cancel, retry, reveal file.

Supported states:

- Added.
- Fetching metadata.
- Waiting.
- Downloading video.
- Downloading audio.
- Merging.
- Converting only when required.
- Paused.
- Retrying.
- Completed.
- Cancelled.
- Failed.

Do not show raw console output in the main interface. Provide a copyable technical detail panel from the row or overflow menu.

### Footer

Always show:

- Completed count / total count.
- Byte-weighted total progress when total sizes are known.
- Aggregate active download speed.
- Active jobs count.
- Global pause/resume control.
- Clear-completed action.

When total sizes are unknown, show an indeterminate or clearly labeled estimated global state rather than a mathematically false percentage.

### Visual quality

Create a restrained Fluent-inspired design without adding a third-party UI framework.

- Consistent 8 px spacing system.
- Clear typography hierarchy.
- Rounded cards and controls used sparingly.
- Subtle separators and shadows.
- High-contrast progress states.
- Smooth but short animations; disable or reduce them when Windows reduced-motion settings indicate it.
- No decorative animation during heavy download work.
- Keyboard navigable controls and visible focus states.
- Tooltips for icon-only buttons.
- Dark and light themes with correct contrast.

Do not create a splash screen unless startup work genuinely requires it. The main window should appear immediately and initialize dependencies in the background.

## Download behavior

### Supported input

Accept normal YouTube watch, shorts, live-recording, playlist, and youtu.be URLs where yt-dlp supports them.

For playlist URLs, ask inside the single screen with a compact inline choice only when needed:

- Add this video.
- Add entire playlist.

Remember the choice only for the current paste operation. Do not open a separate dialog unless unavoidable.

Reject unsupported schemes and malformed URLs with a friendly inline message.

### Quality policy

Default behavior must prioritize **highest practical MP4 quality and speed without re-encoding**.

Implement and test a format-selection policy with these principles:

1. Never upscale video.
2. For `Best available`, select the best video and best audio combination that can be delivered as MP4 through stream copy/remux whenever possible.
3. Prefer source streams that avoid transcoding.
4. Prefer the highest resolution, then frame rate, then bitrate/quality score.
5. Prefer a compatible high-quality audio stream, normally M4A/AAC for the fastest MP4 merge.
6. For a fixed ceiling such as 1080p, select the best source at or below that ceiling.
7. Download video and audio separately when that provides better quality, then merge with FFmpeg.
8. Use stream copy for muxing whenever possible.
9. If the absolute best source cannot be placed in MP4 without conversion, choose the next-best MP4-compatible source by default rather than silently performing a slow lossy transcode.
10. An advanced overflow option may enable `Absolute source quality → MP4`, which may transcode only when unavoidable. Clearly label that it can be slower.
11. Preserve original frame rate and resolution.
12. Do not apply filters, sharpening, scaling, normalization, or watermarking.

Verify the final yt-dlp format selector against the installed yt-dlp version. Centralize selector construction and cover it with tests.

A 1080p source must produce a real 1920×1080 (or source-equivalent Full HD) output when available. If the source maximum is 720p, do not claim or create 1080p.

### Output naming

Use a deterministic, Windows-safe output template. Include the title and stable video ID to avoid collisions.

Requirements:

- Sanitize invalid Windows filename characters.
- Avoid reserved device names.
- Trim names to leave safe path headroom.
- Never overwrite an unrelated existing file.
- Detect duplicates using canonical media ID where available.
- Use a temporary extension during download and atomic finalization when possible.

### Progress reporting

Run yt-dlp as a child process with redirected standard output/error and UTF-8.

- Use structured, uniquely prefixed progress templates rather than parsing human-formatted console text when supported.
- Parse downloaded bytes, total bytes or estimate, percentage, speed, ETA, fragment index, filename, and phase.
- Treat yt-dlp output as untrusted input: tolerate missing fields, format changes, and extra lines.
- Keep stdout and stderr drains asynchronous to prevent deadlocks.
- Throttle UI updates to approximately 5–10 updates per second per active task.
- Coalesce redundant updates before dispatching to the UI thread.

Create a process abstraction so unit tests can feed recorded progress fixtures without running yt-dlp.

### Pause, resume, cancel, and retry

Implement user-visible pause as a reliable stop-and-resume workflow:

- Gracefully stop the child process when possible.
- Preserve `.part` and fragment files.
- Resume with yt-dlp continuation behavior.
- Do not pretend a task is paused while the process continues consuming bandwidth.
- During the final atomic merge, disable pause and show `Finalizing`; cancellation may wait for a safe boundary or terminate with clear recovery behavior.

Retries:

- Use bounded exponential backoff with jitter.
- Retry transient network and HTTP failures.
- Do not endlessly retry permanent errors such as unavailable/private/deleted content.
- Expose a manual Retry action.
- Persist retry count and last friendly error.

### Queue scheduling and throughput

Default concurrency is `Auto`.

- Start conservatively at two active media jobs on a typical desktop.
- Allow 1–4 active jobs.
- Use yt-dlp concurrent fragment support for DASH/HLS when beneficial.
- Start with a moderate fragment count, measure throughput, and avoid unbounded parallelism.
- Do not assume a larger concurrency number is faster.
- Limit simultaneous FFmpeg-heavy conversion jobs to avoid CPU saturation.
- Stream-copy merges may overlap downloads if disk pressure is acceptable.
- Detect obvious disk-space insufficiency before starting when size is known.
- Keep the UI thread free of network, disk, JSON serialization, hashing, and process waits.

The scheduler should be deterministic and testable. Prioritize queue order while allowing completed metadata fetches and safe concurrent work.

### Global progress

When sizes are known:

```text
global_progress = sum(downloaded_bytes) / sum(total_bytes)
```

Do not average item percentages equally. Unknown-size items must not corrupt the calculation; expose whether the global value is exact or estimated.

## Persistence and recovery

Store application data under `%LocalAppData%\FastLoad`.

Persist:

- Queue order.
- Canonical URL and media ID.
- User-selected format and quality.
- Output directory.
- Status normalized for restart.
- Downloaded/final filenames.
- Last known byte counts.
- Retry/error information.
- Application preferences.

Use atomic JSON writes with a temporary file and replacement. Keep a recoverable backup. Debounce writes, but immediately persist meaningful transitions such as add, remove, start, pause, completion, and failure.

At startup:

- Load and validate the file defensively.
- Recover interrupted downloads as Paused/Ready to resume, not Failed.
- Reconcile completed files with disk state.
- Never delete user media during recovery.
- Quarantine corrupt state and start with a clean queue while preserving the corrupt file for diagnostics.

## yt-dlp and FFmpeg dependency management

The release must work on a clean Windows 10/11 x64 machine without requiring the user to install Python, .NET, yt-dlp, or FFmpeg.

### Reproducible vendoring

Create `scripts/Fetch-Dependencies.ps1` and `vendor/manifest.json`.

The manifest must record for each external binary:

- Name.
- Version.
- Source URL.
- Source project.
- SHA-256.
- License identifier or license-file path.
- Retrieval date.
- Target runtime path.

Rules:

- Never fetch binaries from random download aggregators.
- Prefer official project releases. When FFmpeg uses a documented third-party Windows build, justify the source and preserve its notices.
- Verify SHA-256 before accepting a downloaded binary.
- Fail the build on hash mismatch.
- Pin versions for reproducible release builds.
- Include all required third-party license texts and notices.
- Do not embed a binary whose redistribution terms have not been reviewed.

### Runtime extraction

Embed the initial verified engine payload in the application or release package. On first run:

- Extract to `%LocalAppData%\FastLoad\runtime\<engine-version>`.
- Use a per-file hash check.
- Write to a temporary directory and atomically promote it.
- Use a process/mutex lock to prevent two app instances extracting simultaneously.
- Reuse the extracted payload on later launches.
- Clean only obsolete FastLoad-owned runtime directories.

The main window must not wait on a long extraction operation. Show a compact `Preparing download engine…` state and keep the UI responsive.

### Safe yt-dlp engine update

Implement a background engine update mechanism because extractor compatibility changes over time.

- Never block application startup on the update check.
- Check no more than once per 24 hours unless the user manually requests it.
- Use the official yt-dlp release source.
- Download to a staging path.
- Verify the published checksum/signature mechanism available for that release.
- Smoke-test the new binary with a harmless version command and a simulated metadata command.
- Atomically switch versions.
- Retain the previous known-good version for rollback.
- If offline or update fails, continue using the last known-good version.
- Record update events in logs without collecting telemetry.

Do not self-modify the main executable. Main-app updates are outside the first release unless a secure, tested updater is implemented.

## Process and security requirements

- Never invoke `cmd.exe`, PowerShell, or a shell to run yt-dlp/FFmpeg.
- Use `ProcessStartInfo.ArgumentList` for every argument.
- Treat URLs, titles, filenames, metadata, progress lines, and stderr as untrusted.
- Validate that final paths remain inside the selected output directory unless the user explicitly selected another location.
- Prevent path traversal and dangerous device paths.
- Use cancellation tokens and bounded timeouts for metadata and update operations.
- Kill child process trees on cancellation or application shutdown when safe.
- Avoid running as administrator.
- Do not create firewall rules, services, scheduled tasks, or startup entries.
- Do not collect analytics or send application logs anywhere.
- Redact query strings and personal paths from default logs when feasible.
- Use a single-instance policy or clearly support multiple instances without corrupting state.
- Verify downloaded update assets before execution.

## Performance requirements

Optimize measured bottlenecks, not assumptions.

Target outcomes on a typical modern Windows x64 computer:

- Main window visible within 3 seconds on a normal warm start.
- No network or extraction dependency blocks the first paint.
- Idle working set target below 150 MB after initialization.
- Smooth scrolling and selection with 500 queue items.
- No sustained UI-thread blocking operation longer than 50 ms.
- Progress rendering remains smooth with four active jobs.
- No unbounded log, queue-state, or process-output memory growth.
- Aggregate throughput should approach the practical connection/server limit without destabilizing CPU, disk, or UI.

Instrument debug builds for:

- UI dispatch rate.
- Process-output queue length.
- Active downloads.
- Active FFmpeg jobs.
- Queue persistence duration.
- Memory usage snapshots.

Do not ship invasive diagnostics or telemetry. Document actual measurements in `docs/PERFORMANCE.md`, including machine details and limitations. If a target is missed, report the measured result honestly and fix clear regressions.

## Reliability requirements

The app must handle:

- No network at startup.
- Network loss during metadata retrieval.
- Network loss during download.
- App closure during a partial download.
- App closure during queue persistence.
- yt-dlp nonzero exit.
- FFmpeg nonzero exit.
- Malformed progress output.
- Deleted/private/unavailable content.
- Duplicate URLs.
- Playlist URLs.
- Unsupported URLs.
- Output path permission failure.
- Low disk space.
- Existing filename collision.
- Very long titles.
- Unicode and right-to-left titles.
- Engine update failure.
- Corrupt state file.
- Second app instance.

Every failure must produce a friendly user message and a useful local diagnostic entry.

## Testing strategy

### Unit tests

Cover at minimum:

- YouTube URL normalization and rejection.
- Canonical media ID and duplicate detection.
- Output filename sanitization.
- Format-selector generation for Best, 1080p, 720p, and audio.
- Structured progress parsing with complete, partial, malformed, and future-extra fields.
- Byte-weighted global progress.
- Scheduler order and concurrency limits.
- Retry classification and backoff.
- Queue state transitions.
- Atomic persistence and corruption recovery.
- Engine manifest/hash verification.
- Friendly error mapping.

### Integration tests

Use fake process runners and recorded fixtures for most tests. Do not make CI depend on YouTube availability.

Cover:

- Metadata process lifecycle.
- Download progress lifecycle.
- Pause/cancel/resume behavior.
- Process tree termination.
- FFmpeg merge command construction.
- Runtime extraction and rollback.
- Engine update staging and atomic promotion.
- Queue restore after simulated crash.

### UI and accessibility tests

Test view models and commands without requiring a visible desktop where possible.

Manually validate on Windows:

- 100%, 125%, 150%, and 200% display scaling.
- Light, dark, and high-contrast themes.
- Keyboard-only operation.
- Screen-reader labels for primary controls.
- Narrow minimum window size.
- Long titles and localized text.
- 500-item queue scrolling.

### Live smoke tests

Live tests must be optional and explicitly separated from deterministic CI.

- Prefer `yt-dlp --simulate` or metadata-only checks.
- Use only a small, legally downloadable public-domain/test asset.
- Do not commit downloaded media.
- Verify the output container and streams with FFprobe when a real download is run.
- Record the command and result in the release report.

## Build quality gates

Before release, all must pass:

```powershell
dotnet restore
dotnet build FastLoad.sln -c Release --no-restore
dotnet test FastLoad.sln -c Release --no-build
```

Also run:

- Formatting or analyzer checks configured by the repository.
- Dependency vulnerability review.
- License/notice audit.
- Release publish script.
- SHA-256 generation for artifacts.
- Clean extraction/launch smoke test.
- A simulated yt-dlp metadata operation.
- FFmpeg/FFprobe version checks.

Use nullable reference types. Treat project warnings as errors. Do not suppress warnings without a documented reason.

## Packaging and distribution

Produce a Windows x64 self-contained release.

Recommended publish baseline, adjusted only when testing proves a better setting:

- `RuntimeIdentifier=win-x64`
- `SelfContained=true`
- `PublishSingleFile=true`
- `PublishReadyToRun=true` after verifying startup and package-size tradeoffs
- `PublishTrimmed=false` unless WPF trimming is thoroughly proven safe
- Native dependency extraction configured safely when required

The user-facing result should be:

```text
artifacts/release/FastLoad.exe
artifacts/release/FastLoad-portable-win-x64.zip
artifacts/release/SHA256SUMS.txt
artifacts/release/THIRD_PARTY_NOTICES.md
artifacts/release/RELEASE_NOTES.md
```

The ZIP may contain the executable and mandatory legal notices, but the application itself must not require an installer.

Create `scripts/Build-Release.ps1` that:

1. Verifies the required SDK.
2. Fetches/verifies pinned third-party dependencies.
3. Restores, builds, and tests.
4. Publishes the self-contained application.
5. Embeds or stages the verified runtime payload.
6. Performs smoke checks.
7. Generates hashes.
8. Creates the portable ZIP.
9. Writes a concise build report.

Support optional code signing through environment variables or script parameters, but never require a certificate for a normal unsigned build. Do not invent or embed certificates.

## Documentation deliverables

`README.md` must include:

- What FastLoad does.
- Legal-use notice.
- Supported Windows versions.
- How to run the portable release.
- Single-screen usage instructions.
- Quality behavior and the meaning of Best available.
- Resume and recovery behavior.
- Where files, state, runtime tools, and logs are stored.
- How to build from source.
- How to update pinned dependencies.
- Known limitations.

`docs/ARCHITECTURE.md` must explain boundaries, data flow, process management, queue state machine, persistence, and update security.

`docs/PERFORMANCE.md` must contain measured results, not marketing claims.

`docs/RELEASE.md` must explain reproducible release creation, dependency sources, licenses, unsigned SmartScreen expectations, and optional signing.

## Definition of done

The assignment is complete only when all of the following are true:

- The app has one polished primary screen.
- Multiple links can be added at once.
- Queue order is visible and persistent.
- Each item shows accurate state, percentage, speed, and ETA when available.
- Global progress is byte-weighted or clearly marked estimated.
- MP4 is the default video output.
- 1080p is downloaded when genuinely available and selected.
- Best available uses the highest practical MP4-compatible source without needless transcoding.
- Video and audio are merged correctly.
- Pause/resume, cancel, retry, and crash recovery work.
- The UI remains responsive during downloads and merges.
- The engine works without requiring Python, .NET, yt-dlp, or FFmpeg installation by the end user.
- Runtime binaries are pinned, hashed, and accompanied by notices.
- Engine update is safe, non-blocking, atomic, and recoverable.
- Unit and integration tests pass.
- Review-agent findings have been resolved or explicitly justified.
- A self-contained Windows x64 release artifact exists under `artifacts/release`.
- The release can be copied to another compatible Windows computer and launched without installation.
- Documentation is complete and reflects actual behavior.

## Final Codex response

When finished, report:

1. What was built.
2. Key architecture decisions.
3. The exact tests and validation commands executed.
4. Measured performance results.
5. Release artifact paths and SHA-256 values.
6. Third-party versions and licenses.
7. Any honest remaining limitations.

Do not end with suggestions for future work instead of delivering the working release. Future ideas may be listed only after the required artifact has been built and validated.
