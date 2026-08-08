[CmdletBinding()]
param(
    [switch]$SkipDependencies,
    [switch]$SkipAppLaunchSmoke,
    [switch]$SkipFfmpegExecutionSmoke,
    [switch]$OverwriteExistingVersion,
    [string]$DotNetPath,
    [string]$SignToolPath,
    [string]$CertificateThumbprint,
    [string]$MetadataSmokeUrl
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$versionProps = [xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)
$productVersion = [string](@($versionProps.Project.PropertyGroup.Version)[0])
if ([string]::IsNullOrWhiteSpace($productVersion)) { throw 'Directory.Build.props does not define Version.' }
$requiredSdk = '10.0.302'
$minimumTests = 102
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$releaseRoot = Join-Path $artifactsRoot "release-v$productVersion"
$stagingRoot = Join-Path $artifactsRoot ".release-v$productVersion-staging"
$candidateRoot = Join-Path $stagingRoot 'candidates'
$packageRoot = Join-Path $stagingRoot 'package'
$resultsRoot = Join-Path $stagingRoot 'test-results'
$benchmarkRoot = Join-Path $stagingRoot 'benchmark'
$zipName = "FastLoad-v$productVersion-win-x64-portable.zip"
$localDotnet = Join-Path $repoRoot '.dotnet\dotnet.exe'
$systemDotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$dotnet = if ($DotNetPath) {
    [IO.Path]::GetFullPath($DotNetPath)
} elseif ($env:FASTLOAD_DOTNET -and (Test-Path -LiteralPath $env:FASTLOAD_DOTNET)) {
    [IO.Path]::GetFullPath($env:FASTLOAD_DOTNET)
} elseif (Test-Path -LiteralPath $localDotnet) {
    $localDotnet
} elseif (Test-Path -LiteralPath $systemDotnet) {
    $systemDotnet
} else {
    (Get-Command dotnet -ErrorAction Stop).Source
}
$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet-cli'
if ($SkipAppLaunchSmoke -or $SkipFfmpegExecutionSmoke) {
    throw 'Release promotion requires application-launch and FFmpeg execution smoke tests; skip switches are diagnostic-only and cannot produce a release.'
}

function Invoke-Native([string]$FilePath, [string[]]$Arguments) {
    & $FilePath @Arguments | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $FilePath $($Arguments -join ' ')" }
}

function Assert-OwnedArtifactPath([string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    $boundary = [IO.Path]::GetFullPath($artifactsRoot).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to modify path outside the artifacts directory: '$resolved'."
    }
    if ($resolved -eq [IO.Path]::GetFullPath((Join-Path $artifactsRoot 'release'))) {
        throw 'The immutable 1.0 release directory must not be modified.'
    }
}

function Remove-OwnedArtifactDirectory([string]$Path) {
    Assert-OwnedArtifactPath $Path
    $resolved = [IO.Path]::GetFullPath($Path)
    if (Test-Path -LiteralPath $resolved) {
        $item = Get-Item -LiteralPath $resolved -Force -ErrorAction Stop
        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to recursively remove non-directory or reparse-point path '$resolved'."
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop
    }
}

function Get-DirectoryBytes([string]$Path) {
    [long](Get-ChildItem -LiteralPath $Path -File -Recurse | Measure-Object -Property Length -Sum).Sum
}

function Get-TestSummary([string]$ResultsDirectory) {
    $summary = [ordered]@{ Total = 0; Executed = 0; Passed = 0; Failed = 0; Skipped = 0 }
    $files = @(Get-ChildItem -LiteralPath $ResultsDirectory -Filter '*.trx' -File -Recurse)
    if ($files.Count -eq 0) { throw 'dotnet test produced no TRX result files.' }
    foreach ($file in $files) {
        [xml]$trx = Get-Content -LiteralPath $file.FullName -Raw
        $counters = $trx.TestRun.ResultSummary.Counters
        if (-not $counters) { throw "TRX file has no result counters: $($file.FullName)" }
        $summary.Total += [int]$counters.total
        $summary.Executed += [int]$counters.executed
        $summary.Passed += [int]$counters.passed
        $summary.Failed += [int]$counters.failed
        $summary.Skipped += [int]$counters.notExecuted
    }
    if ($summary.Total -lt $minimumTests) { throw "Expected at least $minimumTests tests, but TRX reported $($summary.Total)." }
    if ($summary.Failed -ne 0 -or $summary.Skipped -ne 0 -or $summary.Executed -ne $summary.Total -or $summary.Passed -ne $summary.Total) {
        throw "Test gate failed: total=$($summary.Total), executed=$($summary.Executed), passed=$($summary.Passed), failed=$($summary.Failed), skipped=$($summary.Skipped)."
    }
    [pscustomobject]$summary
}

function Publish-Candidate([string]$Name, [bool]$SingleFile) {
    $output = Join-Path $candidateRoot $Name
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $singleFileValue = $SingleFile.ToString().ToLowerInvariant()
    Invoke-Native $dotnet @(
        'publish', 'src\FastLoad.App\FastLoad.App.csproj', '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'true', '--no-restore', '--disable-build-servers', '-m:1',
        '-p:UseSharedCompilation=false', '-p:BuildInParallel=false', "-p:Version=$productVersion",
        "-p:PublishSingleFile=$singleFileValue", '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:PublishTrimmed=false', '-p:PublishReadyToRun=false', '-o', $output
    )
    $output
}

function Measure-Candidate([string]$Name, [string]$Source) {
    $result = [ordered]@{
        Name = $Name
        DirectoryBytes = Get-DirectoryBytes $Source
        ColdMilliseconds = $null
        WarmMedianMilliseconds = $null
        InitializedWorkingSetBytes = $null
        Launches = 0
    }
    if ($SkipAppLaunchSmoke) { return [pscustomobject]$result }

    $freshRoot = Join-Path $benchmarkRoot $Name
    New-Item -ItemType Directory -Path $freshRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $Source '*') -Destination $freshRoot -Recurse -Force
    $app = Join-Path $freshRoot 'FastLoad.exe'
    $benchmarkDataRoot = Join-Path $benchmarkRoot ($Name + '-data')
    New-Item -ItemType Directory -Path $benchmarkDataRoot -Force | Out-Null
    $priorDataRoot = $env:FASTLOAD_DATA_ROOT
    $env:FASTLOAD_DATA_ROOT = $benchmarkDataRoot
    $times = [Collections.Generic.List[long]]::new()
    try {
        for ($index = 0; $index -lt 6; $index++) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $process = Start-Process -FilePath $app -WorkingDirectory $freshRoot -PassThru
            try {
                $deadline = [DateTime]::UtcNow.AddSeconds(15)
                do {
                    Start-Sleep -Milliseconds 50
                    $process.Refresh()
                    if ($process.HasExited) { throw "$Name candidate exited during launch with code $($process.ExitCode)." }
                } while ($process.MainWindowHandle -eq 0 -and [DateTime]::UtcNow -lt $deadline)
                $watch.Stop()
                if ($process.MainWindowHandle -eq 0) { throw "$Name candidate did not create a main window within 15 seconds." }
                if ($index -eq 0) {
                    $result.ColdMilliseconds = $watch.ElapsedMilliseconds
                    $result.InitializedWorkingSetBytes = $process.WorkingSet64
                } else {
                    $times.Add($watch.ElapsedMilliseconds)
                }
                $result.Launches++
                if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(5000)) {
                    throw "$Name candidate did not close cleanly."
                }
            }
            finally {
                $watch.Stop()
                if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
                $process.Dispose()
            }
        }
    }
    finally { $env:FASTLOAD_DATA_ROOT = $priorDataRoot }
    $ordered = @($times | Sort-Object)
    $result.WarmMedianMilliseconds = $ordered[[math]::Floor($ordered.Count / 2)]
    [pscustomobject]$result
}

