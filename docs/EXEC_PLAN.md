# FastLoad 1.1.0 release-candidate execution plan

## 1.1.0-rc3 final usability and portable-layout pass

RC3 fixes mouse-wheel queue scrolling without disabling recycling virtualization, exposes the full destination/final
path on every queue card, and produces an owner-facing root layout with a direct-run folder, shareable ZIP, downloads
folder, and isolated `developers` source tree.

This pass preserves the released scheduler, persistence, retry, pause/resume, process isolation,
metadata, yt-dlp/FFmpeg, and runtime-bootstrap architecture. It is limited to presentation,
theme integration, localized progress wording, UI-focused tests, and versioned packaging.

| Work item | State | Evidence required |
|---|---|---|
| Audit the current light/dark resources and single-window information hierarchy | Complete | Screenshot/code audit and independent read-only review |
| Replace the layout-blocking settings expander with a closed-by-default anchored flyout | Complete | Light/dark captures; URL input bounds unchanged before/after flyout |
| Clarify intake, empty state, queue cards, active state, size certainty, ETA, and footer | Complete | 102 deterministic tests plus live changing progress capture |
| Preserve recycling virtualization and explicit command notification | Complete | Existing 500-row gate retained; no virtualization settings changed |
| Publish a clean, versioned `1.1.0-rc3` package without modifying prior releases | Complete | SDK 10.0.302 clean build/test/publish, 20 hashes, launch/tool/ZIP smokes |

### UI decisions

- Use one blue accent and semantic brushes for every custom surface, text, border, state, and icon.
- Synchronize WPF's native control theme with FastLoad's Light/Dark/System selection so ComboBox,
  CheckBox, Popup, scrollbar, menu, and other framework-owned visuals do not remain partially themed.
- Keep the input card as the first task surface: labeled URL field, Paste, Video/Audio, quality, and one
  dominant Add & download action; secondary playlist behavior stays visually subordinate.
- Make active cards identifiable by a persistent accent rail, subtle active surface, explicit status badge,
  large percentage, and a dedicated metrics row for speed, remaining time, and transferred/total size.
- Label approximate totals and distinguish genuinely unavailable totals; protocol parsing remains invariant.
- Keep settings and technical diagnostics collapsed by default and retain `VirtualizingStackPanel` recycling.

### RC3 evidence

- Light and Dark window captures were inspected from the rebuilt app. The semantic ComboBox template
  removed the mixed light/dark selector chrome; cards, text, borders, progress, disabled states, and footer
  now switch together.
- Opening Settings left the URL input rectangle unchanged at `278,224,1277,80`, confirming Popup-based
  progressive disclosure without header/queue reflow.
- The authorized Big Buck Bunny gate produced eight distinct accessible samples: percentage moved from
  1% through 12% during polling, speed changed between 3.4 and 5.7 MB/s, ETA changed between 16 and
  26 seconds, and transferred size advanced from 511 KB to 12 MB of 96.6 MB. A later active capture showed
  94%, 9.1 MB/s, ETA 1 second, and 90.8/96.6 MB; final state was 100% and 96.6/96.6 MB.
- Canonical release: 102 passed, 0 failed, 0 skipped; build emitted 0 warnings; metadata/tool/package/ZIP
  smokes passed; every RC3 manifest checksum and prior versioned release remained intact.
- Portable symbols were deliberately omitted: the loose release and ZIP contain no PDB files or canonical
  source paths.


## Status

Completed release-candidate revision. The verified 1.0 release under `artifacts/release` remained immutable. The clean restore/build/test/publish ran from `%LocalAppData%\FastLoadBuild`, and the verified versioned release was synchronized back.

## Decisions

- Keep .NET SDK 10.0.302, native WPF, MVVM separation, direct `ArgumentList` process execution, atomic JSON state, and the bounded queue scheduler.
- Replace fragile tab records with invariant marker-prefixed JSON progress, post-process, and final-path frames emitted by yt-dlp with explicit `--progress`, `--newline`, and a 125–150 ms delta.
- Model MP4 and MP3 as stable output modes. Video quality is Best or an exact advertised source height; audio quality is Best, 320, 256, 192, or 128 Kbit/s.
- Resolve metadata and thumbnails asynchronously. Keep only HTTPS bounded thumbnails, virtualize the queue, coalesce presentation updates at 8 Hz, and localize all user-facing text in English and Turkish.
- Preserve yt-dlp 2026.07.04 and BtbN LGPL FFmpeg N-125978-g95c43d7df7; add separately reviewed, pinned Deno 2.9.5 because current yt-dlp requires a JavaScript runtime for full YouTube extraction.
- Publish `1.1.0-rc1` only to `artifacts/release-v1.1.0-rc1`; select multi-file only if five warm launches show at least a 15% median startup improvement over single-file.

## Milestones

| Milestone | State | Validation |
|---|---|---|
| Typed metadata, output choices, selector policy, and persistence migration | Complete | Deterministic tests |
| JSON progress protocol, stream aggregation, final-path containment, and MP3 commands | Complete | Protocol probes, lifecycle fixtures, live MP4/MP3 |
| Preview/intake, queue-card redesign, themes, localization, thumbnails, and throughput history | Complete | View-model tests and packaged UI gates |
| Runtime bootstrap plus safe yt-dlp update/rollback | Complete | Hash, traversal, rollback, package/ZIP extraction smokes |
| Versioned release pipeline and documentation | Complete | PowerShell parse, 102-test TRX gate, publish comparison, packaged smokes |
| Independent review wave and material fixes | Complete | Security, UI/performance, packaging reviews rerun and material findings fixed |
| Clean canonical build and release promotion | Complete | SDK 10.0.302, zero-warning build, tests, hashes, versioned artifact |

## Quality gates

Run from `%LocalAppData%\FastLoadBuild` with SDK 10.0.302:

```powershell
dotnet restore FastLoad.sln
dotnet build FastLoad.sln -c Release --no-restore
dotnet test FastLoad.sln -c Release --no-build --results-directory artifacts/test-results --logger trx
.\scripts\Build-Release.ps1 -MetadataSmokeUrl <authorized-https-youtube-fixture>
```

The release fails for warnings, vulnerable NuGet packages, fewer than 102 tests, any failed/skipped/unexecuted test, version mismatch, dependency/hash absence, missing MP3 encoder, failed UI launch, failed tool version checks, or failed authorized metadata simulation when supplied.

Manual release gates cover a live authorized MP4, MP3, and three-item queue; visible changing percentage/speed/ETA; pause/resume/cancel/retry; final FFprobe streams; English/Turkish; light/dark/high contrast; reduced motion; keyboard/screen-reader operation; 100–200% scaling; and 500-row scrolling. A policy-blocked unsigned executable is recorded as an unmet gate, never bypassed.

## Risks and evidence policy

- yt-dlp protocol fields can evolve: tolerate absent/additional JSON members and retain bounded source-tagged diagnostic tails.
- Estimated/unknown stream sizes must never create a false exact percentage or premature 100% state.
- Network-dependent live checks remain separate from deterministic CI and require user-authorized content.
- Application Control may block unsigned outputs; signing is optional, but a skipped direct-launch or FFmpeg gate must be explicit in the report.
- `docs/PERFORMANCE.md`, `BUILD_REPORT.md`, release notes, hashes, and third-party notices are updated from measured final evidence only. No prior 1.0 measurements are presented as 1.1 results.
