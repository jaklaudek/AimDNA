# data/ — lokalny materiał empiryczny

Ten katalog jest **poza gitem** (zob. `.gitignore` / `.cursorignore`). Nie commituj `.dem`, surowych logów ani mapy P0x ↔ osoba.

## Układ

```
data/
  raw/         # .dem, mouse .mll.gz, keyboard .csv.gz (immutable)
  manifests/   # JSON pair manifest per match (może zawierać ParticipantId)
  derived/     # wyjścia parsera Go, fusion, raporty sync/RT (reprodukowalne)
```

Wzór manifestu (sztuczne id): `examples/pair-manifest.example.json`.
