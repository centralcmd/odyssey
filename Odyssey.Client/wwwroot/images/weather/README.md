# Vendored MET Norway weather symbols

The weather glyphs (forecast card, hour table, journal leaf, agenda rows) are **MET Norway's own weather
icons**, the set yr.no uses. One SVG per MET `symbol_code`, so a code maps to its file by name and every
light/heavy, rain/sleet/snow and day/night/polar-twilight distinction MET makes is drawn.

| | |
|---|---|
| Source | https://github.com/metno/weathericons, folder `weather/svg/`, commit `89e3173756248b4696b9b10677b66c4ef435db53` (2023-08-07) |
| Files | 83 SVGs, byte-identical to the source, plus `LICENSE.txt` copied from the repository root |
| Licence | MIT, Copyright (c) 2015-2017 Yr (also listed in `THIRD-PARTY-NOTICES.md`) |

They are served from the deployment itself, never from MET's site, and loaded as `<img>`, so no script in
them could run. Some embed a small base64 PNG (`data:` URI), which the CSP's `img-src 'self' data:` allows.
The service worker does not precache `.svg`; the browser fetches a glyph on first use and caches it.

`WeatherVisuals.SymbolOf` builds the file name from the code (`WeatherSymbolInfo.Image`), and
`WeatherSymbolImageTests` (`Odyssey.Client.Tests`) checks that every code in MET's legend resolves to a file
here, that every file here is reachable, and that none carries a script or an external reference.
