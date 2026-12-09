# AimDNA

Multimodalne profilowanie behawioralne graczy CS2: łączy dema meczów z logiem myszy i klawiatury
nagranym podczas gry, wylicza cechy (czas reakcji, counter-strafe, spray, crosshair placement, zmęczenie,
ekonomia…) i pokazuje je w panelu WWW. Projekt do pracy inżynierskiej.

## Struktura

| Folder | Co to jest |
|---|---|
| `AimDNA.Starter` | Logger (Raw Input, tray), pipeline: fuzja, synchronizacja, cechy, scoring, CLI `ingest` |
| `AimDNA.Starter/go-parser` | Parser dem w Go (`demoinfocs-golang`) → JSON |
| `AimDNA.Ingest.Core` | Wspólny rdzeń: baza meczów (SQLite), kolejka zadań, Steam/GC, raporty, cele |
| `AimDNA.Starter.Web` | Panel Blazor (dashboard meczu, lista meczów, replay, cele, raport tygodniowy) |
| `AimDNA.MllReader` | Narzędzie do podglądu plików `.mll.gz` |
| `AimDNA.Starter/AimDNA.Starter.Tests` | Testy xUnit |

## Build i testy

Wymagane: .NET 10 SDK, Go 1.24+ (Windows).

```powershell
cd AimDNA.Starter/go-parser; go build -o mysz-demo-parser.exe .; cd ../..
dotnet build AimDNA.sln
dotnet test AimDNA.sln --no-build
```

Start loggera i panelu: `Start-AimDNA.bat` (panel pod http://localhost:5013).

## Dane

Dema, logi myszy i dane uczestników nie trafiają do repo (`.gitignore`). Dane aplikacji leżą
w `%LOCALAPPDATA%\AimDNA` (stary folder `MyszApp` jest przenoszony przy pierwszym starcie).
