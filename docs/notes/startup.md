# Area "startup" – Autostart, Programme, Software-Updates

Branch `feature/startup` (worktree `ThixCleaner-startup`). Everything below is for the merge step: it folds these lines into CLAUDE.md, README.md
and – where noted – DESIGN.md.

## (a) Map lines for CLAUDE.md

Add to the **Models/** line:

```
                         StartupEntry (+ StartupSource, InstallScope, StartupState, StartupImpact, StartupList, StartupSummary, StartupItemData,
                         ChangeResult), InstalledProgram (+ ProgramLeftover), SoftwareUpdate (UpdateTool, OutdatedProgram, UpdateToolState, UpdateCheck)
```

Add to the **Business/** line:

```
                         StartupService (+ .Mac: LaunchAgents, login items; the way back of a login item is registered by a module initializer),
                         ProgramService (uninstall entries / app bundles + leftovers), SoftwareUpdateService (winget, brew, mas; the last check kept in
                         software-updates.json of the data folder), parsers WingetOutput, BrewOutput (+ MasOutput), ScheduledTaskOutput (schtasks CSV,
                         localized headers), ShortcutFile (.lnk read/build), Plist (XML; binary via plutil), WindowsCommand (split / expand / program path)
```

Replace the stub mention of the three pages in **Pages/** by:

```
                         StartupPage (+ StartupDetailView), ProgramsPage (+ ProgramDetailView), SoftwareUpdatesPage
```

Add to **Machine/** (DemoMachine): `DemoMachine.Startup.cs` (SeedStartup, SeedPrograms, SeedUpdates).

Add to the **tests** line: `StartupTests, ProgramTests, SoftwareUpdateTests`.

The **State** paragraph: Autostart, Programme and Software-Updates are built (no longer stubs).

## (b) Tests added (29, all on machines in memory / the demo computers – nothing touches this computer)

`tests/ThixCleaner.Tests/StartupTests.cs` (14)
- `StartupApproved_tells_the_state_exactly_like_Task_Manager` – no value / 02 / 06 enabled, 03 / 07 disabled, the FILETIME of disabling.
- `Disabling_and_enabling_write_StartupApproved_in_a_run_and_the_revert_puts_the_value_back` – run kind Startup, item StartupEntry, revert.
- `Deleting_a_Run_value_moves_it_and_its_state_into_the_backup_and_the_revert_brings_both_back` – registry.reg, both values back.
- `Under_Nothing_backed_up_a_deletion_is_final_and_RequireBackup_keeps_the_backup`.
- `A_shortcut_of_the_startup_folder_is_read_deleted_into_the_backup_and_restored` – real .lnk bytes (ShortcutFile), StartupFolder approved value.
- `Machine_wide_entries_go_through_the_elevated_helper_and_a_declined_prompt_changes_nothing` – HKLM: declined, accepted, revert needs admin.
- `A_page_cannot_make_the_service_touch_anything_but_a_startup_entry` – forged entries (HKLM\SYSTEM, Documents) are refused.
- `Schtasks_is_read_with_German_and_English_headers_one_task_with_its_log_on_trigger` – repeated header, quoted commas, mangled umlauts.
- `Scheduled_tasks_that_start_at_log_on_are_shown_read_only_and_the_tasks_of_Windows_are_left_out` – the whole Windows demo, summary.
- `Windows_command_lines_are_split_and_expanded_on_the_machine`.
- `A_LaunchAgent_is_disabled_into_the_backup_with_bootout_and_enabled_again_with_bootstrap` – macOS demo, delete + revert too.
- `Login_items_are_listed_removed_and_added_again_through_osascript` – ScriptedCommandRunner, quotes in names, the handler of the way back,
  a failing osascript (-1743).
- `Disabling_on_macOS_needs_the_backup_and_the_read_only_places_are_refused`.
- `The_page_lists_filters_and_shows_the_detail_of_an_entry_and_disables_it` (AvaloniaFact).

`tests/ThixCleaner.Tests/ProgramTests.cs` (7)
- `Uninstall_entries_of_both_views_are_read_and_system_components_and_updates_are_hidden` – SystemComponent, ParentKeyName, ReleaseType.
- `An_orphaned_entry_is_removed_into_the_backup_and_the_revert_writes_it_back`.
- `An_installed_programs_entry_is_not_removed_DisableUninstall_refuses_everything_and_ThixCleaner_is_protected`.
- `Uninstall_starts_the_vendors_uninstaller_through_the_shell_and_records_it_as_final` – the PowerShell script, declined (1223), 3010, failure.
- `A_mac_app_goes_with_its_leftovers_into_the_backup_and_the_revert_brings_everything_back` – elevated helper for /Applications.
- `A_running_app_an_app_of_macOS_ThixCleaner_and_a_forged_path_are_not_uninstalled` – also over the backup limit without the decision.
- `The_page_lists_filters_the_orphans_and_shows_the_detail` (AvaloniaFact).

`tests/ThixCleaner.Tests/SoftwareUpdateTests.cs` (8)
- `Winget_with_a_German_header_is_read_by_the_columns_of_its_header` – spinner, "…" name, count line, second table (only alone), msstore.
- `Winget_with_an_English_header_a_shortened_id_and_wide_names_is_read_too` – "…" id cannot be updated, CJK name, no Source column.
- `Nothing_to_update_a_missing_winget_and_a_failing_winget`.
- `Homebrew_json_and_mas_lines_are_read` – pinned formula, string or list of installed versions, mas with extra spaces and warnings.
- `A_check_is_kept_and_updates_are_recorded_as_final_commands` – the exact winget commands, the kept file, failed ones stay.
- `Only_programs_of_the_last_check_are_updated_and_ids_must_look_like_ids`.
- `Homebrew_and_the_App_Store_on_the_macOS_demo_update_one_by_one_and_leave_the_pinned_formula`.
- `The_page_searches_shows_check_boxes_and_keeps_the_choice` (AvaloniaFact).

`UiTests.Every_section_that_is_not_built_yet_shows_its_title_and_its_empty_state`: the three sections were taken out of the stub list (that
was the only change of a shared file).

## (c) German README lines

Replace the three "geplant" bullets by:

```
- **Autostart**: alles, was beim Anmelden mitstartet – Registry (Run, RunOnce, auch 32 Bit), Autostart-Ordner, geplante Aufgaben (nur
  Anzeige) unter Windows; LaunchAgents, LaunchDaemons (nur Anzeige) und Anmeldeobjekte unter macOS. Mit Herausgeber, ob das Programm noch da
  ist, und einer geschätzten Startauswirkung. Deaktivieren wie im Task-Manager (StartupApproved), Löschen in die Sicherung – beides im Verlauf
  rückgängig machbar.
- **Programme**: die installierten Programme mit Version, Herausgeber, Größe und Datum. „Deinstallieren“ startet unter Windows das
  Deinstallationsprogramm des Herstellers (endgültig); „Eintrag entfernen“ räumt verwaiste Einträge weg (rückgängig machbar). Unter macOS kommen
  die App und ihre Reste in ~/Library in die Sicherung.
- **Software-Updates**: veraltete Programme über winget (Windows) bzw. Homebrew und – mit `mas` – den App Store (macOS) finden und einzeln,
  ausgewählt oder alle aktualisieren. Ein Update lässt sich nicht rückgängig machen; das Protokoll steht im Verlauf.
```

Pictures: `main-startup`, `main-startup-entry`, `main-programs`, `main-program`, `main-software-updates` (light and dark).

## (d) What the merge must wire

- **Health check (`HealthCheckService`, Übersicht)** – exactly these calls:
  - **Geschwindigkeit:** `StartupService.SummaryAsync(cancellationToken)` → `StartupSummary(Total, Enabled, MissingProgram, HighImpact)`
    (`StartupService.Summary()` is the same, blocking – never on the UI thread; `StartupService.Summary(entries)` for a list already read).
    Suggested tile: value `Enabled`, detail "{HighImpact} mit hoher Auswirkung · {MissingProgram} ohne Programm", link `Section.Startup`.
    `HighImpact` counts enabled entries only; `MissingProgram` counts every entry whose program is gone.
  - **Sicherheit:** `SoftwareUpdateService.LastKnownOutdated()` (the outdated programs of the last search; `.Count`) together with
    `SoftwareUpdateService.LastCheck()` (`null` = never searched, else `CheckedAt` and `Tools`), and `SoftwareUpdateService.Tools()` (is winget /
    brew / mas there – only looked up, nothing runs). Nothing here runs winget; if the health check shall search itself, it calls
    `SoftwareUpdateService.CheckAsync(cancellationToken)` (runs winget / brew / mas, 5–20 s on a real computer). Link `Section.SoftwareUpdates`.
- **LeftoverService (area leftovers):** `ProgramService.LeftoversOf(program)` is a small private copy of the rule (named after the bundle id in
  Application Support, Caches, Preferences, Containers, Saved Application State, HTTPStorages, WebKit, Logs, LaunchAgents; never com.apple.*). After
  the merge it may call `LeftoverService.ForBundle(bundleId)` instead.
- **Shared control (suggestion, not done here):** `DataTable.TwoLines` with an icon puts the name into a horizontal StackPanel, so a long name never
  trims and runs into the next column, and its second line wraps (MatText.Muted wraps). These pages use their own `StartupPage.NameCell(first,
  second, icon)` (DockPanel, one line each, "…", tool tip); the merge may move that into `DataTable.TwoLines`.
- **Demo:** the Windows demo now installs `powershell`, `schtasks`, `winget` answers and real `.lnk` shortcuts (it overwrites the base demo's
  pattern bytes of `Notizen.lnk` and `Druckerhilfe.lnk`); the macOS demo answers the login items (`osascript -l JavaScript`), `brew outdated`,
  `mas outdated`, and has ThixCleaner.app, Safari.app, zoom.us.app and "Adobe Acrobat DC/Adobe Acrobat.app" with leftovers of Spotify, Slack,
  Firefox and Zoom. Keys/paths another seed might also use: `HKLM\…\Uninstall\OldTool_is1` (WOW6432Node) is an orphaned entry on purpose; Steam's
  entry and Run value are orphaned in the base demo already.
- **History page:** items of kind `Program` / `StartupEntry` carry `Data` (`StartupItemData` JSON for LaunchAgents and login items, or
  `RegistryItemData`). A Startup run that disabled a LaunchAgent / login item shows on the Autostart page as "Deaktiviert" until it is reverted or
  its backup expires.
- **Tray / settings:** nothing.

## (e) Deviations from DESIGN.md (to note there)

- **macOS "disabled" lives in the backup.** As DESIGN.md says, disabling a LaunchAgent moves its plist into the backup (and a login item is removed
  and kept in the journal). Consequence: a disabled entry is shown as "Deaktiviert" only while that backup exists – after `BackupRetentionDays`
  (or when pruned by size) it is gone for good. The detail says so ("liegt in der Sicherung bis …"). Disabling is refused under BackupMode `None`
  (deleting is allowed there and final). A revert from the history puts the plist back without `launchctl bootstrap` (it loads at the next
  sign-in); "Aktivieren" on the page does the bootstrap.
- **Software updates are runs of kind `Programs`** (there is no RunKind for updates; the summary says "Software-Updates: …").
- **Windows uninstall runs through PowerShell `Start-Process -Wait`** (`powershell -NoProfile -NonInteractive -EncodedCommand …`) instead of
  starting the uninstaller directly: like Windows' own "Apps" page it uses the shell, so an uninstaller that needs administrator rights asks for
  them itself (UAC) and shows its window, and the run waits for it and the processes it starts. `ICommandRunner.RunElevatedAsync` was not used
  because it starts hidden. The command is recorded as a `Program` item (`None`); exit codes 3010/1641 count as done ("Neustart").
- **A macOS app in /Applications is removed through the elevated helper** (`JobOperation.RemoveFolder`): its files may belong to root, and a
  half-moved bundle would break the app. Apps in ~/Applications are moved as the user. Leftovers go only when the bundle is gone.
- **Scheduled tasks below `\Microsoft\Windows\`** are left out (tasks of Windows itself). Only tasks with a log-on trigger are listed (read only).
- **"Eintrag entfernen" only for orphaned entries** (neither the folder nor the uninstaller exists); an installed program must be uninstalled.
- **Protected programs:** ThixCleaner itself (both systems), apps of macOS (`com.apple.*` except Apple's App Store apps such as Xcode, Pages …),
  entries with `NoRemove=1`.
- **The policy DisableUpdates does not block software updates** (it is about ThixCleaner's own updates); DisableUninstall blocks uninstalling and
  removing entries in the business layer.
- **Impact** is an estimate (Task Manager measures it): missing program → none; known heavy names (Teams, Discord, Steam, OneDrive, Spotify …)
  high; small helpers (SecurityHealth, Realtek, the Thix apps …) low; else by the size of the program (≥ 50 MB high, ≥ 5 MB medium).
- **Publisher**: Windows – the publisher of the uninstall entry whose folder holds the program, "Microsoft Corporation" for the Windows folder and
  Microsoft paths, else (only on this computer) the company of the file's version information; macOS – the vendor part of the bundle id / label
  ("com.spotify.webhelper" → "Spotify").
- `software-updates.json` in the data folder keeps the last search (written through `Machine.Files`).
