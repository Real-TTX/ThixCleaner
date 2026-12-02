# Area "disk" – Speicher (disk analyzer) and Duplikate (duplicate finder)

Branch `feature/disk`. Everything below is built on the foundation (Machine, SafetyGuard, BackupService/RunSession, RevertService); no shared
file was changed except the one assertion of `UiTests` named under (d).

## (a) Map lines for CLAUDE.md

Models (add to the `Models/` line):

```
                         DiskAnalysis (FileCategory, DiskScanProgress, CategoryUsage, DiskEntry, DiskScanResult, DiskRemovalRequest,
                         FileRemovalResult), Duplicates (DuplicateCriteria, DuplicateKeep, DuplicateSearch, DuplicateProgress, DuplicateFile,
                         DuplicateGroup, DuplicateResult, DuplicateRemovalRequest)
```

Business (add to the `Business/` line):

```
                         DiskAnalyzerService (Drives, LabelOf, CheckFolder, CategoryOf, Scan: own folder walk with progress/cancel, links counted
                         never entered, unreadable counted, other volumes below "/" left out; RemovalRefusal, PlanRemoval, Remove = one RunSession
                         of kind DiskCleanup with the scanned root as allowed area, AfterRemoval/AfterRevert, ShowInFolder), DuplicateService
                         (DefaultFolders, Validate, Search: name/size/date keys, SHA-256 only after a size match – first block, then streamed whole
                         file; SelectAllBut, Toggle, CheckSelection: never a whole group; SelectedBytes, PlanRemoval, Remove = one RunSession of
                         kind Duplicates, a file stays when it changed or no other copy is left; AfterRemoval, Refresh, ShowInFolder)
```

Machine (add to the DemoMachine list): `DemoMachine.Disk` (SeedDisk: big files of every category, a game in Program Files (x86), pagefile /
hiberfil as system files in use, "System Volume Information" unreadable, a junction / symlink; SeedDuplicates: copies of the holiday photos,
a contract three times, same name / other content, same size / other content, a hidden copy, a link in the pictures).

Pages (replace the stub entries): `DiskPage` (+ `DiskViews`: CategoryBars, DiskCards) – drive cards with SegmentedBar + folder card →
scan with progress → tabs Kategorien | Größte Ordner | Größte Dateien; `DuplicatesPage` – search form → groups with check boxes.
Texts: `Texts.Disk` (Of(FileCategory), IconOf, ColorOf, Share, Of(DuplicateCriteria), Describe, Of(DuplicateKeep), DiskRemovalLine,
DiskPlanLine).

Snapshots (the list in "Build / run / test"): `main-disk` (drives), `main-disk-scanning` (a scan in progress, fixed state), `main-disk-result` (categories of C:\ / "/"), `main-disk-files` (the
biggest files, one row chosen), `main-duplicates-search` (the form), `main-duplicates` (the groups with "alle außer der neuesten").

Tests (the list in "Build / run / test"): `DiskTests` (categories by extension, tree sizes on the memory machine, both demo computers, a link in a
sandbox of real files never entered, cancel and the folder checks, removal → backup → revert with the scan counted down, a drive / the Windows
folder as chosen folder never lets the system go, exclusions and BackupMode None, the page), `DuplicateTests` (content only after a size match –
a file of its own size is never opened, every criterion and combinations, hidden/system/links/unreadable, the checks of a search, the selection
helpers and never a whole group, removal → backup → revert, a file whose other copy is gone or that changed stays, both demo computers, the page).

## (b) Tests added

- `tests/ThixCleaner.Tests/DiskTests.cs` – 11 tests (10 `[Fact]`, 1 `[AvaloniaFact]` for the page). Also `DiskTests.Run(Task)` (waits for a
  page task while pumping the dispatcher) and `SyncProgress<T>` (a progress that reports on the calling thread) – both `internal`, used by
  `DuplicateTests` too.
- `tests/ThixCleaner.Tests/DuplicateTests.cs` – 9 tests (8 `[Fact]`, 1 `[AvaloniaFact]`), with a `CountingFileSystem` decorator that records
  every `OpenRead` (proves the hashing happens only after a size match).

## (c) German README lines (replace the two "(geplant)" lines)

```
- **Speicher**: was den Platz belegt – je Laufwerk belegt und frei, dann nach Art (Bilder, Musik, Videos, Dokumente, Archive,
  Installationsdateien, Programme, Sonstige), die größten Ordner (mit allem darin) und die größten Dateien; Verknüpfungen werden nie
  verfolgt, nicht lesbare Ordner werden gezählt. „Im Ordner zeigen“ und „Entfernen“ – alles kommt zuerst in die Sicherung und lässt sich
  rückgängig machen; Laufwerke, Systemordner, Programmordner und Systemdateien bleiben immer.
- **Duplikate**: gleiche Dateien in mehreren Ordnern finden – nach Name, Größe, Datum und Inhalt (SHA-256, nur bei gleich großen Dateien),
  mit Mindestgröße, versteckte und Systemdateien übersprungen; „Alle außer der neuesten / ältesten / im ersten Ordner“ auswählen, von jeder
  Gruppe bleibt immer mindestens eine Datei; Entfernen in die Sicherung, „Rückgängig machen“.
```

