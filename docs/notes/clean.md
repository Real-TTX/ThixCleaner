# Area "clean" – Reinigung, Zustandsprüfung, Tray, Zeitplan, Kommandozeile

Branch `feature/clean`. Everything below is built, tested and rendered on the demo computers of both systems (macOS only through the demo and
the tests – it could not be run on a Mac).

## (a) Map lines for CLAUDE.md

Replace / extend these lines of the map:

```
  Models/                … + CleanScan (ScanRequest, ScanFinding + FindingState, ScanLocation + ScanLocationKind, ScanResult (Only, Spared, Find),
                         ScanProgress, CleanOptions, CleanPreview, CleanResult, RecycleBinItemData, HealthReport + HealthSection + HealthArea +
                         HealthState, DueRun, SmartCleaningResult)
  Business/              … CleanerCatalog (+ .Definitions: the complete catalog of DESIGN.md – Windows user and admin, the Chromium family Edge,
                         Chrome, Brave, Vivaldi, Opera, Opera GX with every profile "Default;Profile *", Firefox, Safari, Teams, Discord, Slack,
                         Spotify, Zoom, developer caches, Thix apps "Thix*/logs" and "Thix*/updates", macOS), ScanService (analysis: per cleaner and
                         place, each file once for the deepest root, lazy, cancellable, progress; recycle bin with $I original paths; databases
                         counted; Refresh after a browser closed), CleanService (one RunSession: rule roots deepest first, recycle bin / Trash entries,
                         BrowserData, DNS and clipboard commands, admin cleaners as ONE elevated job, quiet runs skip them; Preview = the
                         confirmation; RunProfileAsync; ReleaseBackups), BrowserData (SQL on a copy: Chromium cookies/history, Firefox moz_cookies and
                         places.sqlite without its bookmarks, Safari History.db; a database with -wal/-journal is left alone), HealthCheckService
                         (privacy + space; partial AddSpeed / AddSecurity for the other areas; CleanAllAsync = the safe part), ScheduleService (LastDue,
                         NextDue, IsDue, DueRuns, SmartCheck), CleanCommand (--clean [profile], --health-check)
  Machine/               … DemoMachine.Clean (SeedClean: Brave, Vivaldi, Opera, Opera GX, sessions, Yarn, Teams/Discord/VS Code on the Mac, recent
                         items, Thix apps on the Mac, ipconfig / cmd / dscacheutil / killall answer)
  Pages/                 OverviewPage (Zustandsprüfung: hero "Zustand prüfen" → four tiles with links, "Alles bereinigen", last run, backups +
                         "Sicherungen freigeben"), CleanPage (CleanerTree + profile, "Analysieren", result table with toolbar and pagination,
                         "Reinigen" with the confirmation sheet, progress, CleanResultView with "Rückgängig machen" / "Im Verlauf ansehen") +
                         CleanResultView, CleanProgressView; …
  Controls/              … CleanerTree (shared: category › group › cleaner with check boxes, "Vorsicht", "Teilweise" / "Endgültig", the quiet
                         revert mark with its legend, admin hint, ShowFindings)
  Tray/ Setup/ Dialogs/  TrayIcon (open, Zustand prüfen, Jetzt reinigen, Letzte Reinigung rückgängig machen, quit), …, CleanConfirmSheet (the
                         confirmation of a clean over a page), …
  Scheduler              the schedule in the tray process (every minute; missed runs once; "Bei der Anmeldung"; smart cleaning) and the
                         notification "ThixCleaner hat 1,2 GB bereinigt" with "Rückgängig"
  Texts                  … Texts.Clean (findings, states, the confirmation, the health check, the notification)
tests/ThixCleaner.Tests  … CleanTests (+ CleanUiTests), CatalogTests
```

Snapshot scenes to add to the list in CLAUDE.md: `main-overview` (now after a check), `main-clean` (tree + results), `main-clean-confirm`,
`main-clean-done`.

Build/run line to add: `ThixCleaner --clean [profile]` (headless clean, exit code 0 / 1 errors / 2 arguments or profile / 3 cancelled) and
`ThixCleaner --health-check` (prints the four areas); with `THIXCLEANER_DEMO=1` on the demo computer.

## (b) Tests added

