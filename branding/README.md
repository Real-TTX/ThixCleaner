# ThixCleaner – Logo

> **Platzhalter.** Die SVGs und PNGs hier (und `src/ThixCleaner/Assets/*`) sind noch das Logo von ThixDock (Container am Kai), nur
> umbenannt und mit dem Akzent von ThixCleaner. Das eigentliche Logo von ThixCleaner ersetzt sie – mit denselben Dateinamen, damit
> Skripte, Projekt und CI unverändert bleiben.

| Farbe | Wert | Einsatz |
|---|---|---|
| Akzent | **#4D7C0F** (Lime 700) | App-Akzent, weißer Text darauf 5,0 : 1 |

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 48 px) | App-Icon (Windows-.ico ab 48 px, macOS-.icns), Fenster, Über-Seite |
| `logo-small.svg` | reduziert (16–32 px), Kachel randlos | Favicon, kleine .ico-Größen, Taskleiste |
| `logo-tray.svg` | einfarbig, ohne Kachel | macOS-Menüleiste (Template-Bild, das System färbt es) |
| `logo-cloud.svg` | voll, randlose Kachel mit Wolke | Kachel für Startbildschirme und die MatCloud (auch „maskable“): `png/thixcleaner-cloud-*.png` |
| `logo-full.svg` | Icon und Wortmarke „Thix**Cleaner**“ | README, Kopfzeilen, Über-Seiten |

`png/` enthält alle gerenderten Größen. Nach jeder Änderung an einer SVG neu erzeugen:

```
cd tools && npm install && node render-icons.js
```

Das Skript rendert mit dem installierten Microsoft Edge (headless) und schreibt zusätzlich `src/ThixCleaner/Assets/*`: `thixcleaner.ico`, die
Tray-Icons und die Logos. Die macOS-Varianten `png/thixcleaner-mac-*.png` lassen den Rand frei, den Apple um die Kachel verlangt;
`scripts/package-macos.sh` baut daraus das `.icns`. Das Logo gehört später auch in die MatCloud (`src/MatCloud/wwwroot/img/apps/thixcleaner*`).
