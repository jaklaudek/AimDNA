<#
.SYNOPSIS
  Wyciąga z lokalnie zainstalowanego CS2 dźwięki UI dla panelu AimDNA (najechanie, sukces, odkrycie
  przedmiotu, tyknięcie taśmy skrzynki) do AimDNA.Starter.Web\wwwroot\audio\ui_*.wav.

.DESCRIPTION
  Ta sama metoda co menu_click.wav (zob. wwwroot\audio\NOTICE.txt): Source2Viewer-CLI eksportuje
  katalog sounds/ui/ z pak01_dir.vpk, a skrypt wybiera po jednym pliku na rolę według wzorców nazw.
  Bez tych plików panel gra krótkie dźwięki syntetyczne (WebAudio), więc skrypt jest opcjonalny.
  Pliki są zasobami Valve: tylko do lokalnego, niekomercyjnego użytku (praca dyplomowa).

.PARAMETER Source2Viewer
  Ścieżka do Source2Viewer-CLI.exe (https://github.com/ValveResourceFormat/ValveResourceFormat/releases).

.PARAMETER Cs2Dir
  Folder CS2 (domyślnie szukany przez rejestr Steam).

.EXAMPLE
  .\Extract-CS2-UiSounds.ps1 -Source2Viewer C:\Tools\Source2Viewer-CLI.exe
#>
param(
    [Parameter(Mandatory = $true)][string]$Source2Viewer,
    [string]$Cs2Dir,
    [string]$WebRoot = (Join-Path $PSScriptRoot "..\..\AimDNA.Starter.Web\wwwroot")
)

$ErrorActionPreference = "Stop"

if (-not $Cs2Dir) {
    $steam = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
    $candidates = @()
    if ($steam) {
        $candidates += Join-Path $steam "steamapps\common\Counter-Strike Global Offensive"
        $vdf = Join-Path $steam "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            Select-String -Path $vdf -Pattern '"path"\s+"([^"]+)"' | ForEach-Object {
                $candidates += Join-Path ($_.Matches[0].Groups[1].Value -replace '\\\\', '\') "steamapps\common\Counter-Strike Global Offensive"
            }
        }
    }
    $Cs2Dir = $candidates | Where-Object { Test-Path (Join-Path $_ "game\csgo\pak01_dir.vpk") } | Select-Object -First 1
}
$vpk = Join-Path $Cs2Dir "game\csgo\pak01_dir.vpk"
if (-not (Test-Path $vpk)) { throw "Nie znaleziono pak01_dir.vpk (podaj -Cs2Dir)." }
if (-not (Test-Path $Source2Viewer)) { throw "Nie ma $Source2Viewer." }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("aimdna-ui-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    Write-Host "[AimDNA] Eksport sounds/ui/ z $vpk …"
    & $Source2Viewer -i $vpk --vpk_filepath "sounds/ui/" -o $tmp -d | Out-Null
    $all = Get-ChildItem -Path $tmp -Recurse -Include *.wav, *.mp3 | Sort-Object FullName

    # Rola → wzorce nazw (pierwsze dopasowanie wygrywa). Nazwy plików w CS2 zmieniają się między
    # aktualizacjami, dlatego kilka wariantów; wynik i tak jest wypisywany do sprawdzenia.
    $roles = [ordered]@{
        hover   = @("*button_rollover*", "*rollover*", "*hover*")
        success = @("*achievement*", "*mission_complete*", "*xp_levelup*", "*levelup*", "*success*")
        reveal  = @("*item_reveal6*", "*item_reveal5*", "*item_reveal4*", "*item_reveal*", "*reveal*")
        tick    = @("*crate_item_scroll*", "*item_scroll*", "*scroll*", "*tick*")
    }

    $audioDir = Join-Path $WebRoot "audio"
    foreach ($role in $roles.Keys) {
        $hit = $null
        foreach ($pattern in $roles[$role]) {
            $hit = $all | Where-Object { $_.Name -like $pattern } | Select-Object -First 1
            if ($hit) { break }
        }
        if (-not $hit) {
            Write-Warning "[AimDNA] Brak pliku dla roli '$role' — panel użyje dźwięku syntetycznego."
            continue
        }
        if ($hit.Extension -ne ".wav") {
            Write-Warning "[AimDNA] '$role' to $($hit.Name) (nie WAV) — pomijam; przekonwertuj ręcznie do audio\ui_$role.wav."
            continue
        }
        Copy-Item $hit.FullName (Join-Path $audioDir "ui_$role.wav") -Force
        Write-Host ("[AimDNA] ui_{0}.wav ← {1}" -f $role, $hit.FullName.Substring($tmp.Length + 1))
    }
}
finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
