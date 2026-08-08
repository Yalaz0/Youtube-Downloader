# Performance validation

## 1.1.0-rc3 measured release

Measured on Windows x64 with .NET SDK 10.0.302 and the canonical self-contained Release build on 2026-08-07.

| Metric | Single-file | Multi-file |
|---|---:|---:|
| Fresh-copy main-window handle | 2,253 ms | 2,431 ms |
| Five-launch warm median | 875 ms | 847 ms |
| Initialized working set | 123,736,064 bytes | 116,293,632 bytes |
| Directory size | 486,035,685 bytes | 492,457,079 bytes |
| Candidate ZIP size | 214,849,781 bytes | 219,078,209 bytes |

Multi-file did not meet the 15% warm-start improvement threshold, so single-file remained selected. The final
portable ZIP is 214,803,867 bytes. A packaged 20-row Turkish queue exposed its destination path and moved from
0% to 18.10% scrollbar position after focused mouse-wheel input while recycling virtualization remained enabled.

## 1.1.0-rc2 measured release

Measured on Windows x64 with .NET SDK 10.0.302 and the canonical self-contained Release build on 2026-08-07.

| Metric | Single-file | Multi-file |
|---|---:|---:|
| Fresh-copy main-window handle | 2,494 ms | 2,467 ms |
| Five-launch warm median | 826 ms | 839 ms |
| Initialized working set | 118,788,096 bytes | 116,293,632 bytes |
| Directory size | 486,035,245 bytes | 492,454,591 bytes |
| Candidate ZIP size | 214,846,159 bytes | 219,077,073 bytes |

Multi-file was not at least 15% faster, so the smaller single-file application layout was selected.
The final portable ZIP is 214,800,489 bytes. Window visibility remained below three seconds and initialized
working set remained below the 150 MB target.

The 125 ms centralized UI tick and recycling `VirtualizingStackPanel` were retained. During the authorized
Big Buck Bunny UI gate, accessible progress produced eight distinct samples in about six seconds: 1–12%,
3.4–5.7 MB/s, ETA 16–26 seconds, and 511 KB–12 MB transferred. The inspected active capture later showed
94%, 9.1 MB/s, ETA 1 second, and 90.8/96.6 MB, while the compact footer showed the same 94% and aggregate
9.1 MB/s. No per-card continuous animation or new unbounded history was introduced.

## 1.1.0-rc1 measured release

Measured on Windows x64 with .NET SDK 10.0.302 and the canonical self-contained Release build on 2026-08-07.

| Metric | Single-file | Multi-file |
|---|---:|---:|
| Fresh-copy main-window handle | 2,209 ms | 2,493 ms |
| Five-launch warm median | 889 ms | 818 ms |
| Initialized working set | 110,362,624 bytes | 107,630,592 bytes |
| Directory size | 486,015,573 bytes | 492,436,455 bytes |
| Candidate ZIP size | 214,842,672 bytes | 219,071,234 bytes |

Multi-file improved the warm median by about 8%, below the 15% selection threshold, so the smaller single-file application layout was selected. The final portable ZIP is 214,843,104 bytes. Window visibility met the three-second target and initialized working set met the 150 MB target.

The UI tick remains centralized at 125 ms (8 Hz). A deterministic restore test loaded 500 queue rows under its two-second gate, and the WPF list uses recycling virtualization. In a live authorized MP4 transfer, accessibility-observed progress moved from 2.7% to 100% while displayed speed varied between roughly 4.0 and 11.1 MB/s. A two-job live gate exposed distinct simultaneous values, then paused, resumed, and cancelled both jobs. Scripted frame-time/physical-scroll measurements at every DPI and a four-download sustained-memory trace were not captured, so no claim is made for those unmeasured cases.

## 1.0 baseline

Measured on Windows x64 (`10.0.26200`) using the published self-contained Release executable on 2026-08-07.

| Metric | Result |
|---|---:|
| Earlier packaged baseline, process start to main-window handle | 992 ms |
| Final source, cold signed-.NET-host start to main-window handle | 4,455 ms |
| Final-source working set after window initialization | 109,604,864 bytes (104.5 MiB) |
| Final-source private memory after initialization | 65,757,184 bytes (62.7 MiB) |
| UI progress refresh interval | 125 ms (8 Hz) |
| Default active downloads | 2 |
| Maximum configurable active downloads | 4 |
| Concurrent fragments per yt-dlp job | 6 |

The earlier packaged build opened in 992 ms. After the final 1.0 UI-state-only fix, enterprise Application Control enforced signing for newly rebuilt unsigned executables, so that exact 1.0 portable EXE could not be launched. The 1.0 deterministic suite contained 61 cases. These historical values are retained only as the 1.0 record and are superseded by the measured 1.1.0-rc1 results above.
