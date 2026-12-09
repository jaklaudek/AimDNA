@echo off
setlocal EnableExtensions
cd /d "%~dp0"

REM Web (AimDNA.Starter.Web) is framework-dependent net10.0:
REM   Microsoft.NETCore.App + Microsoft.AspNetCore.App
REM Desktop Runtime alone is NOT enough (no AspNetCore shared framework).
REM Logger may still start (self-contained / Desktop) while Web fails silently under /MIN.

set "DOTNET_DIR=%ProgramFiles%\dotnet"
if defined DOTNET_ROOT if exist "%DOTNET_ROOT%\dotnet.exe" set "DOTNET_DIR=%DOTNET_ROOT%"

set "HAS_ASPNET10="
if exist "%DOTNET_DIR%\shared\Microsoft.AspNetCore.App\" (
  for /d %%D in ("%DOTNET_DIR%\shared\Microsoft.AspNetCore.App\10.*") do set "HAS_ASPNET10=1"
)

if not defined HAS_ASPNET10 (
  echo.
  echo ============================================================
  echo  AimDNA Web NIE WYSTARTUJE — brak ASP.NET Core Runtime 10.
  echo ============================================================
  echo.
  echo Zainstalowano Desktop Runtime? To NIE wystarczy.
  echo   Desktop  = Microsoft.NETCore.App + Microsoft.WindowsDesktop.App
  echo   ASP.NET  = Microsoft.NETCore.App + Microsoft.AspNetCore.App  ^<— to potrzebne
  echo.
  echo Pobierz: ASP.NET Core Runtime 10.x  ^(Windows x64^)
  echo   https://dotnet.microsoft.com/download/dotnet/10.0
  echo Albo: winget install Microsoft.DotNet.AspNetCore.10
  echo.
  echo Po instalacji uruchom ponownie ten plik.
  echo Szukany folder:
  echo   %DOTNET_DIR%\shared\Microsoft.AspNetCore.App\10.*
  echo.
  start "" "https://dotnet.microsoft.com/download/dotnet/10.0"
  pause
  exit /b 1
)

if not exist "%~dp0logger\AimDNA.Starter.exe" (
  echo Brak logger\AimDNA.Starter.exe — zla paczka / rozpakowanie.
  pause
  exit /b 1
)
if not exist "%~dp0web\AimDNA.Starter.Web.exe" (
  echo Brak web\AimDNA.Starter.Web.exe — zla paczka / rozpakowanie.
  pause
  exit /b 1
)
if not exist "%~dp0web\wwwroot\" (
  echo Brak web\wwwroot\ — ContentRoot bedzie pusty ^(dashboard bez CSS^).
  pause
  exit /b 1
)

start "" "%~dp0logger\AimDNA.Starter.exe"
REM Content root must be web\ (wwwroot next to the exe). Starting from the zip root
REM serves empty/404 static files → dashboard without CSS.
start "" /MIN /D "%~dp0web" "%~dp0web\AimDNA.Starter.Web.exe" --urls http://localhost:5013

timeout /t 3 /nobreak >nul

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "try { $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:5013/' -TimeoutSec 3; if ($r.StatusCode -ge 200 -and $r.StatusCode -lt 500) { exit 0 } ; exit 1 } catch { exit 1 }"
if errorlevel 1 (
  echo.
  echo Logger wystartowal, ale Web nie odpowiada na http://localhost:5013/
  echo Uruchom recznie ^(widoczne bledy^):
  echo   cd /d "%~dp0web"
  echo   AimDNA.Starter.Web.exe --urls http://localhost:5013
  echo.
  echo Jesli komunikat o braku frameworka: zainstaluj ASP.NET Core Runtime 10 x64
  echo ^(nie Desktop Runtime^): https://dotnet.microsoft.com/download/dotnet/10.0
  echo.
  pause
  exit /b 1
)

start "" http://localhost:5013/matches
echo Logger + Web :5013
endlocal
