param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Repo,
    [string]$Notes = "",
    [string]$NotesFile = "",
    [string]$Runtime = "win-x64",
    [switch]$NoBuild,
    [switch]$NoGitHub
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# Подробные release notes (markdown) можно взять из файла; $Notes остаётся короткой строкой для update.json
$releaseNotes = $Notes
if ($NotesFile -ne "") {
    $releaseNotes = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesFile), [System.Text.Encoding]::UTF8)
}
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
    $assetPath = Join-Path $root "dist/$assetName"
    Copy-Item -LiteralPath $exe -Destination $assetPath -Force

    # Дополнительные артефакты, собранные build-portable.sh (PACKAGE=1): zip/tar.gz всех платформ и SHA256SUMS
    $extraAssets = @(Get-ChildItem -LiteralPath (Join-Path $root "dist") -File -ErrorAction SilentlyContinue |
        Where-Object {
            ($_.Name -like "AnonymizerPortable-$Version-*.zip") -or
            ($_.Name -like "AnonymizerPortable-$Version-*.tar.gz") -or
            ($_.Name -eq "SHA256SUMS-$Version.txt")
        } | ForEach-Object { $_.FullName })
    if ($extraAssets.Count -gt 0) {
        Write-Host "Extra assets: $($extraAssets.Count)"
    }

    $gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
    if ($gh) {
        & $gh release create "v$Version" $assetPath $manifestPath @extraAssets --repo $Repo --title "v$Version" --notes $releaseNotes
        if ($LASTEXITCODE -ne 0) {
            throw "gh release create failed"
        }
    } else {
        Write-Host "GitHub CLI not found in PATH, using GitHub API..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

        $token = $env:GH_TOKEN
        if (-not $token) {
            $hosts = Join-Path $env:APPDATA "GitHub CLI\hosts.yml"
            if (Test-Path -LiteralPath $hosts) {
                $match = Select-String -LiteralPath $hosts -Pattern 'oauth_token:\s*(\S+)' | Select-Object -First 1
                if ($match) {
                    $token = $match.Matches[0].Groups[1].Value
                }
            }
        }

        if (-not $token) {
            throw "No GitHub token. Install GitHub CLI and run: gh auth login"
        }

        $headers = @{
            Authorization = "token $token"
            "User-Agent"  = "AnonymizerPortable-Release"
        }

        $releaseBody = [ordered]@{
            tag_name   = "v$Version"
            name       = "v$Version"
            body       = $releaseNotes
            draft      = $false
            prerelease = $false
        } | ConvertTo-Json
        $releaseBytes = [System.Text.Encoding]::UTF8.GetBytes($releaseBody)

        $release = Invoke-RestMethod -Method Post `
            -Uri "https://api.github.com/repos/$Repo/releases" `
            -Headers $headers `
            -ContentType "application/json; charset=utf-8" `
            -Body $releaseBytes

        $uploadUrl = $release.upload_url -replace '\{.*$', ''
        Invoke-RestMethod -Method Post -Uri "${uploadUrl}?name=$assetName" `
            -Headers $headers -ContentType "application/octet-stream" -InFile $assetPath | Out-Null
        Invoke-RestMethod -Method Post -Uri "${uploadUrl}?name=update.json" `
            -Headers $headers -ContentType "application/json" -InFile $manifestPath | Out-Null
        foreach ($extra in $extraAssets) {
            $extraName = [System.Uri]::EscapeDataString((Split-Path -Leaf $extra))
            Invoke-RestMethod -Method Post -Uri "${uploadUrl}?name=$extraName" `
                -Headers $headers -ContentType "application/octet-stream" -InFile $extra | Out-Null
        }
    }

    Write-Host "Release published: https://github.com/$Repo/releases/tag/v$Version"
}

Write-Host "Done."
