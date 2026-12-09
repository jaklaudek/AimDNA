#Requires -Version 5.1
<#
.SYNOPSIS
  Dodaje wykluczenia Microsoft Defender dla lokalnej pracy nad AimDNA (praca dyplomowa).

.DESCRIPTION
  Nie wyłącza Defendera. Tylko ExclusionPath dla folderów projektu / publikacji.
  Wymaga zatwierdzenia UAC (administrator).
  Celowo BEZ -EncodedCommand (to właśnie często daje Trojan:Win32/PowExcEnv).

.EXAMPLE
  # PPM → „Uruchom za pomocą programu PowerShell” albo:
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Add-AimDNA-DefenderExclusion.ps1
#>
[CmdletBinding()]
param(
    [switch]$WhatIf
)

$ErrorActionPreference = "Stop"

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdmin)) {
    Write-Host "Potrzebne uprawnienia administratora (UAC). Otwieram podniesioną sesję…"
    $arg = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($WhatIf) { $arg += " -WhatIf" }
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList $arg | Out-Null
    exit 0
}

$StarterDir = Split-Path -Parent $PSScriptRoot
$RepoRoot = Split-Path -Parent $StarterDir
$paths = @(
    (Join-Path $env:LOCALAPPDATA "AimDNA"),
    $StarterDir,
    (Join-Path $RepoRoot "AimDNA.Starter.Web"),
    (Join-Path $RepoRoot "AimDNA.Ingest.Core")
) | Select-Object -Unique

Write-Host "=== AimDNA — wykluczenia Microsoft Defender ==="
Write-Host "To NIE wyłącza ochrony — tylko pomija skan tych folderów."
Write-Host ""

foreach ($path in $paths) {
    if (-not (Test-Path $path)) {
        Write-Host "[pomijam — brak folderu] $path"
        continue
    }
    if ($WhatIf) {
        Write-Host "[WhatIf] Add-MpPreference -ExclusionPath $path"
        continue
    }
    try {
        Add-MpPreference -ExclusionPath $path -ErrorAction Stop
        Write-Host "[OK] ExclusionPath: $path"
    } catch {
        Write-Warning "Nie udało się dodać $path : $_"
    }
}

Write-Host ""
Write-Host "Sprawdź w: Zabezpieczenia Windows → Ochrona przed wirusami → Wykluczenia."
Write-Host "Aby usunąć: Remove-MpPreference -ExclusionPath '<ścieżka>' (jako admin)."
Write-Host ""
Write-Host "Naciśnij Enter, aby zamknąć…"
[void][Console]::ReadLine()
