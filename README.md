<p align="center"><img src="branding/png/thixcleaner-full.png" alt="ThixCleaner" width="420"></p>

# ThixCleaner

Aufräumen und Pflegen für Windows und macOS (C#, Avalonia mit MatDesktop) – die Ideen von CCleaner, angepasst an jedes System und an die
Regeln der Thix-Apps. Die goldene Regel: **Nichts wird entfernt, ohne dass es im Verlauf steht – und standardmäßig kommt alles zuerst in eine
Sicherung, damit du es zurückholen kannst.**

> **Stand:** das Gerüst steht (Setup, Updates, Autostart, Infobereich, Cloud-Anmeldung, Selbsttest, Snapshots, CI) mit allen Bereichen des
> Menüs als Platzhalter. Die Funktionen unten sind **geplant** (Entwurf: [`docs/DESIGN.md`](docs/DESIGN.md)) und entstehen Schritt für Schritt.
> Das Logo ist noch ein Platzhalter.

Geplant:

- **Übersicht** mit Zustandsprüfung: Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit auf einen Blick, „Alles bereinigen“ *(geplant)*
- **Reinigung**: temporäre Dateien, Papierkorb, Caches und Protokolle von Windows und macOS, Browser (Edge, Chrome, Brave, Vivaldi, Opera,
  Firefox, Safari: Cache, Cookies außer den behaltenen, Verlauf, Sitzung – nie Passwörter, Formulardaten oder Lesezeichen), Apps (Teams,
  Discord, Slack, Spotify, Zoom), Entwicklerwerkzeuge und die alten Protokolle der Thix-Apps *(geplant)*
- **Registry** (Windows): verwaiste Einträge finden und beheben, jeder Wert wird vorher gesichert *(geplant)*
- **App-Reste** (macOS): Ordner und Einstellungen von Apps, die nicht mehr installiert sind *(geplant)*
- **Autostart**: was beim Anmelden mitstartet, aktivieren, deaktivieren, löschen – rückgängig machbar *(geplant)*
- **Programme**: deinstallieren und verwaiste Einträge entfernen *(geplant)*
- **Software-Updates**: veraltete Programme über winget (Windows) bzw. Homebrew und den App Store (macOS) aktualisieren *(geplant)*
- **Speicher**: was den Platz belegt, nach Art, die größten Ordner und Dateien *(geplant)*
- **Duplikate**: gleiche Dateien finden und die überflüssigen Kopien entfernen *(geplant)*
- **Verlauf**: jede Reinigung mit ihren Elementen und ihrem Protokoll, **Rückgängig machen** aus der Sicherung *(geplant)*
- **Profile**: welche Bereiche, eigene Ordner, Ausnahmen und ein Zeitplan *(geplant)*

Mit der ThixCloud (MatCloud) sind Profile, Ausnahmen und die behaltenen Cookies auf jedem PC und Mac gleich, und der Verlauf zeigt auch die
Reinigungen deiner anderen Geräte *(geplant; die Anmeldung an der Cloud gibt es schon)*.

Bilder der Oberfläche kommen mit den Funktionen nach `docs/images`. Sie entstehen mit `ThixCleaner --snapshot docs/images` (hell und dunkel,
auf einem Demo-Computer, ohne den echten Computer anzufassen).

## Sicherheit zuerst

- **Verlauf, Sicherung, Rückgängig:** jede Reinigung ist ein Lauf mit seinen Elementen und einem Protokoll. Dateien werden in die Sicherung
  verschoben, Registry-Werte vorher exportiert. Sicherungen laufen nach 7 Tagen oder ab 10 GB ab (einstellbar). Vor jeder Aktion steht, ob sie
  sich rückgängig machen lässt („Rückgängig möglich“, „Teilweise“, „Endgültig“). *(geplant)*
- **Schutzregeln:** Laufwerkswurzeln, der Windows-Ordner, „Programme“, das Benutzerprofil selbst, die Systemordner von macOS und die Daten der
  Thix-Apps werden nie angefasst; Verknüpfungen werden nie verfolgt. *(geplant)*
- Bewusst **nicht** dabei: Laufwerk-Wiper, Ereignisprotokolle leeren, Prefetch reinigen, Passwörter, Formulardaten oder Lesezeichen löschen.

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/ThixCleaner/releases):

- **Windows:** `ThixCleanerSetup.exe` installiert ThixCleaner ohne Administratorrechte für dein Benutzerkonto nach
  `%LocalAppData%\Programs\ThixCleaner`. Die Exe ist zugleich ihr eigenes Setup: Starten installiert oder aktualisiert, „Installierte Apps“
  deinstalliert.