function Add-RuntimeAndNotices([string]$Directory) {
    Copy-Item -LiteralPath (Join-Path $repoRoot 'vendor\runtime\tools') -Destination (Join-Path $Directory 'tools') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'vendor\licenses') -Destination (Join-Path $Directory 'licenses') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'vendor\manifest.json') -Destination $Directory
    Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination $Directory
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination $Directory
    $pinned = Get-Content -LiteralPath (Join-Path $repoRoot 'vendor\manifest.json') -Raw | ConvertFrom-Json
    $engineVersion = (($pinned.binaries | ForEach-Object { "$($_.name)-$($_.version)" }) -join '_')
    $runtimeFiles = @(Get-ChildItem -LiteralPath (Join-Path $Directory 'tools') -File | Sort-Object Name | ForEach-Object {
        [ordered]@{
            path = "tools/$($_.Name)"
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    [ordered]@{ version = $engineVersion; files = $runtimeFiles } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Directory 'runtime-manifest.json') -Encoding utf8
}

$sdkVersion = (& $dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $sdkVersion -ne $requiredSdk) {
    throw "FastLoad requires .NET SDK $requiredSdk; found '$sdkVersion'."
}
if (Test-Path -LiteralPath $releaseRoot) {
    if (-not $OverwriteExistingVersion) { throw "Versioned release already exists: $releaseRoot. Use -OverwriteExistingVersion to replace it after a successful staged build." }
}

Push-Location $repoRoot
try {
    Remove-OwnedArtifactDirectory $stagingRoot
    New-Item -ItemType Directory -Path $candidateRoot, $resultsRoot, $benchmarkRoot -Force | Out-Null

    if ($SkipDependencies) { & (Join-Path $PSScriptRoot 'Fetch-Dependencies.ps1') -Offline }
    else { & (Join-Path $PSScriptRoot 'Fetch-Dependencies.ps1') }
    if ($LASTEXITCODE -ne 0) { throw 'Dependency verification/acquisition failed.' }
    foreach ($tool in 'yt-dlp.exe', 'ffmpeg.exe', 'ffprobe.exe', 'deno.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path $repoRoot "vendor\runtime\tools\$tool") -PathType Leaf)) {
            throw "Missing verified dependency: $tool"
        }
    }
    $dependencyManifest = Get-Content -LiteralPath (Join-Path $repoRoot 'vendor\manifest.json') -Raw | ConvertFrom-Json
    $dependencyReport = ($dependencyManifest.binaries | ForEach-Object { "- Third party: $($_.name) $($_.version), $($_.license)" }) -join "`n"

    Invoke-Native $dotnet @('restore', 'FastLoad.sln')
    $audit = & $dotnet @('list', 'FastLoad.sln', 'package', '--vulnerable', '--include-transitive') 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Dependency vulnerability audit failed to execute.' }
    $audit | ForEach-Object { Write-Host $_ }
    if (($audit -join "`n") -match 'has the following vulnerable packages') { throw 'Dependency vulnerability audit found vulnerable packages.' }

    Invoke-Native $dotnet @('build', 'FastLoad.sln', '-c', 'Release', '--no-restore', '--disable-build-servers', '-m:1', '-p:UseSharedCompilation=false', '-p:BuildInParallel=false')
    Invoke-Native $dotnet @('test', 'FastLoad.sln', '-c', 'Release', '--no-build', '--disable-build-servers', '-m:1', '--results-directory', $resultsRoot, '--logger', 'trx')
    $testSummary = Get-TestSummary $resultsRoot

    Invoke-Native $dotnet @('restore', 'src\FastLoad.App\FastLoad.App.csproj', '-r', 'win-x64')
    $singleDirectory = Publish-Candidate 'single-file' $true
    $multiDirectory = Publish-Candidate 'multi-file' $false
    Add-RuntimeAndNotices $singleDirectory
    Add-RuntimeAndNotices $multiDirectory

    $singleMetrics = Measure-Candidate 'single-file' $singleDirectory
    $multiMetrics = Measure-Candidate 'multi-file' $multiDirectory
    $singleCandidateZip = Join-Path $stagingRoot 'single-file-candidate.zip'
    $multiCandidateZip = Join-Path $stagingRoot 'multi-file-candidate.zip'
    Compress-Archive -Path (Join-Path $singleDirectory '*') -DestinationPath $singleCandidateZip -CompressionLevel Optimal
    Compress-Archive -Path (Join-Path $multiDirectory '*') -DestinationPath $multiCandidateZip -CompressionLevel Optimal
    $singleZipBytes = (Get-Item -LiteralPath $singleCandidateZip).Length
    $multiZipBytes = (Get-Item -LiteralPath $multiCandidateZip).Length
    $selectedLayout = 'single-file'
    if (-not $SkipAppLaunchSmoke -and $singleMetrics.WarmMedianMilliseconds -gt 0) {
        $improvement = ($singleMetrics.WarmMedianMilliseconds - $multiMetrics.WarmMedianMilliseconds) / [double]$singleMetrics.WarmMedianMilliseconds
        if ($improvement -ge 0.15) { $selectedLayout = 'multi-file' }
    }
    $selectedDirectory = if ($selectedLayout -eq 'multi-file') { $multiDirectory } else { $singleDirectory }

    New-Item -ItemType Directory -Path $packageRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $selectedDirectory '*') -Destination $packageRoot -Recurse -Force
    $packagePrefix = [IO.Path]::GetFullPath($packageRoot) + [IO.Path]::DirectorySeparatorChar
    $symbols = @(Get-ChildItem -LiteralPath $packageRoot -Recurse -File -Filter '*.pdb')
    foreach ($symbol in $symbols) {
        if (-not $symbol.FullName.StartsWith($packagePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove a symbol outside the staged package: $($symbol.FullName)"
        }
        Remove-Item -LiteralPath $symbol.FullName -Force
    }
    if ($SignToolPath -or $CertificateThumbprint) {
        if (-not ($SignToolPath -and $CertificateThumbprint)) { throw 'Both SignToolPath and CertificateThumbprint are required for signing.' }
        Invoke-Native $SignToolPath @('sign', '/sha1', $CertificateThumbprint, '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', (Join-Path $packageRoot 'FastLoad.exe'))
    }

    @"
# FastLoad $productVersion release notes

This release candidate stabilizes and polishes the native WPF experience: fully consistent Light/Dark controls, a non-reflowing settings flyout, a clearer add workflow, compact active queue cards, honest exact/estimated size labels, prominent speed/ETA, and a scannable global footer. The proven downloader and scheduler architecture is unchanged.

It is a portable self-contained Windows x64 release. This build is unsigned unless an Authenticode certificate was supplied; Windows SmartScreen may show an unrecognized-app warning.

Download only content you own or are authorized to save.
"@ | Set-Content -LiteralPath (Join-Path $packageRoot 'RELEASE_NOTES.md') -Encoding utf8

    $packageSmokeData = Join-Path $stagingRoot 'package-smoke-data'
    & (Join-Path $PSScriptRoot 'Smoke-Test.ps1') -ReleaseDirectory $packageRoot -ExpectedVersion $productVersion -SkipAppLaunch:$SkipAppLaunchSmoke -SkipFfmpegExecution:$SkipFfmpegExecutionSmoke -MetadataSmokeUrl $MetadataSmokeUrl -DataRoot $packageSmokeData
    if ($LASTEXITCODE -ne 0) { throw 'Release smoke test failed.' }

    $zipProbe = Join-Path $stagingRoot $zipName
    Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $zipProbe -CompressionLevel Optimal
    $zipBytes = (Get-Item -LiteralPath $zipProbe).Length
    $zipExtractRoot = Join-Path $stagingRoot 'zip-smoke'
    Expand-Archive -LiteralPath $zipProbe -DestinationPath $zipExtractRoot
    & (Join-Path $PSScriptRoot 'Smoke-Test.ps1') -ReleaseDirectory $zipExtractRoot -ExpectedVersion $productVersion -SkipAppLaunch:$SkipAppLaunchSmoke -SkipFfmpegExecution:$SkipFfmpegExecutionSmoke -MetadataSmokeUrl $MetadataSmokeUrl -DataRoot (Join-Path $stagingRoot 'zip-smoke-data')
    if ($LASTEXITCODE -ne 0) { throw 'Freshly extracted ZIP smoke test failed.' }
    $report = @"
# FastLoad $productVersion build report

- Built UTC: $([DateTime]::UtcNow.ToString('u'))
- Canonical build convention: source synchronized to ``%LocalAppData%\FastLoadBuild`` before release validation
- SDK: $sdkVersion
- Runtime: Windows x64, self-contained, $selectedLayout, untrimmed, ReadyToRun disabled
- Portable debug symbols: omitted to avoid disclosing canonical source paths
- Restore/build: passed with warnings treated as errors
- Tests: $($testSummary.Passed) passed, $($testSummary.Failed) failed, $($testSummary.Skipped) skipped; TRX gate requires at least $minimumTests
- NuGet vulnerability audit: passed
- Application launch smoke: $(if ($SkipAppLaunchSmoke) { 'skipped by explicit switch' } else { 'passed' })
- yt-dlp version smoke: passed
- yt-dlp metadata simulation: $(if ($MetadataSmokeUrl) { 'passed' } else { 'not requested' })
- FFmpeg/FFprobe version smoke: $(if ($SkipFfmpegExecutionSmoke) { 'skipped by explicit switch' } else { 'passed' })
- Single-file: $($singleMetrics.DirectoryBytes) bytes; cold $($singleMetrics.ColdMilliseconds) ms; warm median $($singleMetrics.WarmMedianMilliseconds) ms; initialized working set $($singleMetrics.InitializedWorkingSetBytes) bytes
- Multi-file: $($multiMetrics.DirectoryBytes) bytes; cold $($multiMetrics.ColdMilliseconds) ms; warm median $($multiMetrics.WarmMedianMilliseconds) ms; initialized working set $($multiMetrics.InitializedWorkingSetBytes) bytes
- Candidate ZIP sizes: single-file $singleZipBytes bytes; multi-file $multiZipBytes bytes
- Layout decision: multi-file is selected only when its five-launch warm median is at least 15% faster; otherwise single-file is selected
- Portable ZIP: $zipBytes bytes
$dependencyReport
"@
    $report | Set-Content -LiteralPath (Join-Path $packageRoot 'BUILD_REPORT.md') -Encoding utf8

    $promotionRoot = Join-Path $stagingRoot 'promotion'
    New-Item -ItemType Directory -Path $promotionRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $packageRoot '*') -Destination $promotionRoot -Recurse -Force
    Copy-Item -LiteralPath $zipProbe -Destination (Join-Path $promotionRoot $zipName)
    Copy-Item -LiteralPath (Join-Path $packageRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $promotionRoot 'THIRD_PARTY_NOTICES.md') -Force
    Copy-Item -LiteralPath (Join-Path $packageRoot 'RELEASE_NOTES.md') -Destination (Join-Path $promotionRoot 'RELEASE_NOTES.md') -Force
    Copy-Item -LiteralPath (Join-Path $packageRoot 'BUILD_REPORT.md') -Destination (Join-Path $promotionRoot 'BUILD_REPORT.md') -Force

    $hashFiles = @(Get-ChildItem -LiteralPath $promotionRoot -File -Recurse | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object FullName)
    $promotionBoundary = [IO.Path]::GetFullPath($promotionRoot).TrimEnd('\') + '\'
    $hashLines = foreach ($file in $hashFiles) {
        $fullName = [IO.Path]::GetFullPath($file.FullName)
        if (-not $fullName.StartsWith($promotionBoundary, [StringComparison]::OrdinalIgnoreCase)) { throw "Checksum input escaped promotion root: $fullName" }
        $relative = $fullName.Substring($promotionBoundary.Length).Replace('\', '/')
        "$((Get-FileHash -LiteralPath $fullName -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
    }
    $hashLines | Set-Content -LiteralPath (Join-Path $promotionRoot 'SHA256SUMS.txt') -Encoding ascii

    $backupRoot = $releaseRoot + '.backup-' + [Guid]::NewGuid().ToString('N')
    $hadExistingRelease = Test-Path -LiteralPath $releaseRoot
    if ($hadExistingRelease) { Move-Item -LiteralPath $releaseRoot -Destination $backupRoot }
    try {
        Move-Item -LiteralPath $promotionRoot -Destination $releaseRoot
        if ($hadExistingRelease) { Remove-OwnedArtifactDirectory $backupRoot }
    }
    catch {
        if (Test-Path -LiteralPath $releaseRoot) { Remove-OwnedArtifactDirectory $releaseRoot }
        if ($hadExistingRelease -and (Test-Path -LiteralPath $backupRoot)) { Move-Item -LiteralPath $backupRoot -Destination $releaseRoot }
        throw
    }
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $stagingRoot) { Remove-OwnedArtifactDirectory $stagingRoot }
}

Write-Host "Release created: $releaseRoot"
