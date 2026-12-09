# AimDNA — paczka klienta (logger + Web)

## Wymagania (.NET)

| Składnik | Runtime | Uwagi |
|---|---|---|
| **Logger** (`logger\AimDNA.Starter.exe`) | zwykle self-contained *albo* Desktop Runtime | tray startuje nawet bez ASP.NET |
| **Web** (`web\AimDNA.Starter.Web.exe`) | **ASP.NET Core Runtime 10.x (x64)** | framework-dependent (`Microsoft.AspNetCore.App`) |

**Desktop Runtime ≠ ASP.NET Core Runtime.**  
Desktop instaluje `Microsoft.WindowsDesktop.App` (WinForms/WPF). Web wymaga `Microsoft.AspNetCore.App`. Sam Desktop 10.x **nie** uruchomi dashboardu — tray może działać, a okno Web „znika” (szczególnie przy starcie `/MIN`).

Pobierz **ASP.NET Core Runtime 10** (Windows x64), nie „Desktop”:  
https://dotnet.microsoft.com/download/dotnet/10.0  

albo:

```text
winget install Microsoft.DotNet.AspNetCore.10
```

Sprawdzenie:

```text
dir "%ProgramFiles%\dotnet\shared\Microsoft.AspNetCore.App"
```

Powinien istnieć folder `10.*`.

## Uruchomienie

1. Rozpakuj zip **poza** Downloads (np. `%LOCALAPPDATA%\AimDNA\` albo `C:\AimDNA\`).
2. Uruchom `Start-AimDNA-Client.bat`.
3. Bat sprawdza obecność ASP.NET Core 10 **przed** startem Web; przy braku pokazuje komunikat i otwiera stronę pobierania (zamiast cichego faila).
4. Logger → tray; Web → `http://localhost:5013/matches`.

`Start-Logger.bat` uruchamia tylko tray (bez Web).

## wwwroot / katalog roboczy

Web musi startować z cwd = `web\` (obok `wwwroot\`). Bat robi:

```text
start /D web web\AimDNA.Starter.Web.exe --urls http://localhost:5013
```

Start z katalogu zip (nad `web\`) → brak CSS / puste statyki.

## Defender

Niepodpisany exe + Raw Input — możliwy false positive. Wyklucz folder instalacji; nie wyłączaj Defendera globalnie.
