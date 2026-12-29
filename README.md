<p align="center"><img src="branding/png/thixcleaner-full.png" alt="ThixCleaner" width="420"></p>

# ThixCleaner

Aufräumen und Pflegen für Windows, macOS und Linux (C#, Avalonia mit MatDesktop) – die Ideen von CCleaner, angepasst an jedes System und an die
Regeln der Thix-Apps. Die goldene Regel: **Nichts wird entfernt, ohne dass es im Verlauf steht – und standardmäßig kommt alles zuerst in eine
Sicherung, damit du es zurückholen kannst.**

> **Stand:** alle Bereiche sind gebaut (Entwurf: [`docs/DESIGN.md`](docs/DESIGN.md)). Der macOS-Teil ist auf dem Demo-Mac und in der CI
> getestet, aber noch nicht auf einem echten Mac ausprobiert.

![Die Zustandsprüfung: Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit, „Alles bereinigen“, der letzte Lauf und die Sicherungen](docs/images/main-overview-light.png)

## Screenshots

| Reinigung | Vor dem Reinigen |
|---|---|
| ![Die Bereiche als Baum, daneben die Funde der Analyse](docs/images/main-clean-light.png) | ![Die Frage vor dem Reinigen: was in die Sicherung kommt, was endgültig ist, was übersprungen wird](docs/images/main-clean-confirm-light.png) |

| Kein Platz mehr für die Sicherung | Letzten Lauf rückgängig machen |
|---|---|
| ![Die Frage vor dem Reinigen, wenn das Laufwerk der Sicherung fast voll ist: was nicht mehr hineinpasst, „Ohne Sicherung fortfahren“](docs/images/main-clean-confirm-drive-full-light.png) | ![Die Frage vor dem Rückgängigmachen, im Verlauf und im Infobereich: welcher Lauf, was zurückkommt](docs/images/dialog-revert-question-light.png) |

| Verlauf | Ein Lauf |
|---|---|
| ![Jeder Lauf mit Art, Profil, Größe und Sicherung, auch die anderer Geräte](docs/images/main-history-light.png) | ![Ein Lauf mit Übersicht, Elementen und Protokoll, „Rückgängig machen“](docs/images/main-run-light.png) |

| Registry | Autostart |
|---|---|
| ![Verwaiste Einträge nach Art gruppiert, mit Risiko und Rechten](docs/images/main-registry-light.png) | ![Was beim Anmelden mitstartet, mit Quelle, Auswirkung und Status](docs/images/main-startup-dark.png) |

| Autostart einer App aus einem Paket | Programme |
|---|---|
| ![Die Startaufgabe des neuen Teams: Paket, Startaufgabe, Status – nur „Deaktivieren“, nie „Löschen“](docs/images/main-startup-package-light.png) | ![Die installierten Programme mit Version, Herausgeber, Größe und Datum](docs/images/main-programs-light.png) |

| Tweaks | Vor dem Anwenden |
|---|---|
| ![Die Tweaks von Windows nach Bereich, mit Zustand, Hinweisen und den empfohlenen ausgewählt](docs/images/main-tweaks-light.png) | ![Die Frage vor dem Anwenden: jeder Wert mit vorher → nachher, die Sicherung, der Neustart des Explorers](docs/images/main-tweaks-confirm-light.png) |

| Ein Tweak › Änderungen | Tweaks auf dem Mac |
|---|---|
| ![Jeder Wert eines Tweaks: jetzt, angewendet, Standard](docs/images/main-tweak-changes-light.png) | ![Die Tweaks von macOS: Finder, Dock, Bildschirmfotos, einer von einem Profil verwaltet](docs/images/main-tweaks-mac-dark.png) |

| Speicher | Einstellungen › Reinigung & Sicherung |
|---|---|
| ![Was den Platz belegt, nach Art](docs/images/main-disk-result-dark.png) | ![Was in die Sicherung kommt, wie lange und wie groß](docs/images/main-settings-backup-light.png) |

Alle Bilder in [`docs/images`](docs/images) gibt es hell und dunkel. Sie entstehen mit `ThixCleaner --snapshot docs/images` auf einem
Demo-Computer (ANNA-PC, auf dem Mac „Annas MacBook Pro“), ohne den echten Computer anzufassen.

## Was ThixCleaner kann

- **Übersicht – Zustandsprüfung:** ein Klick auf „Zustand prüfen“ zeigt Datenschutz (Cookies, Verlauf, zuletzt benutzte Dokumente),
  Speicherplatz (was sich sicher freigeben lässt), Geschwindigkeit (was mit dem Computer startet, Programme mit hoher Auswirkung, Einträge
  ohne Programm) und Sicherheit (die veralteten Programme der letzten Suche unter „Software-Updates“) – mit Links in die passenden Bereiche.
  „Alles bereinigen“ nimmt nur den sicheren, rückgängig zu machenden Teil des Profils und sagt vorher, was davon in die Sicherung kommt
  (unter „Nichts sichern“: „Endgültig“). Dazu der letzte Lauf und wie viel Platz die Sicherungen belegen („Sicherungen freigeben“).
- **Reinigung:** alle Bereiche als Baum (Windows, macOS, Edge, Chrome, Brave, Vivaldi, Opera, Opera GX mit allen Profilen, Firefox, Safari,
  Teams, Discord, Slack, Spotify, Zoom, Entwickler-Caches, Thix-Apps) mit „Vorsicht“, „Endgültig“ und dem Hinweis auf Administratorrechte;
  „Analysieren“ zeigt jede Datei nur einmal, „Reinigen“ fragt vorher mit Größen, Sicherung bis wann, was endgültig ist und was übersprungen
  wird. Danach: „Rückgängig machen“ oder „Im Verlauf ansehen“.
- **Cookies und Verlauf:** per SQL in der Datenbank des Browsers – die Cookies der Domains unter „Cookies behalten“ bleiben, Firefox behält
  seine Lesezeichen; die Datenbank kommt vorher in die Sicherung. Läuft der Browser, wird übersprungen (oder ThixCleaner bittet, ihn zu
  schließen). Nie Passwörter, Formulardaten oder Lesezeichen. Rückgängig machen legt die entfernten Einträge zurück in die Datenbank, wie
  sie jetzt ist – was seitdem dazukam (neue Lesezeichen, Anmeldungen, Verlauf), bleibt.
- **Papierkorb:** jede Datei kommt mit ihrem ursprünglichen Ort in die Sicherung; auf dem Mac geht sie beim Rückgängigmachen zurück in den
  Papierkorb.
- **Administratorrechte:** Windows-Temp, Update-Downloads, Übermittlungsoptimierung, Fehlerberichte und Speicherabbilder des Systems, der
  DNS-Cache des Macs – alles in einem Auftrag mit einer einzigen Abfrage.
- **Registry** (Windows): findet verwaiste Einträge – fehlende gemeinsame DLLs, ungültige Programmpfade, alte Deinstallations- und
  Autostart-Einträge, den MUI-Cache entfernter Programme, ungenutzte Dateiendungen und defekte Verknüpfungen im Startmenü und auf dem Desktop.
  Im Zweifel ist nichts ein Problem: Programme auf USB-Sticks oder Netzlaufwerken, im Windows-Ordner oder hinter rundll32/msiexec gelten nie als
  fehlend. Vor dem Beheben kommt jeder Wert und Schlüssel als Schnappschuss und in `registry.reg` in die Sicherung; Einträge unter
  HKEY_LOCAL_MACHINE behebt ein Hilfsprozess mit Administratorrechten (Windows fragt einmal). „Rückgängig machen“ stellt alles wieder her –
  nur einen Wert oder Schlüssel, den seitdem ein Programm neu geschrieben hat, überschreibt es nie.
- **App-Reste** (macOS): Ordner und Einstellungen von Apps, die nicht mehr installiert sind (Application Support, Caches, Preferences,
  Containers, Saved Application State, HTTPStorages, WebKit, Logs, LaunchAgents), nach App gruppiert mit ihrer Größe. Nie etwas von Apple, von
  installierten Apps (auch nicht außerhalb von „Programme“ – Spotlight wird gefragt) oder von ThixCleaner selbst; alles kommt zuerst in die
  Sicherung.
- **Autostart**: alles, was beim Anmelden mitstartet – Registry (Run, RunOnce, auch 32 Bit), Autostart-Ordner, geplante Aufgaben (nur
  Anzeige) und die Apps aus Paketen (Microsoft Store, MSIX – das neue Teams, Xbox …) unter Windows; LaunchAgents, LaunchDaemons (nur Anzeige)
  und Anmeldeobjekte unter macOS. Mit Herausgeber, ob das Programm noch da ist, und einer geschätzten Startauswirkung. Deaktivieren wie im
  Task-Manager (StartupApproved, bei Apps aus Paketen ihr Zustand), Löschen in die Sicherung – beides gleich auf der Seite oder im Verlauf
  rückgängig machbar. Den eigenen Autostart von ThixCleaner zeigt die Seite nur an; den einer App aus einem Paket löscht sie nie (er gehört zur
  App), und was eine Richtlinie festlegt, bleibt so.
- **Programme**: die installierten Programme mit Version, Herausgeber, Größe und Datum. „Deinstallieren“ startet unter Windows das
  Deinstallationsprogramm des Herstellers (endgültig); „Eintrag entfernen“ räumt verwaiste Einträge weg (rückgängig machbar). Unter macOS kommen
  die App und ihre Reste in ~/Library in die Sicherung – ganz oder gar nicht, und nie die Daten einer anderen installierten Ausgabe oder Kopie.
  Eine App, die einem anderen Benutzer gehört (etwa root, wie die Apps aus dem App Store), holt „Rückgängig machen“ mit Administratorrechten
  zurück – mit dem Besitzer und den Rechten von vorher.
- **Software-Updates**: veraltete Programme über winget (Windows) bzw. Homebrew und – mit `mas` – den App Store (macOS) finden und einzeln,
  ausgewählt oder alle aktualisieren. Ein Update lässt sich nicht rückgängig machen; das Protokoll steht im Verlauf.
- **Speicher**: was den Platz belegt – je Laufwerk belegt und frei, dann nach Art (Bilder, Musik, Videos, Dokumente, Archive,
  Installationsdateien, Programme, Sonstige), die größten Ordner (mit allem darin) und die größten Dateien; Verknüpfungen werden nie
  verfolgt, nicht lesbare Ordner werden gezählt. „Im Ordner zeigen“ und „Entfernen“ – alles kommt zuerst in die Sicherung und lässt sich
  rückgängig machen – was dafür Administratorrechte braucht (auf dem Mac etwas von root), nach einer Rückfrage wie im Verlauf; Laufwerke,
  Systemordner, Programmordner und Systemdateien bleiben immer.
- **Duplikate**: gleiche Dateien in mehreren Ordnern finden – nach Name, Größe, Datum und Inhalt (SHA-256, nur bei gleich großen Dateien),
  mit Mindestgröße, versteckte und Systemdateien übersprungen; „Alle außer der neuesten / ältesten / im ersten Ordner“ auswählen, von jeder
  Gruppe bleibt immer mindestens eine Datei; Entfernen in die Sicherung, „Rückgängig machen“ (mit Administratorrechten, wo nötig).
- **Tweaks**: kleine, sonst versteckte Einstellungen von Windows und macOS – Dateiendungen anzeigen, Werbe-ID und Tipps aus, das klassische
  Kontextmenü, die Pfadleiste des Finders, Bildschirmfotos im Ordner „Bilder“ … (30 unter Windows, 23 unter macOS, jede geprüft). Die Seite
  zeigt nur die Tweaks des eigenen Systems, nach Bereich gruppiert, mit Suche, Filter (Alle, Geändert, Standard, Empfohlen), Bereich und
  Sortierung; jeder Tweak mit seinem Zustand (Standard, Geändert, Teilweise, Eigener Wert, Verwaltet), „Empfohlen“ / „Vorsicht“ und wann er
  wirkt („nach Explorer-Neustart“, „nach dem Abmelden“). „Empfohlene auswählen“, „Anwenden“ und „Auf Standard zurücksetzen“ fragen vorher
  mit jedem Wert (vorher → nachher, jeder Name ganz), der Sicherung, welcher Tweak einen Neustart braucht und – wo nötig – den
  Administratorrechten; danach steht bei jedem Neustart sein Knopf „Explorer / Finder / Dock / Menüleiste neu starten“ (nur auf Klick, nie
  von selbst, nur der Explorer dieser Sitzung; was erst „nach dem Abmelden“ wirkt, sagt die Seite nur), dazu „Im Verlauf ansehen“ und
  „Rückgängig machen“. Ein Tweak, von dem Windows einen Wert schützt, heißt „teilweise angewendet“; ein Wert eines anderen Typs bleibt
  unangetastet („Unbekannt“). Was nur die Community dokumentiert, trägt „Wirkung nicht garantiert“, und auf einem neueren macOS, als die
  Quelle reicht, „Nicht geprüft“. Die Details eines Tweaks: Übersicht, Änderungen (jeder Wert
  jetzt, angewendet, Standard) und Verlauf. Nie etwas, das die Sicherheit senkt, nie eine Richtlinie; was eine Organisation festlegt, bleibt.
  Mit der ThixCloud bietet ein zweites Gerät „Übernehmen …“ an – angewendet wird nie von selbst.
- **Verlauf**: jede Reinigung mit ihren Elementen und ihrem Protokoll, auch die deiner anderen Geräte (nur die Zusammenfassung). Filter nach
  Art, Gerät und Sicherung. **Rückgängig machen** – den ganzen Lauf oder einzelne Elemente; ist ein Platz inzwischen belegt, kommt die Datei
  daneben als „… (wiederhergestellt)“; ein Eintrag des Papierkorbs steht mit seinem ursprünglichen Namen da und kommt nur als Ganzes zurück.
  Sicherung öffnen oder sofort löschen, Protokoll exportieren.
- **Profile**: welche Bereiche, eigene Ordner (Muster, Unterordner, Mindestalter), Ausnahmen und ein Zeitplan (bei der Anmeldung, täglich,
  wöchentlich, auf Wunsch leise). „Standard“ sind die Voreinstellungen und lässt sich nicht löschen. Jedes Gerät wählt sein eigenes Profil
  für „Jetzt reinigen“.
- **Einstellungen**: was in die Sicherung kommt (alles, nur Wichtiges, nichts), wie lange und wie groß; alle Sicherungen auf einmal löschen;
  globale Ausnahmen und die Cookies, die bleiben sollen (eine eingetippte Adresse wird zur Domain); die intelligente Reinigung.
- **Zeitplan und Infobereich:** Profile laufen täglich, wöchentlich oder bei der Anmeldung (verpasste einmal nach dem Start) – solange
  ThixCleaner läuft, nach dem Schließen des Fensters also nur mit „Anwendung ins Tray minimieren“ (Einstellungen › Allgemein, standardmäßig an); die smarte
  Reinigung meldet „1,2 GB können bereinigt werden“; nach einer Reinigung „ThixCleaner hat 1,2 GB bereinigt“ mit „Rückgängig“. Im
  Infobereich / in der Menüleiste: „Zustand prüfen“, „Jetzt reinigen“, „Letzten Lauf rückgängig machen“ (fragt vorher wie der Verlauf, was
  zurückkommt und was nicht). Läuft gerade ein anderer Lauf oder ein Rückgängigmachen – im Fenster, im Infobereich oder `--clean` einer
  Aufgabe –, wartet ein fälliges Profil bis zur nächsten Minute, und der Infobereich sagt „Ein Lauf ist im Gange“.
- **Kommandozeile:** `ThixCleaner --clean [Profil]` reinigt ohne Fenster (Exit-Code 0; 1 bei Fehlern; 2 Profil unbekannt; 3 abgebrochen,
  auch mit Strg+C; 4 belegt – gerade läuft ein anderer Lauf oder ein Rückgängigmachen von ThixCleaner, es wurde nichts gereinigt, eine
  Aufgabe versucht es beim nächsten Mal wieder), `ThixCleaner --health-check` gibt die Zustandsprüfung aus. Ein
  unerwarteter Fehler landet auf stderr und mit allen Einzelheiten in `logs/command-line-<Datum>.log` im Datenordner (Exit-Code 1) – nie als
  Fehlerbericht im Fenster.

Mit der ThixCloud (MatCloud) sind Profile, Ausnahmen und die behaltenen Cookies auf jedem PC und Mac gleich, der Verlauf zeigt auch die
Reinigungen deiner anderen Geräte, und die Tweaks eines anderen Geräts desselben Systems lassen sich übernehmen.

## Sicherheit zuerst

- **Verlauf, Sicherung, Rückgängig:** jede Reinigung ist ein Lauf mit seinen Elementen und einem Protokoll. Dateien werden in die Sicherung
  verschoben, Registry-Werte vorher exportiert. Sicherungen laufen nach 7 Tagen oder ab 10 GB ab (einstellbar) und füllen nie ihr
  Laufwerk: was dort keinen Platz mehr hat (1 GB, auf einem kleinen Laufwerk 5 %, bleibt frei), behandelt die Frage wie die Grenze und
  nennt das Laufwerk. Vor jeder Aktion steht, ob sie sich rückgängig machen lässt („Rückgängig möglich“, „Teilweise“, „Endgültig“).
- **Eins nach dem anderen:** Reinigen, Beheben, Entfernen, Rückgängigmachen und das Aufräumen der Sicherungen laufen nie gleichzeitig – auch
  nicht zwischen Fenster, Infobereich, Zeitplan und `--clean` einer Aufgabe. Was gerade warten muss, sagt es („Ein anderer Lauf oder ein
  Rückgängigmachen ist gerade im Gange …“); der Zeitplan versucht es in der nächsten Minute wieder. Stürzt ein ThixCleaner ab, gibt Windows
  bzw. macOS seine Sperre sofort frei.
- **Kein Lauf wird mittendrin abgeschnitten:** ein Update wartet, bis er fertig ist; „Beenden“ wartet, bis der Lauf sauber zu Ende ist (ein
  Lauf des Zeitplans endet dann als „Abgebrochen“). Stürzt ThixCleaner doch ab, schließt der nächste Start den Lauf als „Abgebrochen“ – mit
  allem, was schon in der Sicherung liegt, auch dem Teil des Hilfsprozesses mit Administratorrechten.
- **Schutzregeln:** Laufwerkswurzeln, der Windows-Ordner, „Programme“, das Benutzerprofil selbst, die Systemordner von macOS und die Daten der
  Thix-Apps (außer ihren alten Protokollen und Update-Resten) werden nie angefasst; Verknüpfungen werden nie verfolgt, auch nicht vom
  Hilfsprozess, der jeden Pfad direkt vor dem Verschieben noch einmal prüft. Die zuletzt benutzten Objekte lassen den Schnellzugriff des
  Explorers und die Seitenleiste des Finders stehen.
- Bewusst **nicht** dabei: Laufwerk-Wiper, Ereignisprotokolle leeren, Prefetch reinigen, Passwörter, Formulardaten oder Lesezeichen löschen.

### Was lässt sich rückgängig machen?

Nicht alles – deshalb steht es vor jeder Aktion dabei:

| Aktion | Rückgängig | Wie |
|---|---|---|
| Dateien und Ordner (Temp, Caches, Protokolle, Absturzberichte, Miniaturansichten, Duplikate, App-Reste, alte Installer, Speicher) | ja | zurück aus der Sicherung |
| Papierkorb geleert | ja (mit Sicherung) | der Inhalt kommt mit seinem ursprünglichen Ort in die Sicherung; unter Windows jeder Eintrag nur als Ganzes, auf dem Mac zurück in den Papierkorb |
| Browser-Cookies (außer den behaltenen), Browser-Verlauf | ja | die Datenbank des Browsers wird vorher gesichert; beim Rückgängigmachen kommen die entfernten Einträge zurück in die Datenbank, wie sie jetzt ist – Neues von seither bleibt (nur bei geschlossenem Browser) |
| Registry-Werte und -Schlüssel (Windows) | ja | Schnappschuss und `.reg` vor dem Löschen (jede Art von Wert, auch Verknüpfungen und Ressourcenlisten), werden zurückgeschrieben – außer ein Programm hat dort seitdem neu geschrieben; ein Schlüssel mit einem Wert, der sich nicht lesen lässt, wird gar nicht erst entfernt |
| Autostart-Eintrag deaktiviert oder gelöscht | ja | Windows: der `StartupApproved`-Wert bzw. der Registry-Wert (bei Apps aus Paketen ihr Wert „State“) wird gesichert; macOS: die LaunchAgent-Datei kommt in die Sicherung, Anmeldeobjekte werden wieder hinzugefügt – deaktiviert bleibt es auf dem Mac nur, solange die Sicherung lebt |
| macOS-App deinstalliert (App und ihre Reste) | ja | App und Reste kommen in die Sicherung |
| Tweak angewendet oder auf Standard gesetzt | ja | der Wert davor steht in der Sicherung (Windows auch in `registry.reg`) und wird zurückgeschrieben – gleich nach dem Lauf auf der Seite oder später im Verlauf –, außer er wurde seitdem geändert; Schlüssel, die der Tweak angelegt hat, gehen wieder; was erst nach einem Neustart des Explorers, Finders, Docks oder der Menüleiste oder erst nach dem Abmelden wirkt, zeigt sich auch beim Rückgängigmachen erst danach; „Auf Standard zurücksetzen“ und „Anwenden“ gehen immer – außer unter der Richtlinie `DisableTweaks`, die beides sperrt (ein angewendeter Tweak kommt dann im Verlauf weiter zurück, ein „Auf Standard zurücksetzen“ nicht) |
| Windows-Programm mit seinem eigenen Deinstallationsprogramm entfernt | nein | das Deinstallationsprogramm des Herstellers lässt sich nicht umkehren |
| Software-Update installiert (winget, Homebrew, App Store) | nein | kein Downgrade |
| DNS-Cache geleert, Zwischenablage geleert | nein | da gibt es nichts aufzuheben |
| Alles, was mit „Nichts sichern“ oder über der Grenze der Sicherung (oder ohne Platz auf ihrem Laufwerk) entfernt wurde | nein | steht im Verlauf als „ohne Sicherung“ |
| Alles, dessen Sicherung abgelaufen oder gelöscht ist | nein | danach bleibt nur das Protokoll |

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/ThixCleaner/releases):

