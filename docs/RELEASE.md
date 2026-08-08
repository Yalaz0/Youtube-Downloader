# Release procedure

## Reproducible inputs

- Windows 10/11 x64
- .NET SDK 10.0.302 selected by `global.json`
- Application version `1.1.0-rc3` defined centrally in `Directory.Build.props`
- Immutable dependency URLs, versions, license metadata, and SHA-256 values in `vendor/manifest.json`

The canonical clean-build workspace is `%LocalAppData%\FastLoadBuild`. Synchronize the intended repository there without generated output, run the release pipeline in that workspace, and copy the verified source documentation and versioned artifact directory back. This avoids the previously diagnosed Desktop project-reference restore restriction; do not add SDK shims or weaken system security policy.

```powershell
Set-Location "$env:LOCALAPPDATA\FastLoadBuild"
.\scripts\Build-Release.ps1 -MetadataSmokeUrl <authorized-https-youtube-url>
```

The script verifies SDK and pinned tools, audits NuGet packages, restores, builds with warnings as errors, runs deterministic tests to TRX, and requires at least 102 passed tests with no failures or skips. It publishes untrimmed self-contained single-file and multi-file candidates, measures a fresh-copy launch plus five warm launches, records initialized working set and sizes, and selects multi-file only when its warm median is at least 15% faster. It then checks product version, yt-dlp, Deno, FFmpeg, FFprobe, the MP3 encoder, metadata simulation, and normal UI startup/close before promotion. The product version is derived from `Directory.Build.props`; release packaging removes PDB symbols so portable artifacts do not disclose canonical source paths.

All work is staged under `artifacts/.release-v1.1.0-rc3-staging`. A successful run promotes only:

```text
artifacts/release-v1.1.0-rc3/
  FastLoad.exe
  [supporting managed/runtime files when multi-file wins]
  tools/{yt-dlp.exe,ffmpeg.exe,ffprobe.exe,deno.exe}
  licenses/
  LICENSE
  manifest.json
  FastLoad-v1.1.0-rc3-win-x64-portable.zip
  THIRD_PARTY_NOTICES.md
  RELEASE_NOTES.md
  BUILD_REPORT.md
  SHA256SUMS.txt
```

`artifacts/release` is never cleaned or overwritten. An existing versioned release also remains untouched unless `-OverwriteExistingVersion` is explicitly supplied; even then, replacement happens only after the new package has passed every staged gate.

`-SkipDependencies` skips downloads but still re-verifies the complete offline cache, licenses, and extracted tools. `-SkipAppLaunchSmoke` and `-SkipFfmpegExecutionSmoke` are diagnostic switches; `Build-Release.ps1` refuses release promotion when either is supplied. Live metadata simulation is optional for deterministic CI but was required for this release candidate.

Optional Authenticode signing requires both `-SignToolPath` and `-CertificateThumbprint`. The script signs only the staged `FastLoad.exe`, timestamps with SHA-256, then performs smoke tests and checksums. No certificate is generated or bundled. Unsigned releases can trigger Windows SmartScreen and enterprise Application Control.

For dependency updates, select an immutable official release, independently verify upstream checksums and redistribution terms, update the manifest and notices, run `Fetch-Dependencies.ps1 -Force`, and execute the complete release pipeline. Never change a pinned hash merely because verification failed. The current BtbN FFmpeg variant is LGPL and includes its matching source/build notices; yt-dlp includes its Unlicense and compiled third-party notices; Deno is the pinned MIT-licensed JavaScript runtime required for full current YouTube extraction.
