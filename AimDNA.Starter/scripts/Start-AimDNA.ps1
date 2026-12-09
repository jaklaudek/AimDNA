#Requires -Version 5.1
<#
.SYNOPSIS
  Uruchamia AimDNA: tray logger + dashboard Web (bez blokowania loggera).

.DESCRIPTION
  Zawsze (chyba że -SkipBuild):
  - zabija wiszące procesy AimDNA.Starter,
  - buduje Go parser (`go-parser/mysz-demo-parser.exe`, m.in. paint kit),
  - buduje/publikuje aktualne źródła z AimDNA.Starter do %LOCALAPPDATA%\AimDNA\logger\,
  - startuje ten świeży publish (nie stary bin z przed redesignu).

  Web: jeśli localhost:5013 nie odpowiada — `dotnet build` + `dotnet run` z AimDNA.Starter.Web
  (wwwroot: maps.json / dash.js / radary — bez osobnego publish; świeże assety po buildu Web).

.PARAMETER NoBrowser
  Nie otwieraj przeglądarki po starcie.

.PARAMETER LoggerOnly
  Tylko logger (bez Web).

.PARAMETER WebOnly
  Tylko Web (bez loggera).

.PARAMETER SkipBuild
  Nie przebudowuj / nie nadpisuj publish — tylko start (lub „już działa”).
  Domyślnie WYŁĄCZONE: każdy start przez bat bierze świeży kod.

.PARAMETER RestartWeb
  Zabij AimDNA.Starter.Web / dotnet hostujące Web i uruchom ponownie.

.PARAMETER SkipGcCheck
  Nie sprawdzaj sesji Steam GC (demo CDN) przy starcie.

.PARAMETER GcLogin
  Jeśli brak sesji GC — od razu uruchom interaktywne `ingest gc-login`
  (pyta o konto/hasło w tej konsoli; nie zapisuje hasła w skrypcie).

.EXAMPLE
  .\Start-AimDNA.ps1
  .\Start-AimDNA.ps1 -NoBrowser
  ..\Start-AimDNA.bat
#>
[CmdletBinding()]
param(
    [switch]$NoBrowser,
    [switch]$LoggerOnly,
    [switch]$WebOnly,
    [switch]$SkipBuild,
    [switch]$RestartWeb,
    [switch]$SkipGcCheck,
    [switch]$GcLogin
)

$ErrorActionPreference = "Stop"

# scripts\ → AimDNA.Starter → katalog repo
$StarterDir = Split-Path -Parent $PSScriptRoot
$RepoRoot = Split-Path -Parent $StarterDir
$WebDir = Join-Path $RepoRoot "AimDNA.Starter.Web"
$StarterProj = Join-Path $StarterDir "AimDNA.Starter.csproj"
$WebProj = Join-Path $WebDir "AimDNA.Starter.Web.csproj"
$LocalDir = Join-Path $env:LOCALAPPDATA "AimDNA\logger"
$LocalExe = Join-Path $LocalDir "AimDNA.Starter.exe"
$PublishScript = Join-Path $PSScriptRoot "Publish-AimDNA-Local.ps1"
$ReleaseExe = Join-Path $StarterDir "bin\Release\net10.0-windows\AimDNA.Starter.exe"
$DashboardUrl = "http://localhost:5013"
$DashboardOpen = "$DashboardUrl/matches"

if (-not (Test-Path $StarterProj)) {
    throw "Nie znaleziono AimDNA.Starter.csproj obok scripts\ ($StarterProj)."
}

function Test-DashboardUp {
    try {
        Invoke-WebRequest -Uri $DashboardUrl -UseBasicParsing -TimeoutSec 2 | Out-Null
        return $true
    } catch {
        return $false
    }
}

function Get-LoggerProcesses {
    Get-Process -Name "AimDNA.Starter" -ErrorAction SilentlyContinue
}

function Stop-LoggerProcesses {
    $procs = @(Get-LoggerProcesses)
    if ($procs.Count -eq 0) {
        return
    }

    Write-Host "[AimDNA] Zatrzymuję stare procesy loggera ($($procs.Count))…"
    foreach ($p in $procs) {
        $path = $null
        try { $path = $p.Path } catch { }
        Write-Host "  PID $($p.Id)  $($path)"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }

    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and (Get-LoggerProcesses)) {
        Start-Sleep -Milliseconds 200
    }
    if (Get-LoggerProcesses) {
        throw "Nie udało się zamknąć AimDNA.Starter — zamknij tray ręcznie i spróbuj ponownie."
    }
}