- `CatalogTests`: ids unique and described; every browser has cache/cookies/history/session with the right risk, blocking processes and
  revertibility; developer, admin and caution cleaners never selected by default; the tree's categories and groups; every root of both demos
  inside its known folder, never in a protected tree, a user cleaner only in the user's folders, admin roots in Windows/ProgramData; no cleaner
  of files ever takes passwords, autofill, bookmarks, the browsers' databases or another Thix app's data; every Chromium profile folder; the Thix
  apps lose only logs older than 14 days and update leftovers and ThixCleaner never its own.
- `CleanTests`: each file once for the most specific cleaner (macOS user caches vs. browser caches) and a cancelled analysis; admin cleaners and
  Safari without full disk access; a clean through one run with journal, backup, progress and the recycle bin with original paths → the revert
  puts everything back; BackupMode Important (recreatable without backup) and None ("Endgültig"); the macOS Trash back into the Trash and the DNS
  cache through the in-process elevated job, the clipboard; an admin cleaner as ONE elevated job, quiet runs skip it, a declined prompt; a running
  Edge skipped and Refresh after it closed; cookies of kept domains stay in a real SQLite file in the sandbox and come back with the revert;
  the Firefox history goes with SQL, places.sqlite and its bookmarks stay, an open write-ahead log is left alone; a profile run with own folders
  and patterns; only the chosen findings when a wider folder holds more (Spared); the health check of both demos and "Alles bereinigen"; the
  schedule (LastDue, NextDue, IsDue, missed once, at log-in, smart cleaning at most daily); the command line on the demo; releasing the backups;
  the $I format 1 and 2.
- `CleanUiTests` (Avalonia headless): two CleanerTrees on one window, group click all/none; the clean page on both demos in light and dark
  (analyse, search, confirm sheet, clean, result, revert); the overview on both demos (check, tiles, "Alles bereinigen", the notification's
  "Rückgängig").
- Adapted assertions of shared tests (only what encoded the stubs / the starter set): `UiTests` (Overview and Clean no longer stubs; the tray
  menu now has the three own items), `FoundationTests` (the catalog tree starts with System, Browser / Edge, Chrome instead of being exactly
  that), `MachineTests` (cleaners without rules – DNS, clipboard – are skipped; Safari's history may be unreadable on the demo).

## (c) German README lines

```
- **Übersicht – Zustandsprüfung:** ein Klick auf „Zustand prüfen“ zeigt Datenschutz (Cookies, Verlauf, zuletzt benutzte Dokumente),
  Speicherplatz (was sich sicher freigeben lässt), Geschwindigkeit und Sicherheit – mit Links in die passenden Bereiche. „Alles bereinigen“
  nimmt nur den sicheren, rückgängig zu machenden Teil des Profils. Dazu die letzte Reinigung und wie viel Platz die Sicherungen belegen
  („Sicherungen freigeben“).
- **Reinigung:** alle Bereiche als Baum (Windows, macOS, Edge, Chrome, Brave, Vivaldi, Opera, Opera GX mit allen Profilen, Firefox, Safari,
  Teams, Discord, Slack, Spotify, Zoom, Entwickler-Caches, Thix-Apps) mit „Vorsicht“, „Endgültig“ und dem Hinweis auf Administratorrechte;
  „Analysieren“ zeigt jede Datei nur einmal, „Reinigen“ fragt vorher mit Größen, Sicherung bis wann, was endgültig ist und was übersprungen
  wird. Danach: „Rückgängig machen“ oder „Im Verlauf ansehen“.
- **Cookies und Verlauf:** per SQL in der Datenbank des Browsers – die Cookies der Domains unter „Cookies behalten“ bleiben, Firefox behält
  seine Lesezeichen; die Datenbank kommt vorher in die Sicherung. Läuft der Browser, wird übersprungen (oder ThixCleaner bittet, ihn zu
  schließen).
- **Papierkorb:** jede Datei kommt mit ihrem ursprünglichen Ort in die Sicherung; auf dem Mac geht sie beim Rückgängigmachen zurück in den
  Papierkorb.
- **Administratorrechte:** Windows-Temp, Update-Downloads, Übermittlungsoptimierung, Fehlerberichte und Speicherabbilder des Systems, der
  DNS-Cache des Macs – alles in einem Auftrag mit einer einzigen Abfrage.
- **Zeitplan und Infobereich:** Profile laufen täglich, wöchentlich oder bei der Anmeldung (verpasste einmal nach dem Start), die smarte
  Reinigung meldet „1,2 GB können bereinigt werden“; nach einer Reinigung „ThixCleaner hat 1,2 GB bereinigt“ mit „Rückgängig“. Im
  Infobereich / in der Menüleiste: „Zustand prüfen“, „Jetzt reinigen“, „Letzte Reinigung rückgängig machen“.
- **Kommandozeile:** `ThixCleaner --clean [Profil]` reinigt ohne Fenster (Exit-Code), `ThixCleaner --health-check` gibt die Zustandsprüfung aus.
```

## (d) What a later merge must wire

- `HealthCheckService` declares `static partial void AddSpeed(HealthReport report)` and `static partial void AddSecurity(HealthReport report)`:
  the startup area should set `report.Speed` (e.g. "4 Programme starten mit" + Attention), the software-updates area `report.Security`
  (outdated programs). Without them the tiles say "Nicht geprüft" and link to "Autostart" / "Software-Updates".
- `CleanerTree` is the shared control for the profile page (create/update "Bereiche" tab): `new CleanerTree(Machine.Platform)`, `SelectedIds`,
  `SelectionChanged`; it ignores ids of the other system when set and returns only this system's ids – the profile page should keep the other
  system's ids of a synced profile itself (SelectedIds ∪ ids not in `tree.AllIds`).
- "Im Verlauf ansehen" (CleanPage, overview, notifications) only shows `Section.History`; when the history page has an API to open a run's
  detail (e.g. `HistoryPage.ShowRun(Guid)`), call it there with the run id (`CleanPage.ShowDone` keeps the run, the notification has it).
- `SampleData`'s profile "Nur Browser" selects every cleaner of `Category.Browser` – now that includes cookies, history and sessions (its
  description says "Nur die Caches"). Suggest `cleaner.Id.EndsWith(".cache")` there (not changed here: shared file).