- **macOS:** `ThixCleaner-macOS-arm64.dmg` (Apple Silicon) oder `ThixCleaner-macOS-x64.dmg` (Intel) öffnen und ThixCleaner in „Programme“ ziehen.

Das Setup bietet einen Autostart bei der Anmeldung an. ThixCleaner startet dann unsichtbar im Infobereich beziehungsweise in der Menüleiste.
Das Fenster zu schließen versteckt es nur; ganz beenden geht über „Beenden“ im Symbol.

Ohne Fenster (für Skripte, Intune und Ähnliches):

| Befehl | Wirkung |
|---|---|
| `ThixCleanerSetup.exe --quiet` | installiert mit den Standardoptionen |
| `ThixCleanerSetup.exe --update` | installiert oder aktualisiert still |
| `ThixCleaner.exe --uninstall [--quiet]` | deinstalliert; deine Daten (Verlauf, Sicherungen) bleiben, wenn du nichts anderes wählst |

### Updates

Jeder Kanal hat ein mitlaufendes Release: `release-channel` für den Branch `main` und `nightly-channel` für `dev`. Darin liegt
`thixcleaner-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets.

ThixCleaner prüft kurz nach dem Start und danach alle 6 Stunden. Es lädt eine neue Version im Hintergrund und prüft die Prüfsumme. Mit
„Updates automatisch installieren“ (Full-Auto-Update, Standard) installiert ThixCleaner ohne Rückfrage – aber nie, während du das Fenster
benutzt. Unter Einstellungen › Updates geht es auch von Hand. Lokale Builds aktualisieren sich nie selbst.

Administratoren können per Richtlinie eingreifen. Unter Windows liegt sie in `HKLM\SOFTWARE\Policies\ThixCleaner` (DWORD 1), unter macOS
im Konfigurationsprofil `info.schmoldt.thixcleaner`:

- `LockConfiguration` sperrt die Einstellungen, Profile, Ausnahmen und Cookies.
- `DisableCloud` schaltet die Synchronisierung ab.
- `DisableUpdates` schaltet die Updates ab.
- `DisableRegistryCleaner` lässt die Registry nur anzeigen *(mit der Registry-Reinigung)*.
- `DisableUninstall` verbietet das Deinstallieren *(mit den Programmen)*.
- `RequireBackup` sichert immer alles vorher *(mit der Reinigung)*.

## Sync mit der ThixCloud

Die ThixCloud (MatCloud) ist die selbst betriebene Cloud der Thix-Apps. ThixCleaner nutzt ihre allgemeine Synchronisierung (App `clean`).

**Verbinden:** Einstellungen › Cloud – die Adresse eintragen und im Browser anmelden (ThixCleaner zeigt einen Code, du bestätigst ihn auf
der Seite der Cloud) oder mit Benutzername und Passwort. Das Passwort wird nie gespeichert, nur ein Geräte-Token (DPAPI unter Windows,
Schlüsselbund unter macOS). Installiert ThixLauncher ThixCleaner, übernimmt ThixCleaner dessen Anmeldung.

**Was abgeglichen wird** *(geplant)*: Profile, Ausnahmen, behaltene Cookies und die Zusammenfassungen der Reinigungen – nie ein Dateipfad.
Die zuletzt gemachte Änderung gewinnt, Gelöschtes verschwindet überall.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ThixCleaner.Core` | Modelle, Business-Layer (statische Klassen: `SettingsService`, `SyncService`, `AccessPolicy`, `AutostartService`, `InstallService`, `UpdateService` … – die Reinigung folgt), Infrastruktur (`CleanerStore` mit SQLite, `SettingsStore`, `TokenStore`, `CloudClient` …) |
| `src/ThixCleaner.Core/MatCloud` | Kopie des Vertrags von MatCloud. Wird hier nie bearbeitet. |
| `src/ThixCleaner` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten, Tabellen, Dialoge, Setup, Tray, Selbsttest, Snapshots |
| `src/ThixCleaner/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign. Wird hier nie bearbeitet. |
| `tests/ThixCleaner.Tests` | Setup, Autostart, Updates, Cloud-Anmeldung gegen eine Cloud im Speicher, Oberfläche hell und dunkel |
| `branding/`, `tools/` | Logo (noch Platzhalter) und das Skript, das daraus PNG, ICO und ICNS macht |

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
- Die Tests reinigen nie etwas auf deinem Computer: sie arbeiten in temporären Ordnern und im Speicher.

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `0.1.42-20261201` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261201` |
| Local | alles andere | `local-<builddate>` | `local-20261201` |

`major.minor` steht in `Directory.Build.props`. Die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Hinweise

- macOS: Das DMG ist nur ad-hoc signiert, denn es gibt kein Apple-Developer-Konto. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.
