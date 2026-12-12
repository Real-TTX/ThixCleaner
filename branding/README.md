# ThixCleaner – Logo

Ein Strohbesen fegt über eine Lime-Kachel, und wo er gefegt hat, funkelt es: ein großer Vierstrahl-Stern unten rechts, ein kleiner oben
links. Der Besen steht schräg im 45°-Winkel (Stiel oben rechts, Borsten unten links), damit der Stiel auch in 16 px auf dem Pixelraster
scharf bleibt. Frische Lime-Kachel, Borsten in Stroh mit ausgefranster Kante, Stiel und Bund in dunklem Waldgrün, die Sterne weiß.
Kein Text im Icon; die Wortmarke steht nur im vollen Logo.

| Farbe | Wert | Einsatz | Kontrast |
|---|---|---|---|
| Akzent | **#4D7C0F** (Lime 700) | App-Akzent, „Cleaner“ in der Wortmarke | weißer Text darauf 5,0 : 1; auf Weiß 5,0 : 1 |
| Kachel-Verlauf | **#A3DC4C → #4D7C0F** | Kachel (Icon, Wolke, volles Logo) | großer Stern weiß auf ≈ #5B8C19: 4,0 : 1 |
| Kleine Kachel | **#5B9118** | Kachel von `logo-small` (16–32 px) | Stern weiß 3,8 : 1, Stiel 3,8 : 1, Borsten 2,7 : 1 |
| Stroh | **#FFEDB5 → #F7C04A** (Halme #D9982A; klein #FFD25E) | Borsten | gegen Stiel und Bund 8,8 : 1 |
| Waldgrün | **#1A2E05** | Stiel, Bund (die Schnur darauf in Stroh) | auf der Kachel am Stiel ≈ #7CB130: 5,7 : 1 |
| Funkeln | **#FFFFFF** | die Sterne | – |
| Wolke | **#365314** (Lime 900, weißer Rand) | Wolken-Abzeichen von `logo-cloud` | weißer Rand 8,7 : 1 |
| Tinte | **#111827** | „Thix“ in der Wortmarke | auf Weiß 17,7 : 1 |

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 48 px): Besen mit Stiel und Glanzkante, Bund mit Schnur, Borsten mit Halmen und ausgefranster Kante, großer und kleiner Stern, Kachel mit Rand | App-Icon (Windows-.ico ab 40 px, macOS-.icns), Fenster, Über-Seite, Setup |
| `logo-small.svg` | reduziert (16–32 px): dicker Stiel, Bund, glatter Strohkeil, nur der große Stern; Kachel randlos in einer Farbe | Favicon, kleine .ico-Größen, Taskleiste, Windows-Infobereich (`tray-windows.ico`, `logo-64.png`) |
| `logo-tray.svg` | einfarbig, ohne Kachel: Besen mit einem Schlitz in den Borsten, Stern oben links; unten rechts frei für die Zustandsmarke | macOS-Menüleiste (Template-Bild, das System färbt es) |
| `logo-cloud.svg` | voll, randlose Kachel: Besen und kleiner Stern, unten rechts die Wolke statt des großen Sterns | Kachel für Startbildschirme und die MatCloud (auch „maskable“, alles Wichtige im inneren Kreis von 80 %): `png/thixcleaner-cloud-*.png` |
| `logo-full.svg` | Icon und Wortmarke „Thix**Cleaner**“ (für helle Flächen) | README, Kopfzeilen, Über-Seiten |

Der Infobereich von Windows zeigt die kleine Kachel: Sie hebt sich in Grün von hellen und dunklen Taskleisten ab. MatTray schneidet
unten rechts den Punkt des Zustands hinein – dort, wo sonst der große Stern sitzt. Die macOS-Menüleiste bekommt das einfarbige
Template-Bild; das System färbt es hell oder dunkel.

`png/` enthält alle gerenderten Größen. Nach jeder Änderung an einer SVG neu erzeugen:

```
cd tools && npm install && node render-icons.js
```

Das Skript rendert mit Playwrights Headless-Shell (nie Edge oder Chrome unter Windows) und schreibt zusätzlich `src/ThixCleaner/Assets/*`:

| Datei | Inhalt |
|---|---|
| `thixcleaner.ico` | Programm- und Fenster-Icon: 16–32 px aus `logo-small`, 40–256 px aus `logo-icon` |
| `tray-windows.ico` | die kleine Kachel in 16, 20, 24, 32 px |
| `tray-macos.png` | das Template-Bild der Menüleiste, 44 px (22 pt @2x) |
| `logo-256.png` | das Logo im Fenster (Titelleiste, Setup, Über-Seite) |
| `logo-64.png` | das Zeichen des Windows-Infobereichs (`logo-small` in 64 px; MatTray setzt den Zustandspunkt hinein) |

Die macOS-Varianten `png/thixcleaner-mac-*.png` lassen den Rand frei, den Apple um die Kachel verlangt; `scripts/package-macos.sh` baut
daraus das `.icns`. Das Logo gehört später auch in die MatCloud (`src/MatCloud/wwwroot/img/apps/thixcleaner*`).
