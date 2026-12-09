#Requires -Version 5.1
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $Root "AimDNA.Starter.csproj"))) {
    throw "Cannot find AimDNA.Starter.csproj from $Root"
}

$OutDir = Join-Path $Root "publish\logger-only"

Write-Host "Publishing logger-only to $OutDir ..."
if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }

dotnet publish (Join-Path $Root "AimDNA.Starter.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -o $OutDir `
    /p:LoggerOnly=true

$goParser = Join-Path $OutDir "go-parser"
if (Test-Path $goParser) { Remove-Item -Recurse -Force $goParser }

$distro = Join-Path $Root "distro\logger-only"
Copy-Item (Join-Path $distro "README.pl.md") (Join-Path $OutDir "README.pl.md") -Force
Copy-Item (Join-Path $distro "settings.example.json") (Join-Path $OutDir "settings.example.json") -Force

$stamp = Get-Date -Format "yyyyMMdd"
$zipName = "AimDNA-LoggerOnly-$stamp.zip"
$downloadsZip = Join-Path $env:USERPROFILE "Downloads\$zipName"

if (Test-Path $downloadsZip) { Remove-Item -Force $downloadsZip }

Compress-Archive -Path (Join-Path $OutDir "*") -DestinationPath $downloadsZip -Force

Write-Host "OK: $downloadsZip"