And the test row of the table: `… Oberfläche hell und dunkel, Speicheranalyse und Duplikate auf dem Demo-Computer`.

## (d) What a merge must wire

- `tests/ThixCleaner.Tests/UiTests.cs`: the two lines `(Section.Disk, …)` and `(Section.Duplicates, …)` were removed from
  `Every_section_that_is_not_built_yet_shows_its_title_and_its_empty_state` (the pages are no stubs any more). Nothing else there changes; the
  snapshot test picks the new scenes up through `Snapshot.MainScenes` / `FileNames`.
- `DiskPage.EmptyText` / `DuplicatesPage.EmptyText` still exist (new meaning: no drives / no duplicates found).
- Nothing in `Snapshot.cs`, `MainWindow` or `Texts.cs` needed a change (`MainWindow.DiskPage` / `.DuplicatesPage` exist already).
- "Im Ordner zeigen": `DiskAnalyzerService.ShowInFolder(path)` (and `DuplicateService.ShowInFolder`) calls `FileSystemActions.Reveal` only on
  this computer and returns false on the demo (the page then says there is no real folder). If another area (startup, programs) adds its own
  reveal helper, the merge can fold them into one business method.
- The history (another area) may want words for the cleaner ids of the items: `DiskAnalyzerService.CleanerId = "disk"`,
  `DuplicateService.CleanerId = "duplicates"`; the run kinds are `RunKind.DiskCleanup` ("Speicher") and `RunKind.Duplicates` ("Duplikate"),
  which `Texts.Of(RunKind)` names already.
- `CategoryBars` (Pages/DiskViews.cs) is a generic horizontal bar chart of categories in the data palette; if another page needs it, move it to
  `Controls/CategoryBars.cs` unchanged.
- `Texts.Share(part, whole)` ("7,0 %", one decimal) lives in Texts.Disk.cs; if the merge prefers, it can replace `Ui.FormatShare` there.

## (e) Deviations from / additions to DESIGN.md

- **System files** (attribute System: `pagefile.sys`, `hiberfil.sys`, "System Volume Information", macOS `sleepimage`) are never removed by the
  disk analyzer, on top of SafetyGuard (which allows files directly below a chosen drive): `DiskEntry.Protection` says so, `Remove` skips them.
  DESIGN.md › Disk analyzer could name it: "Systemdateien (Attribut System) bleiben immer".
- The scanned drive or folder itself is never removed (the allowed area of SafetyGuard): `Remove` refuses it with the reason.
- **Administrator rights:** the disk analyzer and the duplicate finder do **not** start the elevated helper; what needs administrator rights
  (e.g. `C:\Windows\MEMORY.DMP` when the Windows folder is analyzed) becomes a skipped item "Administratorrechte nötig." – the cleaner of the
  "Reinigung" area is the place for those files.
- **macOS volumes:** a scan of "/" leaves out the roots of the other drives below it (`/Volumes/Backup`) and `/System/Volumes` (the data volume
  shows the same files as `/Users` through firmlinks and would count twice); the result names them (`OtherVolumes`).
- **Duplicates:** the content is compared in two steps after the size match – the SHA-256 of the first 64 KB, then of the whole file (streamed)
  only for files whose first block matched. A search refuses folders that lie inside each other ("ein Ordner genügt") and the date as the only
  criterion. Empty files are always left out; folders in a protected tree (ThixCleaner's data, Program Files, the system) are not entered. Before
  a file is removed it must be unchanged since the search and another copy of its group must still be there, unchanged and not chosen.
- **UI of Duplikate:** the three selection helpers and "Auswahl aufheben" are one button "Auswählen" with a menu (the row of buttons would not
  fit in one line otherwise: Auswählen, Im Ordner zeigen, Rückgängig machen, Suche ändern, <gap> „n Dateien entfernen (x MB)“). The search form is
  its own view ("Suche ändern" goes back to it, "Zum Ergebnis" returns).
- **UI of Speicher:** the category chart is a horizontal bar per category (`CategoryBars`, palette colours, "Sonstige" in the theme's quiet grey
  and always last) instead of the column `BarChart` (whose axis shows plain counts, not sizes). The drive cards use `SegmentedBar` (Belegt / Frei
  with their words and sizes in the legend).
- Three more snapshot scenes than asked: `main-disk-scanning`, `main-disk-files` and `main-duplicates-search`.
- The folder card of Speicher has the path field with an icon button beside it ("Ordner wählen …" as its tooltip and name: the system's
  folder picker, which starts the scan) and "Analysieren" for a typed path – two buttons with words do not fit the card in one line.