- The settings tabs "Reinigung & Sicherung" / "Zeitplan" (another area) should offer `AppSettings.ConfirmBeforeCleaning`, `CloseBrowsers`,
  `SmartCleaning(+ThresholdMegabytes)` and `DefaultProfileId` – this area reads all of them.
- `Program.cs` (2 edits: `--clean` / `--health-check` before Avalonia, no message box for them) and `App.axaml.cs` (3 edits: field, start, stop
  of the `Scheduler`) are shared files: keep these lines when merging.
- `SafetyGuard` (foundation) got one fix: `CheckChosenFolder` lets a Thix app's `logs` / `updates` folder be the ROOT of a rule
  (`ProtectedTreeOf(path, asRoot)`), the folders themselves are still never removed. Without it the Thix cleaners and the revert of their items
  were always refused.

## (e) Deviations from DESIGN.md

- The revert badge: "Teilweise" and "Endgültig" are words (chips), "Rückgängig möglich" – the usual case – is a quiet mark (icon) with its
  words in the tool tip and for screen readers, explained by a legend at the top of the tree. With the words on every row the rows did not fit
  and the tree was noisy. Please write this into DESIGN.md › UI 2 if accepted.
- The confirmation of a clean is a sheet over the page (`CleanConfirmSheet`), not a window of its own: the same look, Esc cancels, and the
  pictures and the UI tests see it. The tray's "Jetzt reinigen" uses the general `ConfirmDialog` (no page to lie on).
- The category order of the tree follows the enum `Category` (System, Browser, Programme, Entwickler, Datenschutz, Thix-Apps).
- A browser database with a non-empty `-wal` or `-journal` next to it is skipped ("noch geöffnet") instead of being merged – the browser was not
  closed cleanly; this never risks a database.
- Safari cookies (`Cookies.binarycookies`, not SQLite) are not cleaned; DESIGN only names Safari's cache and history.
- The Thix apps are two data-driven cleaners ("Alte Protokolle" `Thix*/logs` older than 14 days, "Update-Reste" `Thix*/updates` older than a
  day) instead of one per app: every installed Thix app is found without code per app (their AppPaths all use LocalAppData / Application
  Support + logs/ + updates/; ThixInstall's machine agent in ProgramData is not covered).
- The recycle bin of Windows covers `$Recycle.Bin` on every fixed drive, only this user's SID folder on a real computer (every readable one on the
  demo).
- Scheduled runs are always "quiet" for prompts (admin cleaners are skipped without the rights); a profile without "Quiet" additionally opens its
  result in the window.
