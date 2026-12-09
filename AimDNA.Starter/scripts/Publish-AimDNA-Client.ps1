#Requires -Version 5.1
<#
.SYNOPSIS
  Publikuje pełną paczkę kliencką AimDNA (logger + Web dashboard) do rozpakowania/uruchomienia
  u znajomego: logger\, web\, Start-AimDNA-Client.bat, Start-Logger.bat, README.pl.md.

.DESCRIPTION
  Framework-dependent win-x64 (wymaga .NET 10 Desktop Runtime + ASP.NET Core Runtime 10 — patrz
  distro\client\README.pl.md). Pakuje też go-parser\mysz-demo-parser.exe (jeśli zbudowany) oraz
  gamestate_integration_mysz.cfg.
#>
[CmdletBinding()]
param(
    [switch]$SkipGoBuild
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$LoggerProj = Join-Path $Root "AimDNA.Starter.csproj"
$WebProj = Join-Path $Root "..\AimDNA.Starter.Web\AimDNA.Starter.Web.csproj"
$GoDir = Join-Path $Root "go-parser"
$GoExe = Join-Path $GoDir "mysz-demo-parser.exe"
$Distro = Join-Path $Root "distro\client"
$OutDir = Join-Path $Root "publish\client"

if (-not (Test-Path $LoggerProj)) { throw "Brak $LoggerProj" }
if (-not (Test-Path $WebProj)) { throw "Brak $WebProj" }

Write-Host "Publikacja paczki klienckiej AimDNA -> $OutDir"
if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

if (-not $SkipGoBuild) {
    $goMain = Join-Path $GoDir "main.go"
    if (Test-Path $goMain) {
        $goCmd = Get-Command go -ErrorAction SilentlyContinue
        if ($goCmd) {
            Write-Host "go build -> go-parser\mysz-demo-parser.exe..."
            Push-Location $GoDir
            try {
                & go build -o "mysz-demo-parser.exe" .
                if ($LASTEXITCODE -ne 0) { throw "go build failed ($LASTEXITCODE)" }
            } finally {
                Pop-Location
            }
        } elseif (-not (Test-Path $GoExe)) {
            Write-Warning "Brak 'go' w PATH i brak $GoExe — paczka pojedzie bez parsera demo."
        }
    }
}

$LoggerOut = Join-Path $OutDir "logger"
$WebOut = Join-Path $OutDir "web"

Write-Host "dotnet publish logger (win-x64, framework-dependent) -> $LoggerOut"
dotnet publish $LoggerProj -c Release -r win-x64 --self-contained false -o $LoggerOut `
    /p:DebugType=None /p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (logger) failed ($LASTEXITCODE)" }

Write-Host "dotnet publish web (win-x64, framework-dependent) -> $WebOut"
dotnet publish $WebProj -c Release -r win-x64 --self-contained false -o $WebOut `
    /p:DebugType=None /p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (web) failed ($LASTEXITCODE)" }

$loggerExe = Join-Path $LoggerOut "AimDNA.Starter.exe"
if (-not (Test-Path $loggerExe)) { throw "Brak $loggerExe po publish" }
$webExe = Join-Path $WebOut "AimDNA.Starter.Web.exe"
if (-not (Test-Path $webExe)) { throw "Brak $webExe po publish" }
$webWwwroot = Join-Path $WebOut "wwwroot"
if (-not (Test-Path $webWwwroot)) { throw "Brak $webWwwroot po publish — dashboard byłby bez CSS/audio" }

$audioCount = (Get-ChildItem (Join-Path $webWwwroot "audio\music") -Filter *.mp3 -ErrorAction SilentlyContinue).Count
Write-Host ("Opublikowano web\wwwroot (audio: {0} plików mp3)" -f $audioCount)

# Paczka dla znajomego: czyścimy lokalne ścieżki z appsettings.json.
$webAppSettings = Join-Path $WebOut "appsettings.json"
if (Test-Path $webAppSettings) {
    $json = Get-Content $webAppSettings -Raw | ConvertFrom-Json
    $json.ReportsDirectory = ""
    $json.FeaturesDataDirectory = ""
    $json | ConvertTo-Json -Depth 10 | Set-Content -Path $webAppSettings -Encoding UTF8
}

if (Test-Path $GoExe) {
    New-Item -ItemType Directory -Force -Path (Join-Path $LoggerOut "go-parser") | Out-Null
    Copy-Item $GoExe (Join-Path $LoggerOut "go-parser\mysz-demo-parser.exe") -Force
}

$gsiSrc = Join-Path $Root "gamestate_integration_mysz.cfg"
if (Test-Path $gsiSrc) {
    Copy-Item $gsiSrc (Join-Path $LoggerOut "gamestate_integration_mysz.cfg") -Force
}

Copy-Item (Join-Path $Distro "Start-AimDNA-Client.bat") (Join-Path $OutDir "Start-AimDNA-Client.bat") -Force
Copy-Item (Join-Path $Distro "README.pl.md") (Join-Path $OutDir "README.pl.md") -Force

$startLogger = Join-Path $OutDir "Start-Logger.bat"
@"
@echo off
cd /d "%~dp0"
start "" "%~dp0logger\AimDNA.Starter.exe"
"@ | Set-Content -Path $startLogger -Encoding ASCII

Unblock-File -Path (Join-Path $OutDir "*") -ErrorAction SilentlyContinue
Get-ChildItem $OutDir -Recurse -File | Unblock-File -ErrorAction SilentlyContinue

$stamp = Get-Date -Format "yyyyMMdd"
$zipName = "AimDNA-Client-$stamp.zip"
$downloadsZip = Join-Path $env:USERPROFILE "Downloads\$zipName"
if (Test-Path $downloadsZip) { Remove-Item -Force $downloadsZip }
Compress-Archive -Path (Join-Path $OutDir "*") -DestinationPath $downloadsZip -Force

Write-Host ""
Write-Host "OK: $downloadsZip"
Write-Host "Rozpakuj u znajomego poza folderem Downloads i uruchom Start-AimDNA-Client.bat"
