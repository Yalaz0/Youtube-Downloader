[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$manifestPath = Join-Path $repoRoot 'vendor\manifest.json'
$cacheDirectory = Join-Path $repoRoot 'vendor\cache'
$runtimeDirectory = Join-Path $repoRoot 'vendor\runtime'
$toolsDirectory = Join-Path $runtimeDirectory 'tools'
$licenseDirectory = Join-Path $repoRoot 'vendor\licenses'

function Assert-ChildPath([string]$Path, [string]$Parent) {
    $resolvedPath = [IO.Path]::GetFullPath($Path)
    $resolvedParent = [IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\'
    if (-not $resolvedPath.StartsWith($resolvedParent, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing operation outside '$Parent': '$Path'"
    }
}

function Remove-OwnedDirectory([string]$Path, [string]$Parent) {
    Assert-ChildPath $Path $Parent
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to remove reparse point '$Path'."
        }
        Remove-Item -LiteralPath $Path -Recurse -Force
    }
}

function Get-VerifiedDownload([pscustomobject]$Entry) {
    $extension = if ($Entry.kind -eq 'archive') { '.zip' } else { '.exe' }
    $cachePath = Join-Path $cacheDirectory ($Entry.name.ToLowerInvariant() + '-' + $Entry.version + $extension)
    $expected = $Entry.sha256.ToLowerInvariant()
    if ($expected -notmatch '^[0-9a-f]{64}$') { throw "Invalid SHA-256 in manifest for $($Entry.name)." }

    if ($Force -and (Test-Path -LiteralPath $cachePath)) { Remove-Item -LiteralPath $cachePath -Force }
    if (-not (Test-Path -LiteralPath $cachePath)) {
        if ($Offline) { throw "Pinned dependency cache is missing in offline verification mode: $cachePath" }
        Write-Host "Downloading pinned $($Entry.name) $($Entry.version)..."
        $partial = $cachePath + '.download'
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        Invoke-WebRequest -Uri $Entry.downloadUrl -OutFile $partial -UseBasicParsing
        Move-Item -LiteralPath $partial -Destination $cachePath
    }

    $actual = (Get-FileHash -LiteralPath $cachePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "SHA-256 mismatch for $($Entry.name): expected $expected, got $actual."
    }
    return $cachePath
}

if (-not (Test-Path -LiteralPath $manifestPath)) { throw "Missing dependency manifest: $manifestPath" }
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.binaries.Count -ne 3) { throw 'Unsupported or incomplete vendor manifest.' }

New-Item -ItemType Directory -Path $cacheDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null

foreach ($license in $manifest.licenseFiles) {
    $destination = Join-Path $licenseDirectory $license.target
    $partial = $destination + '.download'
    if ($Force -or -not (Test-Path -LiteralPath $destination)) {
        if ($Offline) { throw "Pinned license is missing in offline verification mode: $destination" }
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        Invoke-WebRequest -Uri $license.url -OutFile $partial -UseBasicParsing
        Move-Item -LiteralPath $partial -Destination $destination -Force
    }
    $actual = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $license.sha256.ToLowerInvariant()) { throw "SHA-256 mismatch for license file $($license.target)." }
}

$stagingDirectory = Join-Path $runtimeDirectory ('staging-' + [Guid]::NewGuid().ToString('N'))
Assert-ChildPath $stagingDirectory $runtimeDirectory
New-Item -ItemType Directory -Path (Join-Path $stagingDirectory 'tools') -Force | Out-Null

try {
    foreach ($entry in $manifest.binaries) {
        $download = Get-VerifiedDownload $entry
        if ($entry.kind -eq 'file') {
            Copy-Item -LiteralPath $download -Destination (Join-Path $stagingDirectory $entry.targetRuntimePath)
            continue
        }

        $extractDirectory = Join-Path $stagingDirectory ('extract-' + $entry.name.ToLowerInvariant())
        Expand-Archive -LiteralPath $download -DestinationPath $extractDirectory
        foreach ($fileName in $entry.includedFiles) {
            $matches = @(Get-ChildItem -LiteralPath $extractDirectory -Recurse -File -Filter $fileName)
            if ($matches.Count -ne 1) { throw "Expected one '$fileName' in $($entry.name) archive; found $($matches.Count)." }
            Copy-Item -LiteralPath $matches[0].FullName -Destination (Join-Path (Join-Path $stagingDirectory 'tools') $fileName)
        }

        foreach ($notice in Get-ChildItem -LiteralPath $extractDirectory -Recurse -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|README)(\..*)?$' }) {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenseDirectory ($entry.name + "-bundled-" + $notice.Name)) -Force
        }
        Remove-OwnedDirectory $extractDirectory $stagingDirectory
    }

    foreach ($required in 'yt-dlp.exe','ffmpeg.exe','ffprobe.exe','deno.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path (Join-Path $stagingDirectory 'tools') $required))) {
            throw "Dependency staging did not produce tools\$required."
        }
    }

    if (Test-Path -LiteralPath $toolsDirectory) { Remove-OwnedDirectory $toolsDirectory $runtimeDirectory }
    New-Item -ItemType Directory -Path $runtimeDirectory -Force | Out-Null
    Move-Item -LiteralPath (Join-Path $stagingDirectory 'tools') -Destination $toolsDirectory
}
finally {
    if (Test-Path -LiteralPath $stagingDirectory) { Remove-OwnedDirectory $stagingDirectory $runtimeDirectory }
}

Write-Host "Verified tools staged at $toolsDirectory"