- **Windows:** `ThixCleanerSetup.exe` installiert ThixCleaner ohne Administratorrechte für dein Benutzerkonto nach
  `%LocalAppData%\Programs\ThixCleaner`. Die Exe ist zugleich ihr eigenes Setup: Starten installiert oder aktualisiert, „Installierte Apps“
  deinstalliert.
- **macOS:** `ThixCleaner-macOS-arm64.dmg` (Apple Silicon) oder `ThixCleaner-macOS-x64.dmg` (Intel) öffnen und ThixCleaner in „Programme“ ziehen.
- **Linux** (x64): `ThixCleaner-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

Das Setup fragt nach einem Autostart bei der Anmeldung und nach „Anwendung ins Tray minimieren“ – beides ist zunächst an, Einstellungen ›
Allgemein ändert es jederzeit. Ist „Anwendung ins Tray minimieren“ an, hat ThixCleaner ein Symbol im Infobereich beziehungsweise in der
Menüleiste, das Fenster zu schließen versteckt es nur, der Autostart startet ThixCleaner unsichtbar, und Zeitpläne und die intelligente
Reinigung laufen im Hintergrund weiter; auf dem Mac steht ThixCleaner dann nur im Dock, solange sein Fenster offen ist. Ganz beenden geht über
„Beenden“ im Symbol. Ist es aus, gibt es kein Symbol, und das Fenster zu schließen beendet ThixCleaner – Zeitpläne laufen dann nur, solange
das Fenster offen ist.

Tray-Standard (entschieden 13.12.2026): „Anwendung ins Tray minimieren“ an, Autostart an – Zeitpläne und die intelligente Reinigung laufen im
Prozess von ThixCleaner. Bestehende Installationen ohne gespeicherten Wert laufen weiter im Infobereich. Auf dem Mac noch ungetestet.

Ohne Fenster (für Skripte, Intune und Ähnliches):

| Befehl | Wirkung |
|---|---|
| `ThixCleanerSetup.exe --quiet` | installiert mit den Standardoptionen |
| `ThixCleanerSetup.exe --quiet --autostart=no --minimize-to-tray=no` | installiert ohne Autostart und ohne Symbol im Infobereich; Schließen beendet ThixCleaner, Zeitpläne laufen nur bei offenem Fenster |
| `ThixCleanerSetup.exe --update` | installiert oder aktualisiert still |
| `ThixCleaner.exe --uninstall [--quiet]` | deinstalliert; deine Daten (Verlauf, Sicherungen) bleiben, wenn du nichts anderes wählst |

### Updates

Jeder Kanal hat ein mitlaufendes Release: `release-channel` für den Branch `main` und `nightly-channel` für `dev`. Darin liegt
`thixcleaner-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets.