function Stop-WebProcesses {
    $web = @(Get-Process -Name "AimDNA.Starter.Web" -ErrorAction SilentlyContinue)
    foreach ($p in $web) {
        Write-Host "[AimDNA] Zatrzymuję Web PID $($p.Id)"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
    # Dotnet host listening on 5013 (best-effort)
    try {
        $conns = Get-NetTCPConnection -LocalPort 5013 -State Listen -ErrorAction SilentlyContinue
        foreach ($c in @($conns)) {
            $pid = $c.OwningProcess
            if ($pid -and $pid -ne 0) {
                $proc = Get-Process -Id $pid -ErrorAction SilentlyContinue
                if ($proc -and $proc.ProcessName -match '^(dotnet|AimDNA\.Starter\.Web)$') {
                    Write-Host "[AimDNA] Zatrzymuję host :5013 PID $pid ($($proc.ProcessName))"
                    Stop-Process -Id $pid -Force -ErrorAction SilentlyContinue
                }
            }
        }
    } catch {
        # Get-NetTCPConnection may require elevation / missing module — ignore
    }
    Start-Sleep -Seconds 1
}

function Build-GoParser {
    $goDir = Join-Path $StarterDir "go-parser"
    $goMain = Join-Path $goDir "main.go"
    $goExe = Join-Path $goDir "mysz-demo-parser.exe"

    if (-not (Test-Path $goMain)) {
        Write-Warning "[AimDNA] Brak go-parser\main.go — pomijam build parsera."
        return
    }

    $goCmd = Get-Command go -ErrorAction SilentlyContinue
    if (-not $goCmd) {
        if (Test-Path $goExe) {
            $existing = Get-Item $goExe
            Write-Warning ("[AimDNA] Brak 'go' w PATH — zostawiam istniejący mysz-demo-parser.exe " +
                "({0:yyyy-MM-dd HH:mm:ss})." -f $existing.LastWriteTime)
            return
        }
        throw "Brak toolchain Go i brak go-parser\mysz-demo-parser.exe. Zainstaluj Go albo zbuduj parser ręcznie."
    }

    Write-Host "[AimDNA] go build → go-parser\mysz-demo-parser.exe (paint kit / WeaponSkinUsages)…"
    Push-Location $goDir
    try {
        & go build -o "mysz-demo-parser.exe" .
        if ($LASTEXITCODE -ne 0) {
            throw "go build failed ($LASTEXITCODE)"
        }
    } finally {
        Pop-Location
    }

    if (-not (Test-Path $goExe)) {
        throw "go build nie utworzył $goExe"
    }

    $built = Get-Item $goExe
    Write-Host ("[AimDNA] Parser OK: {0:yyyy-MM-dd HH:mm:ss} ({1} MB)" -f `
        $built.LastWriteTime, [math]::Round($built.Length / 1MB, 1))
}

function Publish-LoggerFresh {
    Write-Host "[AimDNA] Publish świeżych źródeł → $LocalDir"
    New-Item -ItemType Directory -Force -Path $LocalDir | Out-Null

    Build-GoParser

    if (Test-Path $PublishScript) {
        & $PublishScript -Mode framework -SkipGoBuild
        if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) {
            throw "Publish-AimDNA-Local.ps1 zakończył się kodem $LASTEXITCODE"
        }
    } else {
        & dotnet publish $StarterProj -c Release -r win-x64 --self-contained false -o $LocalDir `
            /p:DebugType=None /p:DebugSymbols=false
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    }

    if (-not (Test-Path $LocalExe)) {
        throw "Brak $LocalExe po publish."
    }

    $dll = Get-Item (Join-Path $LocalDir "AimDNA.Starter.dll")
    Write-Host "[AimDNA] Logger DLL: $($dll.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')) ($([math]::Round($dll.Length/1KB)) KB)"

    $publishedParser = Join-Path $LocalDir "go-parser\mysz-demo-parser.exe"
    if (Test-Path $publishedParser) {
        $pp = Get-Item $publishedParser
        Write-Host ("[AimDNA] Parser w publish: {0:yyyy-MM-dd HH:mm:ss} ({1} MB)" -f `
            $pp.LastWriteTime, [math]::Round($pp.Length / 1MB, 1))
    } else {
        Write-Warning "[AimDNA] Brak go-parser\mysz-demo-parser.exe w $LocalDir — ingest dem nie zadziała."
    }
}

function Resolve-LoggerExe {
    if (Test-Path $LocalExe) {
        return $LocalExe
    }
    if (Test-Path $ReleaseExe) {
        Write-Warning "Brak publish w LocalAppData — start z bin\Release."
        return $ReleaseExe
    }
    $debugExe = Join-Path $StarterDir "bin\Debug\net10.0-windows\AimDNA.Starter.exe"
    if (Test-Path $debugExe) {
        return $debugExe
    }
    return $null
}

function Resolve-IngestExe {
    foreach ($candidate in @(
            $LocalExe,
            (Join-Path $StarterDir "bin\Release\net10.0-windows\AimDNA.Starter.exe"),
            (Join-Path $StarterDir "bin\Debug\net10.0-windows\AimDNA.Starter.exe")
        )) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }
    return $null
}

function Ensure-GcSession {
    if ($SkipGcCheck -or $WebOnly) {
        return
    }

    $exe = Resolve-IngestExe
    if (-not $exe) {
        Write-Warning "[AimDNA] Brak AimDNA.Starter.exe — pomijam sprawdzenie sesji GC (demo CDN)."
        return
    }

    Write-Host "[AimDNA] Sesja GC (konto CS2 → CDN po zamknięciu gry)…"
    & $exe ingest gc-status 2>$null | Out-Host
    if ($LASTEXITCODE -eq 0) {
        Write-Host "[AimDNA] Sesja GC OK — po wyjściu z CS2 dema ściągną się same z CDN."
        return
    }

    Write-Warning "[AimDNA] Brak sesji GC. Jednorazowo zaloguj TO SAMO konto co CS2 (gra musi być zamknięta)."
    Write-Host "  Start-AimDNA.bat -GcLogin"
    Write-Host "  albo: `"$exe`" ingest gc-login --user <konto>"

    $wantLogin = [bool]$GcLogin
    if (-not $wantLogin -and [Environment]::UserInteractive) {
        try {
            $answer = Read-Host "Uruchomić gc-login teraz? (zamknij CS2 najpierw) [t/N]"
            if ($answer -match '^(t|tak|y|yes)$') {
                $wantLogin = $true
            }
        } catch {
            # Non-interactive host — skip prompt.
        }
    }

    if (-not $wantLogin) {
        return
    }

    $cs2 = @(Get-Process -Name "cs2" -ErrorAction SilentlyContinue)
    if ($cs2.Count -gt 0) {
        Write-Warning "[AimDNA] CS2 nadal działa — zamknij grę i uruchom ponownie z -GcLogin (jedna sesja GC na konto)."
        return
    }

    $user = Read-Host "Konto Steam (to samo co CS2)"
    if ([string]::IsNullOrWhiteSpace($user)) {
        Write-Warning "[AimDNA] Anulowano gc-login (puste konto)."
        return
    }

    # WinExe cannot reliably ReadKey from AttachConsole — password from PowerShell SecureString
    # via a short-lived env var (never argv / never logged). Steam Guard still uses the console.
    Write-Host "[AimDNA] gc-login — hasło poniżej (ukryte); Steam Guard w tej konsoli jeśli Steam poprosi."
    $secure = Read-Host "Hasło Steam" -AsSecureString
    if ($null -eq $secure -or $secure.Length -eq 0) {
        Write-Warning "[AimDNA] Anulowano gc-login (puste hasło)."
        return
    }

    $envName = "AIMDNA_GC_PASSWORD"
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    $gcCode = -1
    try {
        Set-Item -Path "Env:$envName" -Value ([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr))
        # Start-Process so WinExe ExitCode is reliable; no stdin redirect — Steam Guard can use the console.
        $p = Start-Process -FilePath $exe `
            -ArgumentList @("ingest", "gc-login", "--user", $user, "--password-env", $envName) `
            -Wait -PassThru -NoNewWindow
        $gcCode = $p.ExitCode
    } finally {
        Remove-Item -Path "Env:$envName" -ErrorAction SilentlyContinue
        if ($bstr -ne [IntPtr]::Zero) {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
        $secure = $null
    }

    if ($gcCode -eq 0) {
        Write-Host "[AimDNA] Sesja GC zapisana (DPAPI). Dalej nic nie robisz — dema po zamknięciu CS2."
    } else {
        Write-Warning "[AimDNA] gc-login nieudane (kod $gcCode). Start i tak kontynuuję."
        Write-Host "  Steam Guard: gdy Steam poprosi o kod — wpisz go w tej konsoli."
        Write-Host "  Ponów: Start-AimDNA.bat -GcLogin   (CS2 zamknięte)"
    }
}

function Start-Logger {
    if (-not $SkipBuild) {
        Stop-LoggerProcesses
        Publish-LoggerFresh
    } elseif (Get-LoggerProcesses) {
        $running = Get-LoggerProcesses | Select-Object -First 1
        $path = $null
        try { $path = $running.Path } catch { }
        Write-Host "[AimDNA] Logger już działa (SkipBuild): PID $($running.Id) $path"
        return
    }

    $exe = Resolve-LoggerExe
    if (-not $exe) {
        Write-Host "[AimDNA] Brak exe — awaryjnie: dotnet run Debug z $StarterProj"
        Start-Process -FilePath "dotnet" -ArgumentList @(
            "run", "--project", $StarterProj, "-c", "Debug", "--no-launch-profile"
        ) -WorkingDirectory $StarterDir -WindowStyle Minimized
        return
    }

    Write-Host "[AimDNA] Start loggera: $exe"
    Start-Process -FilePath $exe
}

function Start-Web {
    if ($RestartWeb) {
        Stop-WebProcesses
    } elseif (Test-DashboardUp) {
        Write-Host "[AimDNA] Dashboard Web już działa ($DashboardUrl) — pomijam drugi start."
        return
    }

    if (-not (Test-Path $WebProj)) {
        throw "Nie znaleziono AimDNA.Starter.Web.csproj ($WebProj)."
    }

    if (-not $SkipBuild) {
        Write-Host "[AimDNA] Build Web (Release)…"
        & dotnet build $WebProj -c Release --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw "dotnet build Web failed ($LASTEXITCODE)" }
    }

    # --no-launch-profile skips launchSettings.json (ASPNETCORE_ENVIRONMENT=Development).
    # Without Development, MatchList hides the "Wymuś wybór gracza (dev)" upload checkbox.
    Write-Host "[AimDNA] Start Web: dotnet run ($WebProj) → $DashboardUrl (Development)"
    $prevEnv = $env:ASPNETCORE_ENVIRONMENT
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    try {
        Start-Process -FilePath "dotnet" -ArgumentList @(
            "run",
            "--project", $WebProj,
            "-c", "Release",
            "--no-launch-profile",
            "--no-build",
            "--urls", $DashboardUrl
        ) -WorkingDirectory $WebDir -WindowStyle Minimized
    } finally {
        if ($null -eq $prevEnv) {
            Remove-Item Env:ASPNETCORE_ENVIRONMENT -ErrorAction SilentlyContinue
        } else {
            $env:ASPNETCORE_ENVIRONMENT = $prevEnv
        }
    }
}

Write-Host "=== AimDNA — wspólny start ==="
Write-Host "Starter: $StarterDir"
Write-Host "Web:     $WebDir"
Write-Host "Publish: $LocalDir"
if ($SkipBuild) {
    Write-Host "Tryb:    SkipBuild (bez przebudowy)"
} else {
    Write-Host "Tryb:    przebudowa + nadpisanie publish (domyślnie)"
}

if (-not $WebOnly) {
    if (-not $SkipBuild) {
        Stop-LoggerProcesses
        Publish-LoggerFresh
        Ensure-GcSession
        $exe = Resolve-LoggerExe
        if (-not $exe) {
            throw "Brak AimDNA.Starter.exe po publish ($LocalDir)."
        }
        Write-Host "[AimDNA] Start loggera: $exe"
        Start-Process -FilePath $exe
    } else {
        Ensure-GcSession
        Start-Logger
    }
}

if (-not $LoggerOnly) {
    Start-Web
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-DashboardUp) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 1
    }
    if (Test-DashboardUp) {
        Write-Host "[AimDNA] Web OK: $DashboardUrl"
    } else {
        Write-Warning "Web nie odpowiedział w 60 s. Sprawdź proces 'dotnet' albo: dotnet run --project `"$WebProj`" --urls $DashboardUrl"
    }
}

if (-not $NoBrowser -and -not $LoggerOnly) {
    if (Test-DashboardUp) {
        Start-Process $DashboardOpen
        Write-Host "[AimDNA] Otwarto przeglądarkę: $DashboardOpen"
    }
}

Write-Host ""
Write-Host "Gotowe. Odpalanie:"
Write-Host "  $(Join-Path $RepoRoot 'Start-AimDNA.bat')"
Write-Host "  .\scripts\Start-AimDNA.ps1"
Write-Host "Szybki restart bez buildu:  .\scripts\Start-AimDNA.ps1 -SkipBuild"
Write-Host "Sesja GC (demo CDN):         .\scripts\Start-AimDNA.ps1 -GcLogin"
