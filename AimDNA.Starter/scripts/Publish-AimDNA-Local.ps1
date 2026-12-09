#Requires -Version 5.1
<#
.SYNOPSIS
  Publikuje logger AimDNA poza Downloads (mniej heurystyk Defender / Mark-of-the-Web).

.DESCRIPTION
  Cel: %LOCALAPPDATA%\AimDNA\logger\
  Framework-dependent win-x64 (wymaga .NET Desktop Runtime).
  Nie podpisuje Authenticode (self-signed zwykle nie pomaga na Defender — patrz raport).
#>
[CmdletBinding()]
param(
    [ValidateSet("framework", "self-contained")]
    [string]$Mode = "framework",
    # Gdy Start-AimDNA.ps1 już zbudował parser — unikaj drugiego go build.
    [switch]$SkipGoBuild
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$OutDir = Join-Path $env:LOCALAPPDATA "AimDNA\logger"
$Proj = Join-Path $Root "AimDNA.Starter.csproj"
$GoDir = Join-Path $Root "go-parser"
$GoExe = Join-Path $GoDir "mysz-demo-parser.exe"

if (-not (Test-Path $Proj)) {
    throw "Brak $Proj"
}

Write-Host "Publikacja AimDNA logger → $OutDir ($Mode)"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

if (-not $SkipGoBuild) {
    $goMain = Join-Path $GoDir "main.go"
    if (Test-Path $goMain) {
        $goCmd = Get-Command go -ErrorAction SilentlyContinue
        if ($goCmd) {
            Write-Host "go build → go-parser\mysz-demo-parser.exe…"
            Push-Location $GoDir
            try {
                & go build -o "mysz-demo-parser.exe" .
                if ($LASTEXITCODE -ne 0) { throw "go build failed ($LASTEXITCODE)" }
            } finally {
                Pop-Location
            }
        } elseif (-not (Test-Path $GoExe)) {
            throw "Brak 'go' w PATH i brak $GoExe"
        } else {
            Write-Warning "Brak 'go' w PATH — publish użyje istniejącego mysz-demo-parser.exe"
        }
    }
}

$args = @(
    "publish", $Proj,
    "-c", "Release",
    "-r", "win-x64",
    "-o", $OutDir,
    "/p:DebugType=None",
    "/p:DebugSymbols=false"
)

if ($Mode -eq "self-contained") {
    $args += @("--self-contained", "true")
} else {
    $args += @("--self-contained", "false")
}

& dotnet @args
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $OutDir "AimDNA.Starter.exe"
if (-not (Test-Path $exe)) { throw "Brak $exe po publish" }

$publishedParser = Join-Path $OutDir "go-parser\mysz-demo-parser.exe"
if (-not (Test-Path $publishedParser)) {
    Write-Warning "Brak $publishedParser po publish — csproj kopiuje exe tylko gdy istnieje go-parser\mysz-demo-parser.exe"
} else {
    $pp = Get-Item $publishedParser
    Write-Host ("Parser w publish: {0:yyyy-MM-dd HH:mm:ss} ({1} MB)" -f $pp.LastWriteTime, [math]::Round($pp.Length / 1MB, 1))
}

# Usuń Mark-of-the-Web jeśli kiedyś skopiowano z Internetu/Downloads
Unblock-File -Path (Join-Path $OutDir "*") -ErrorAction SilentlyContinue

Write-Host "OK: $exe"
Write-Host "Uruchom: Start-Process `"$exe`"  albo  .\scripts\Start-AimDNA.ps1"
Write-Host "Zalecane: .\scripts\Add-AimDNA-DefenderExclusion.ps1 (UAC)"