ThixCleaner prüft kurz nach dem Start und danach alle 6 Stunden. Es lädt eine neue Version im Hintergrund und prüft die Prüfsumme. Mit
„Updates automatisch installieren“ (Full-Auto-Update, Standard) installiert ThixCleaner ohne Rückfrage – aber nie, während du das Fenster
benutzt oder ein Lauf etwas entfernt. Ließ sich eine Version nicht installieren, versucht ThixCleaner sie erst nach 12 Stunden wieder von
selbst (eine neuere sofort) und sagt das einmal. Unter Einstellungen › Updates geht es auch von Hand. Lokale Builds aktualisieren sich nie
selbst.

Administratoren können per Richtlinie eingreifen. Unter Windows liegt sie in `HKLM\SOFTWARE\Policies\ThixCleaner` (DWORD 1), unter macOS
im Konfigurationsprofil `info.schmoldt.thixcleaner`:

- `LockConfiguration` sperrt die Einstellungen, Profile, Ausnahmen und Cookies.
- `DisableCloud` schaltet die Synchronisierung ab.
- `DisableUpdates` schaltet die Updates ab.
- `DisableRegistryCleaner` lässt die Registry nur anzeigen.
- `DisableUninstall` verbietet das Deinstallieren und das Entfernen von Deinstallations-Einträgen (auch in der Registry-Reinigung).
- `RequireBackup` sichert immer alles vorher.
- `DisableTweaks` lässt Tweaks nur anzeigen. Angewendete Tweaks lassen sich im Verlauf weiter rückgängig machen, ein „Auf Standard
  zurücksetzen“ nicht (das würde die Tweaks wieder anwenden).

