# Area "history" – Verlauf, Profile, Einstellungen der Reinigung

Branch `feature/history`. What this area built, for the merge step to fold into CLAUDE.md, README.md and DESIGN.md.

## (a) Map lines for CLAUDE.md

In the map, `Business/` (Core) gains:

```
                         HistoryActions (the protocol as lines with the errors marked, "Protokoll exportieren…" through Machine.Files and never
                         into a protected tree, "Alle Sicherungen löschen")
```

In the map, `Pages/` replaces the stubs `HistoryPage, ProfilesPage` and the settings line:

```
  Pages/                 HistoryPage ("Verlauf": totals, toolbar Art / Gerät / Sicherung / order, the runs; RunDetailView with the tabs Übersicht |
                         Elemente | Protokoll, revert of a run or of checked items, delete / open the backup, export the protocol), ProfilesPage
                         + ProfileForm (Allgemein | Bereiche (CleanerTree) | Eigene Ordner | Ausnahmen | Zeitplan; "Standard" protected),
                         SettingsPage (Allgemein | Reinigung & Sicherung | Ausnahmen | Cookies | Zeitplan | Cloud | Updates | Erweitert) with
                         Settings/ BackupSettingsView, ExclusionsView + ExclusionForm, CookiesView + CookieForm, ScheduleSettingsView,
                         SettingsParts; Confirmation (the question a view asks through its Confirm – tests answer it), TableCells (one-line cells)
```

In `Texts`: `Texts.History.cs` (icons and colours of run kinds / item kinds / states, the run title, the revert explanation, the name of an
item, the outcome of a revert, the backup mode hints, the weekdays, the lock text).

In the test list of "Build / run / test":

```
  `HistoryTests` (the history of both demos: filters Art / Gerät / Sicherung, search, order, pages; a whole run and checked items put back
  with the outcome of every item and a taken place; a missing backup and the marked protocol line; a run of another device; deleting a
  backup; an expired backup and the export of the protocol; opening a backup; deleting all backups), `ProfileSettingsTests` (a profile
  created / changed / deleted with the errors at their field and tab, "Standard" protected and following the defaults, the cleaners of the
  other system kept, the schedule fields; exclusions and cookies CRUD in the settings; backup mode and limits, all backups deleted; this
  device's profile and the smart cleaning; LockConfiguration and RequireBackup in every view and in the business layer; the Mac demo)
```

Snapshot list: add `main-run`, `main-run-items`, `main-run-protocol`, `main-profile`, `main-settings-backup`, `main-settings-exclusions`,
`main-settings-cookies`, `main-settings-schedule`.

## (b) Tests added

- `tests/ThixCleaner.Tests/HistoryTests.cs` – 12 tests (10 headless UI, 2 business) + `PageDriver` (open the main window, settle, run a page's
  task to its end, screenshots into `THIXCLEANER_SCREENSHOTS`).
- `tests/ThixCleaner.Tests/ProfileSettingsTests.cs` – 9 headless UI tests.
- `UiTests.cs` (shared, minimal): `Every_section_that_is_not_built_yet…` no longer lists History and Profiles; `The_settings_have_the_general_tabs…`
  expects the eight tabs of DESIGN.md.

## (c) German README lines

Replace the two "geplant" lines and add the settings:

```
- **Verlauf**: jede Reinigung mit ihren Elementen und ihrem Protokoll, auch die deiner anderen Geräte (nur die Zusammenfassung). Filter nach
  Art, Gerät und Sicherung. **Rückgängig machen** – den ganzen Lauf oder einzelne Elemente; ist ein Platz inzwischen belegt, kommt die Datei
  daneben als „… (wiederhergestellt)“. Sicherung öffnen oder sofort löschen, Protokoll exportieren.
- **Profile**: welche Bereiche, eigene Ordner (Muster, Unterordner, Mindestalter), Ausnahmen und ein Zeitplan (bei der Anmeldung, täglich,
  wöchentlich, auf Wunsch leise). „Standard“ sind die Voreinstellungen und lässt sich nicht löschen. Jedes Gerät wählt sein eigenes Profil
  für „Jetzt reinigen“.
- **Einstellungen**: was in die Sicherung kommt (alles, nur Wichtiges, nichts), wie lange und wie groß; alle Sicherungen auf einmal löschen;
  globale Ausnahmen und die Cookies, die bleiben sollen (eine eingetippte Adresse wird zur Domain); die intelligente Reinigung.
```

