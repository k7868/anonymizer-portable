param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$Version = "",
    [string]$ManifestUrl = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root "src/AnonymizerPortable.Desktop/AnonymizerPortable.Desktop.csproj"
$output = Join-Path $root "dist/AnonymizerPortable-$Runtime"

$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $dotnet = "dotnet"
}

$versionArgs = @()
if ($Version -ne "") {
    $versionArgs += "-p:Version=$Version"
}
if ($ManifestUrl -ne "") {
    $versionArgs += "-p:UpdateManifestUrl=$ManifestUrl"
}

Write-Host "Publishing portable build ($Runtime)..."
& $dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output `
    @versionArgs

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$targetConfig = Join-Path $output "update-config.json"
if ($ManifestUrl -ne "") {
    $config = "{`"manifestUrl`": `"$ManifestUrl`", `"autoCheck`": true }"
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($targetConfig, $config, $utf8NoBom)
    Write-Host "Update manifest URL: $ManifestUrl"
} else {
    $sourceConfig = Join-Path $root "update-config.json"
    if (Test-Path -LiteralPath $sourceConfig) {
        Copy-Item -LiteralPath $sourceConfig -Destination $targetConfig -Force
        Write-Host "Copied update-config.json"
    }
}

Write-Host "Done: $output"