## Sync mit der ThixCloud

Die ThixCloud (MatCloud) ist die selbst betriebene Cloud der Thix-Apps. ThixCleaner nutzt ihre allgemeine Synchronisierung (App `clean`).

**Verbinden:** Einstellungen › Cloud – die Adresse eintragen und im Browser anmelden (ThixCleaner zeigt einen Code, du bestätigst ihn auf
der Seite der Cloud) oder mit Benutzername und Passwort. Das Passwort wird nie gespeichert, nur ein Geräte-Token (DPAPI unter Windows,
Schlüsselbund unter macOS). Installiert MatLauncher ThixCleaner, übernimmt ThixCleaner dessen Anmeldung.

**Was abgeglichen wird:** Profile, Ausnahmen, behaltene Cookies, die Zusammenfassungen der Reinigungen und je Gerät, welche Tweaks
angewendet sind (nur ihre Namen, nie ein Wert) – nie ein Dateipfad.
Die zuletzt gemachte Änderung gewinnt, Gelöschtes verschwindet überall.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ThixCleaner.Core` | Modelle, Business-Layer (statische Klassen: `ScanService`, `CleanService`, `HealthCheckService`, `RegistryScanService`, `LeftoverService`, `StartupService`, `ProgramService`, `SoftwareUpdateService`, `DiskAnalyzerService`, `DuplicateService`, `BackupService`, `RevertService`, `SyncService` …), die Maschine (echter Computer oder Demo-Computer im Speicher), Infrastruktur (`CleanerStore` mit SQLite, `SettingsStore`, `TokenStore`, `CloudClient` …) |
| `src/ThixCleaner.Core/MatCloud` | Kopie des Vertrags von MatCloud. Wird hier nie bearbeitet. |
| `src/ThixCleaner` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten, Tabellen, Dialoge, Setup, Tray, Selbsttest, Snapshots |
| `src/ThixCleaner/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign. Wird hier nie bearbeitet. |
| `tests/ThixCleaner.Tests` | Setup, Autostart, Updates, Cloud-Anmeldung gegen eine Cloud im Speicher, Oberfläche hell und dunkel, Sicherung und Rückgängig, jede Funktion auf den Demo-Computern (Reinigung, Zustandsprüfung, Verlauf, Profile, Registry, App-Reste, Autostart, Tweaks, Programme, Software-Updates, Speicheranalyse und Duplikate); dazu ein freiwilliger Lesetest gegen diesen Computer (`THIXCLEANER_E2E_READONLY=1`) |
| `branding/`, `tools/` | Logo (ein Besen mit zwei Funkeln auf einer Lime-Kachel) und das Skript, das daraus PNG, ICO und ICNS macht |

