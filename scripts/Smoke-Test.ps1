[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$ReleaseDirectory,
    [string]$ExpectedVersion,
    [switch]$SkipAppLaunch,
    [switch]$SkipFfmpegExecution,
    [string]$MetadataSmokeUrl,
    [string]$DataRoot
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    $propsPath = Join-Path (Join-Path $PSScriptRoot '..') 'Directory.Build.props'
    if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) { throw 'ExpectedVersion was not supplied and Directory.Build.props is missing.' }
    $versionProps = [xml](Get-Content -LiteralPath $propsPath -Raw)
    $ExpectedVersion = [string](@($versionProps.Project.PropertyGroup.Version)[0])
    if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) { throw 'Directory.Build.props does not define Version.' }
}
$release = [IO.Path]::GetFullPath($ReleaseDirectory)
$app = Join-Path $release 'FastLoad.exe'
$tools = Join-Path $release 'tools'

function Invoke-Native([string]$FilePath, [string[]]$Arguments) {
    $priorPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = & $FilePath @Arguments 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $priorPreference }
    if ($exitCode -ne 0) { throw "Smoke command failed ($exitCode): $FilePath" }
    return $output
}

foreach ($required in $app, (Join-Path $tools 'yt-dlp.exe'), (Join-Path $tools 'ffmpeg.exe'), (Join-Path $tools 'ffprobe.exe'), (Join-Path $tools 'deno.exe')) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Release file is missing: $required" }
}

$versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($app)
if (-not $versionInfo.ProductVersion -or -not $versionInfo.ProductVersion.StartsWith($ExpectedVersion, [StringComparison]::OrdinalIgnoreCase)) {
    throw "FastLoad product version '$($versionInfo.ProductVersion)' does not match expected version '$ExpectedVersion'."
}

$ytVersion = (Invoke-Native (Join-Path $tools 'yt-dlp.exe') @('--version') | Select-Object -First 1)
if (-not $ytVersion) { throw 'Bundled yt-dlp returned no version information.' }
$denoVersion = (Invoke-Native (Join-Path $tools 'deno.exe') @('--version') | Select-Object -First 1)
if (-not $denoVersion) { throw 'Bundled Deno returned no version information.' }
$metadataResult = 'not requested'
if ($MetadataSmokeUrl) {
    $metadataUri = $null
    if (-not [Uri]::TryCreate($MetadataSmokeUrl, [UriKind]::Absolute, [ref]$metadataUri) -or
        $metadataUri.Scheme -ne 'https' -or
        $metadataUri.Host -notin @('youtube.com', 'www.youtube.com', 'm.youtube.com', 'youtu.be')) {
        throw 'MetadataSmokeUrl must be an HTTPS YouTube URL for content authorized for this validation.'
    }
    $metadata = Invoke-Native (Join-Path $tools 'yt-dlp.exe') @('--no-config','--no-playlist','--simulate','--skip-download','--print','%(id)s', '--', $MetadataSmokeUrl)
    if (-not ($metadata | Select-Object -First 1)) { throw 'Bundled yt-dlp metadata smoke returned no media identifier.' }
    $metadataResult = 'passed'
}
$ffmpegVersion = 'not executed'
$ffprobeVersion = 'not executed'
if (-not $SkipFfmpegExecution) {
    $ffmpegVersion = (Invoke-Native (Join-Path $tools 'ffmpeg.exe') @('-version') | Select-Object -First 1)
    $ffprobeVersion = (Invoke-Native (Join-Path $tools 'ffprobe.exe') @('-version') | Select-Object -First 1)
    if (-not $ffmpegVersion -or -not $ffprobeVersion) { throw 'A bundled FFmpeg tool returned no version information.' }
    $encoders = Invoke-Native (Join-Path $tools 'ffmpeg.exe') @('-hide_banner', '-encoders')
    if (($encoders -join "`n") -notmatch '\blibmp3lame\b') { throw 'Bundled FFmpeg does not expose the required libmp3lame MP3 encoder.' }
}

if (-not $SkipAppLaunch) {
    $priorDataRoot = $env:FASTLOAD_DATA_ROOT
    if ($DataRoot) {
        $resolvedDataRoot = [IO.Path]::GetFullPath($DataRoot)
        New-Item -ItemType Directory -Path $resolvedDataRoot -Force | Out-Null
        $env:FASTLOAD_DATA_ROOT = $resolvedDataRoot
    }
    $process = Start-Process -FilePath $app -WorkingDirectory $release -PassThru
    try {
        Start-Sleep -Seconds 3
        $process.Refresh()
        if ($process.HasExited) { throw "FastLoad exited during startup with code $($process.ExitCode)." }
        if ($process.MainWindowHandle -eq 0) { throw 'FastLoad remained alive but did not create a main window.' }
        if ($DataRoot) {
            $pointerDeadline = [DateTime]::UtcNow.AddMinutes(3)
            $pointerPath = Join-Path $resolvedDataRoot 'runtime\current.json'
            while (-not (Test-Path -LiteralPath $pointerPath -PathType Leaf) -and [DateTime]::UtcNow -lt $pointerDeadline) {
                Start-Sleep -Milliseconds 250
                $process.Refresh()
                if ($process.HasExited) { throw "FastLoad exited while preparing its private runtime with code $($process.ExitCode)." }
            }
            if (-not (Test-Path -LiteralPath $pointerPath -PathType Leaf)) {
                $engineLog = Join-Path $resolvedDataRoot 'logs\engine.log'
                $detail = if (Test-Path -LiteralPath $engineLog) { (Get-Content -LiteralPath $engineLog -Tail 5) -join ' ' } else { 'No engine error log was written.' }
                throw "FastLoad did not finish preparing its verified runtime within three minutes. $detail"
            }
        }
        if (-not $process.CloseMainWindow()) { throw 'FastLoad did not accept a normal window-close request.' }
        if (-not $process.WaitForExit(5000)) { throw 'FastLoad did not close cleanly within five seconds.' }
        if ($process.ExitCode -ne 0) { throw "FastLoad closed with exit code $($process.ExitCode)." }
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
        $process.Dispose()
        $env:FASTLOAD_DATA_ROOT = $priorDataRoot
    }
    if ($DataRoot) {
        $pointerPath = Join-Path $resolvedDataRoot 'runtime\current.json'
        if (-not (Test-Path -LiteralPath $pointerPath -PathType Leaf)) { throw 'FastLoad did not create its verified runtime pointer.' }
        $pointer = Get-Content -LiteralPath $pointerPath -Raw | ConvertFrom-Json
        $privateRoot = Join-Path (Join-Path $resolvedDataRoot 'runtime') $pointer.directoryName
        $privateManifestPath = Join-Path $privateRoot 'runtime-manifest.json'
        if (-not (Test-Path -LiteralPath $privateManifestPath -PathType Leaf)) { throw 'FastLoad did not retain its private runtime manifest.' }
        $privateManifest = Get-Content -LiteralPath $privateManifestPath -Raw | ConvertFrom-Json
        foreach ($entry in $privateManifest.files) {
            $file = Join-Path $privateRoot ($entry.path -replace '/', '\')
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Extracted runtime file missing: $file" }
            if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Extracted runtime hash mismatch: $file" }
        }
    }
}

Write-Host "yt-dlp: $ytVersion"
Write-Host "Deno: $denoVersion"
Write-Host "yt-dlp metadata simulation: $metadataResult"
Write-Host "FFmpeg: $ffmpegVersion"
Write-Host "FFprobe: $ffprobeVersion"
Write-Host 'Release smoke test passed.'
