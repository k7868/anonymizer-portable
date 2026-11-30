param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Repo,
    [string]$Notes = "",
    [string]$Runtime = "win-x64",
    [switch]$NoBuild,
    [switch]$NoGitHub
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$manifestUrl = "https://github.com/$Repo/releases/latest/download/update.json"
$dist = Join-Path $root "dist/AnonymizerPortable-$Runtime"
$exe = Join-Path $dist "AnonymizerPortable.exe"

if (-not $NoBuild) {
    & (Join-Path $root "build-portable.ps1") -Runtime $Runtime -Version $Version -ManifestUrl $manifestUrl
    if ($LASTEXITCODE -ne 0) {
        throw "build-portable.ps1 failed"
    }
}

if (-not (Test-Path -LiteralPath $exe)) {
    throw "Executable not found: $exe"
}

$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$assetName = "AnonymizerPortable-$Version-$Runtime.exe"
$downloadUrl = "https://github.com/$Repo/releases/download/v$Version/$assetName"

$manifest = [ordered]@{
    version   = $Version
    url       = $downloadUrl
    sha256    = $hash
    notes     = $Notes
    mandatory = $false
} | ConvertTo-Json

$manifestPath = Join-Path $root "update.json"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($manifestPath, $manifest, $utf8NoBom)

Write-Host ""
Write-Host "Manifest: $manifestPath"
Write-Host "SHA-256:  $hash"
Write-Host "Download: $downloadUrl"

if (-not $NoGitHub) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "GitHub CLI (gh) not found. Install it from https://cli.github.com/ and run: gh auth login"
    }

    $assetPath = Join-Path $root "dist/$assetName"
    Copy-Item -LiteralPath $exe -Destination $assetPath -Force

    & gh release create "v$Version" $assetPath $manifestPath --repo $Repo --title "v$Version" --notes $Notes
    if ($LASTEXITCODE -ne 0) {
        throw "gh release create failed"
    }

    Write-Host "Release published: https://github.com/$Repo/releases/tag/v$Version"
}

Write-Host "Done."