## Bauen

```bash
dotnet build ThixCleaner.slnx
dotnet test tests/ThixCleaner.Tests
dotnet run --project src/ThixCleaner
```

- Eine eigene Instanz mit eigenen Daten bekommst du mit `THIXCLEANER_DATA_DIR=<ordner>`.
- Windows-Build wie in der CI: `dotnet publish src/ThixCleaner -c Release -r win-x64 -o publish`. Danach prüft sich das Programm mit
  `publish\ThixCleaner.exe --self-test bericht.txt` selbst.
- Die Bilder für README und Doku: `dotnet run --project src/ThixCleaner -- --snapshot docs/images`.
- Die Tests reinigen nie etwas auf deinem Computer: sie arbeiten in temporären Ordnern und im Speicher. Nur der freiwillige Lesetest
  (`THIXCLEANER_E2E_READONLY=1`, Windows) liest diesen Computer – alle Analysen, Registry, Autostart (auch die Apps aus Paketen),
  Programme, die Liste von winget –
  hinter Wächtern, die jede Änderung verweigern, und prüft danach, dass nichts fehlt.

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `0.1.42-20261201` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261201` |
| Local | alles andere | `local-<builddate>` | `local-20261201` |

`major.minor` steht in `Directory.Build.props`. Die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Hinweise

- macOS: Es gibt kein Apple-Developer-Konto. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
- macOS-Signatur: macOS merkt sich Festplattenvollzugriff, Automation („System Events“ für die Anmeldeobjekte) und die Ordnerfreigaben
  für die Signatur der App. Damit sie ein Update überstehen, signiert die CI mit einem eigenen Code-Signing-Zertifikat (selbst signiert
  genügt): einmal in der Schlüsselbundverwaltung über „Zertifikatsassistent › Zertifikat erstellen“ (Typ „Codesignierung“) anlegen, als
  .p12 exportieren und als Repository-Secrets `MAC_SIGN_CERTIFICATE` (die .p12 base64-kodiert) und `MAC_SIGN_PASSWORD` hinterlegen.
  `codesign -d -r- ThixCleaner.app` darf danach kein `cdhash` mehr zeigen. Ohne die Secrets ist die App nur ad-hoc signiert: dann nach
  jedem Update unter Systemeinstellungen › Datenschutz & Sicherheit › Festplattenvollzugriff (und Automation) ThixCleaner einmal aus-
  und wieder einschalten – der Schalter steht sonst auf „an“, wirkt aber nicht mehr. Beim Wechsel von ad hoc auf das Zertifikat fragt
  macOS die Erlaubnisse einmal neu ab.
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.

## Offene Punkte

Die Einzelheiten stehen in [`CLAUDE.md`](CLAUDE.md) unter „Open points“.

- **Ein echter Mac fehlt noch:** Besitzer und Rechte, die eine App von root beim Rückgängigmachen zurückbekommt, sind nur auf dem Demo-Mac
  und in der CI geprüft. Der Hilfsprozess arbeitet auf dem Mac mit geöffneten, geprüften Ordnern statt mit Pfaden – geprüft nur in der CI
  auf einem Intel-Mac, noch nie auf Apple silicon.
- **Mac, Sicherungen:** Die Sicherungen gehören dem Benutzer. Ein Programm des Benutzers könnte darin eine Datei von root gegen eine eigene
  tauschen; der Hilfsprozess legt sie beim Rückgängigmachen an den Platz von root zurück und meldet nur, dass sich der Besitzer geändert hat.
- **Ein Lauf nach dem anderen:** Läufe und Rückgängigmachen warten aufeinander, auch zwischen mehreren ThixCleaner-Prozessen. Solange die Frage
  nach Administratorrechten offen ist, kann aber ein anderer Lauf beginnen – dann bleibt, was die Rechte braucht, in der Sicherung und kommt
  über den Verlauf zurück. Ein automatisches Update und „Beenden“ warten nur auf Läufe, nicht auf ein Rückgängigmachen oder das Aufräumen der
  Sicherungen.
- **Registry:** Werte, die .NET nicht lesen kann, werden roh zurückgeschrieben – das ist nur im Speicher getestet, denn auf diesem Computer
  wird nichts geschrieben.
- **Apps aus Paketen:** ThixCleaner schreibt wie der Task-Manager nur ihren Zustand „State“. `UserEnabledStartupOnce`, das die
  Windows-Einstellungen zusätzlich setzen, bleibt bewusst unangetastet, solange seine Wirkung nicht dokumentiert ist. Gibt PowerShell keine
  Liste der App-Pakete zurück (eingeschränkter Sprachmodus), sagt die Seite Autostart das.
- **Tweaks:** „Websuche im Startmenü aus“, „Nur erforderliche Diagnosedaten“ und „Aktivitätsverlauf nicht speichern“ fehlen bewusst – sie
  bräuchten einen Richtlinien-Schlüssel, und den schreibt ThixCleaner nie. Die Einstellungen von macOS (`defaults`) und der Neustart von
  Finder und Dock sind nur auf dem Demo-Mac geprüft, der Neustart des Explorers nur im Speicher (auf diesem Computer wird nichts geändert).
  Wie `defaults export` auf einem echten Mac eine Domain beantwortet, die es noch nicht gibt, ist nicht belegt – ThixCleaner nimmt beide
  Antworten (leere Liste oder „does not exist“) als „nicht gesetzt“. Wie genau `defaults` eine Kommazahl wie 0,2 zurückgibt, ist auf einem
  Mac noch zu prüfen (ThixCleaner nimmt Zahlen, die sich erst in der siebten Stelle unterscheiden, als gleich). Der Verlauf des
  Demo-Computers hat noch keinen Lauf mit Tweaks.
- **Mit Administratorrechten** schreibt ThixCleaner an den Stellen von Autostart, Registry und Programmen (HKLM) nur zurück, was es dort
  selbst mit diesen Rechten geändert hat – belegt durch einen Eintrag unter `HKLM\SOFTWARE\ThixCleaner\Receipts`. Ein Lauf einer älteren
  Version hat diesen Beleg nicht: Seine HKLM-Werte kommen nicht mehr über den Hilfsprozess zurück (sie stehen in `registry.reg` der
  Sicherung). Der Schlüssel bleibt nach einer Deinstallation stehen.