Under "Sicherheit zuerst", the first bullet can drop "*(geplant)*" for the parts this area built (Verlauf, Rückgängig, the retention settings).

## (d) What the merge must wire

- **CleanerTree:** `src/ThixCleaner/Controls/CleanerTree.cs` here is the MINIMAL version (grouped check boxes with the badges) with exactly the
  contract API (`CleanerTree(OsPlatform)`, `SelectedIds { get; set; }`, `SelectionChanged`). The area "clean" owns the file: take theirs.
  ProfileForm additionally reads `Tree.Ids` (the ids of the cleaners the tree shows) and `Tree.Platform`; if the "clean" version lacks `Ids`,
  add it there (`IReadOnlyCollection<string> Ids` – every cleaner id of the tree) or replace `_tree.Ids` in ProfileForm by
  `CleanerCatalog.For(Machine.Platform).Select(c => c.Id)`. The tests use `form.Tree.Ids` too. The tab "Bereiche" of ProfileForm already
  scrolls (PageLayout.Tab): the real tree should not bring a vertical ScrollViewer of its own there (or ProfileForm's tab gets `scroll: false`).
- **UiTests.cs:** other areas remove their own stub lines from the same array – take every removal.
- **SettingsPage.axaml(.cs):** the four tabs sit between Allgemein and Cloud; constants `BackupTab`, `ExclusionsTab`, `CookiesTab`,
  `ScheduleTab`; `PolicyNote` also shows for RequireBackup. If another area touches SettingsPage, merge by hand.
- **Overview / tray (other areas):** "Letzte Reinigung rückgängig machen" and the notification's "Rückgängig" can open
  `window.Show(Section.History); window.HistoryPage.ShowRun(runId)` and call `HistoryPage.Detail.RevertRunAsync()`; "Sicherungen freigeben" of
  the overview can open `window.ShowSettings(SettingsPage.BackupTab)` or call `HistoryActions.DeleteAllBackups()` after its own question.
- **DataTable (shared):** the muted text of `DataTable.Text(…, muted: true)` and the second line of `DataTable.TwoLines` wrap (the theme
  `MatText.Muted` sets TextWrapping) – rows of different heights. This area works around it in `Pages/TableCells.cs`; fixing it in DataTable
  (set `TextWrapping = NoWrap` after `Themed`) would let TableCells go.
- **ScheduleService** (DESIGN: next due run, smart cleaning check) is not built here; the schedule tab and the profile only edit the settings
  and the profile's `Schedule`. Whoever builds the tray / ScheduleService reads them.
- **SelfTest:** nothing added (the self test already reverts a run).

## (e) Deviations from DESIGN.md

- Settings › Zeitplan has no schedule of its own: schedules belong to the profiles (as DESIGN says); the tab holds this device's profile
  (`DefaultProfileId`), the smart cleaning with its threshold and a list of the profiles that run by themselves with a button to "Profile".
- "Alle Sicherungen löschen" stays possible under LockConfiguration (like "Sicherung löschen" of a run in Verlauf: deleting a backup is no
  configuration). RequireBackup does not forbid deleting a backup either (the foundation's BackupService.DeleteBackup allows it).
- The filter "Sicherung" of Verlauf offers the backup states of the model (no extra "Rückgängig möglich": `RunQuery.Backup` is one state).
- The items of a run are filtered by Ergebnis, where "Wiederherstellbar" is one of the choices (`ItemQuery.OnlyRevertible`) – one choice less in
  the toolbar than a separate switch.
- "Protokoll exportieren…" writes through `Machine.Files` (on the demo computer the file stays in memory and the message says so); "Sicherung
  öffnen" on the demo computer only names the folder (it lives in memory).
- New business class `HistoryActions` (not in DESIGN's list): add it to DESIGN.md › Business layer next to HistoryService.

## Not done / open

- The real CleanerTree (area "clean"); the picture `main-profile` shows the tab "Eigene Ordner", so it does not depend on the tree.
- macOS could not be run here: the Mac demo is covered by tests (`The_history_of_the_mac_demo…`, `On_the_mac_demo_the_profile…`).
