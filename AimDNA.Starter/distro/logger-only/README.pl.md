# AimDNA Logger — instrukcja (tylko nagrywanie)

Wersja **logger-only**: mysz + klawiatura + GSI (auto-start sesji). **Bez** parsera demo, fuse, RT i raportów — pliki logów odsyłasz do Klaudiusza do analizy lokalnej.

## Wymagania

- Windows 10/11, .NET 10 Desktop Runtime ([pobierz](https://dotnet.microsoft.com/download/dotnet/10.0)) — jeśli dystrybucja nie jest self-contained.
- Counter-Strike 2 z skonfigurowanym **Game State Integration** (plik `gamestate_integration_mysz.cfg` w paczce → skopiuj do `...\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\cfg\`).

## Uruchomienie

1. Rozpakuj zip **poza** folderem Downloads (np. `%LOCALAPPDATA%\AimDNA\logger\` albo `C:\AimDNA\logger\`) — Downloads bywa ostrzej skanowany przez Defender.
2. Uruchom `AimDNA.Starter.exe`.
3. Ikona pojawi się w **zasobniku systemowym** (przy zegarze; czasem pod „^” Ukryte ikony).
4. **Lewy przycisk** na ikonie — panel; **PPM** — szybkie menu.

### Windows Defender (false positive)

Aplikacja jest **niepodpisana** i używa Raw Input + lokalnego mostka — Defender czasem oznacza ją jako trojana. To typowy false positive dla narzędzi dyplomowych.

- Nie wyłączaj Defendera globalnie.
- Zalecane: wykluczenie folderu instalacji (`scripts\Add-AimDNA-DefenderExclusion.ps1` w pełnym repo — wymaga UAC).
- Publikacja lokalna poza Downloads: `scripts\Publish-AimDNA-Local.ps1`.
- Self-signed Authenticode **zwykle nie pomaga** na Defender; whitelisting Microsoft / certyfikat EV to osobna ścieżka.

## Pierwsza konfiguracja (ważne)

1. **Folder logów** — w panelu „Folder logów”. Domyślnie zalecane: `C:\AimDNA\logs` (patrz `settings.example.json`).
2. **SteamID** — ustaw swój SteamID64 (potrzebny przy późniejszej synchronizacji u odbiorcy logów).
3. **Ekran** — rozdzielczość / proporcje w grze (FOV / analiza u odbiorcy).
4. **GSI** — przycisk „GSI” otwiera folder z plikiem cfg do skopiowania do CS2.

Tryb przechwytywania myszy: **RawInputUnthrottled** (najwyższa możliwa częstotliwość w tle).

## Nagrywanie

- Włącz **Auto — nagrywaj gdy GSI OK**, jeśli chcesz start/stop automatycznie w meczu.
- Albo ręcznie: **Start sesji** / **Stop sesji** (wymaga działającego GSI przy starcie ręcznym).
- Opcja **Tylko gdy CS2 na pierwszym planie** — pomija ruch myszy poza grą (zalecane).

Po sesji w folderze logów znajdziesz m.in.:

- `*.mll.gz` — log myszy  
- `*keyboard*.csv.gz` (lub `.csv`) — klawiatura powiązana z tą samą sesją  

## Co odesłać do Klaudiusza

Z jednej sesji / meczu:

1. Parę plików **`.mll.gz`** + **`keyboard*.csv.gz`** z tego samego GUID sesji (nagłówek w nazwie pliku).
2. Plik **`.dem`** tego meczu (z folderu CS2 / Leetify — po stronie odbiorcy).
3. Krótką notatkę: **SteamID**, ustawienia **Ekran** (rozdzielczość, skala), **czułość w grze** (sens), ewentualnie DPI myszy.

**Nie** musisz instalować parsera Go ani uruchamiać `rt` / `features`.

## Wyjście

Panel → **Wyjdź** lub PPM na ikonie → Wyjdź.

---

Pytania techniczne: Klaudiusz (autor pełnej wersji AimDNA).
