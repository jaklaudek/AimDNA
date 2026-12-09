@echo off
REM AimDNA — wspólny start loggera (tray) + dashboard Web
REM Zawsze (chyba że: Start-AimDNA.bat -SkipBuild):
REM   1) go build go-parser\mysz-demo-parser.exe  (paint kit / WeaponSkinUsages)
REM   2) dotnet publish → %LOCALAPPDATA%\AimDNA\logger\  (kopiuje parser obok exe)
REM   3) sesja Steam GC: -GcLogin pyta o hasło w PowerShell (SecureString → --password-env; nie na argv)
REM      Steam Guard (jeśli jest) — wpisz w tej samej konsoli; potem dema po zamknięciu CS2
REM   4) start loggera + Web :5013
REM
REM Przykłady:
REM   Start-AimDNA.bat
REM   Start-AimDNA.bat -SkipBuild
REM   Start-AimDNA.bat -GcLogin   ^(konto CS2, gra zamknięta^)
set "SCRIPT=%~dp0AimDNA.Starter\scripts\Start-AimDNA.ps1"
if not exist "%SCRIPT%" (
  echo Nie znaleziono: %SCRIPT%
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
if errorlevel 1 (
  echo.
  echo Start nieudany. Kod: %ERRORLEVEL%
  pause
  exit /b %ERRORLEVEL%
)
