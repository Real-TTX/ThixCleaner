# Notes of the area "registry" – Registry (Windows) and App-Reste (macOS)

Branch `feature/registry`. Everything below is for the merge step: it folds these lines into CLAUDE.md, README.md and – where noted –
docs/DESIGN.md. Nothing outside the files of this area was changed (UiTests.cs untouched: the start state of both pages still shows
`Heading` and `EmptyText`, so the stub test passes as it is).

## (a) Map lines for CLAUDE.md

In the map under `src/ThixCleaner.Core`:

```
  Models/                … RegistryIssue (+ RegistryIssueType, RegistryFix: one problem of the registry scan with place, target, German reason,
                         risk, admin), AppLeftover (LeftoverArea, LeftoverItem, LeftoverGroup: what a removed macOS app left in ~/Library) …
  Business/              … RegistryScanService (the seven kinds of problems, careful by rule, Recheck before a fix, CleanerIdOf "registry.*"),
                         RegistryFixService (Plan, NeedingElevation, FixAsync: one RunSession RunKind.Registry, HKLM / all-users Start menu as one
                         elevated job, policies DisableRegistryCleaner + DisableUninstall; RevertAsync), ProgramPaths (TargetState
                         Present/Missing/Unknown: ProgramOf a command line, Expand %VARIABLES% with the machine's folders, StateOf a path,
                         RememberDrives), ShortcutTargets (target of a .lnk: ShellLink on this computer, a table per MemoryFileSystem for the
                         demo and tests), LeftoverService (macOS: ScanAsync, ForBundle(bundleId) for the uninstall, Plan, Remove: one RunSession
                         RunKind.Leftovers, RevertAsync; never com.apple.*, never ThixCleaner, never an installed app / helper / same vendor,
                         Spotlight via mdfind, nothing when Spotlight cannot answer), RunRevert (revert a whole run, the rest through the helper) …
  Machine/               … DemoMachine (+ .Registry: SeedRegistry, SeedLeftovers) …
  Platform/              … Windows/ShellLink (+ .Read: ReadTarget) …
```

Under `src/ThixCleaner`:

```
  Pages/                 … RegistryPage (scan → table grouped by kind with check boxes → confirmation card → fix → result with "Rückgängig
                         machen" / "Im Verlauf ansehen"), LeftoversPage (the same for app leftovers, grouped by app), ReviewSteps (+ ProgressPanel:
                         the check box, two-line cells, Shorten, the cards and notes, OnDemoOf – the shared steps of both pages) …
  Texts                  … Texts.Registry (kinds, areas of ~/Library, icons) …
```

Tests line: `RegistryTests` (every kind found, the careful cases never, fix → backup → revert with HKLM through the helper, declined prompt,
policies and recheck, the demo computer, a real .lnk read in the sandbox, the page), `LeftoverTests` (the Mac demo, remove → revert, every item
checked again, Spotlight, ForBundle, the page).

Snapshots line: `main-registry`, `main-registry-confirm`, `main-leftovers`, `main-leftovers-confirm` are drawn on **every** host – a page of
the other system is pictured on the demo computer of its system (`ReviewSteps.OnDemoOf`), so the list of files is the same on Windows and macOS
(replace "`main-registry` (Windows) / `main-leftovers` (macOS)").

## (b) Tests added

`tests/ThixCleaner.Tests/RegistryTests.cs` (8):
- `Every_kind_of_problem_is_found_with_its_place_reason_risk_and_rights` – all seven kinds on MemoryRegistry + MemoryFileSystem, risk/admin/fix
  per kind, a Mac throws.
- `What_is_not_certain_is_never_a_problem` – variables, quoted/unquoted paths with arguments, rundll32 (also with its path), %windir% /
  SysWOW64, UNC, removable drive, unknown drive, unknown variable, bare names, unreadable folder, a path behind a link, open quotes, no program
  ending, the default value of Run, non-text values, System32 DLLs, MUI resources and LangID, Windows Installer / system component / update /
  nameless uninstall entries, entries whose folder, icon or uninstaller folder is there, extensions known to HKLM / chosen (UserChoice) /
  opened with a program (OpenWithList) / with a content type / a verb / an existing handler, unreadable or non-.lnk shortcuts, the desktop only
  at its top.
- `Fixing_is_one_run_with_its_backup_and_the_revert_puts_values_keys_and_shortcuts_back_HKLM_through_the_helper` – registry.reg content,
  the shortcut in items/, cleaner ids, RevertAsync with the elevated restore.
- `HKLM_goes_through_the_elevated_job_and_a_declined_prompt_leaves_it_alone` – declined → skipped "Administratorrechte abgelehnt.", one prompt
  for all, no helper when already elevated.
- `The_policies_refuse_in_the_business_layer_and_every_problem_is_read_again_before_it_is_fixed` – DisableRegistryCleaner (no run at all),
  DisableUninstall, a program that came back, a forged issue outside its keys, a shortcut outside its roots, nothing chosen, a Mac.
- `The_demo_computer_has_every_kind_and_leaves_the_careful_cases_alone`.
- `The_shell_reads_the_target_of_a_real_shortcut_in_the_sandbox` (Windows only: writes a .lnk with ShellLink.Write into TestData.Sandbox).
- `The_page_scans_confirms_fixes_and_reverts_on_the_demo_computer` (AvaloniaFact; `THIXCLEANER_SCREENSHOTS` keeps registry-done/-policy).

`tests/ThixCleaner.Tests/LeftoverTests.cs` (6):
- `The_mac_demo_has_leftovers_of_removed_apps_and_none_of_Apple_ThixCleaner_or_an_installed_app`
- `Removing_is_one_run_into_the_backup_and_the_revert_puts_every_folder_and_file_back`
- `Every_item_handed_in_is_checked_again_and_Apple_an_installed_app_or_another_place_stay`
- `Spotlight_decides_for_apps_outside_the_Applications_folders_and_without_an_answer_nothing_is_a_leftover`
- `The_leftovers_of_one_app_for_its_uninstall_whether_it_is_installed_or_not`
- `The_page_finds_confirms_removes_and_puts_back_on_the_mac_demo` (AvaloniaFact; keeps leftovers-done)

`PageWindow` (in RegistryTests.cs) is the small window helper of both page tests.

## (c) German README lines

Replace the two planned lines of the feature list with:

```
- **Registry** (Windows): findet verwaiste Einträge – fehlende gemeinsame DLLs, ungültige Programmpfade, alte Deinstallations- und
  Autostart-Einträge, den MUI-Cache entfernter Programme, ungenutzte Dateiendungen und defekte Verknüpfungen im Startmenü und auf dem Desktop.
  Im Zweifel ist nichts ein Problem: Programme auf USB-Sticks oder Netzlaufwerken, im Windows-Ordner oder hinter rundll32/msiexec gelten nie als
  fehlend. Vor dem Beheben kommt jeder Wert und Schlüssel als Schnappschuss und in `registry.reg` in die Sicherung; Einträge unter
  HKEY_LOCAL_MACHINE behebt ein Hilfsprozess mit Administratorrechten (Windows fragt einmal). „Rückgängig machen“ stellt alles wieder her.
- **App-Reste** (macOS): Ordner und Einstellungen von Apps, die nicht mehr installiert sind (Application Support, Caches, Preferences,
  Containers, Saved Application State, HTTPStorages, WebKit, Logs, LaunchAgents), nach App gruppiert mit ihrer Größe. Nie etwas von Apple, von
  installierten Apps (auch nicht außerhalb von „Programme“ – Spotlight wird gefragt) oder von ThixCleaner selbst; alles kommt zuerst in die
  Sicherung.
```

and the policy line: `- `DisableRegistryCleaner` lässt die Registry nur anzeigen.` (drop "*(mit der Registry-Reinigung)*"); `DisableUninstall`
also keeps the uninstall entries in the registry cleaner.

## (d) What a later merge must wire

- **Im Verlauf ansehen** only switches to `Section.History` (`MainWindow.Show`). When the history area offers a way to open one run (e.g.
  `HistoryPage.ShowRun(Guid)`), call it with `LastRun.Id` in `RegistryPage` / `LeftoversPage` (`_history.Click`).
- **Programs area (uninstall of a macOS app):** `LeftoverService.ForBundle(bundleId)` gives the leftovers of one app whether it is installed or
  not (never Apple's, never ThixCleaner's); remove them in the same run as the bundle (`session.RemoveFolder/RemoveFile(item.Path, item.Root,
  …)`), or through `LeftoverService.Remove([group])` as a run of its own.
- **Overview / health check:** `RegistryScanService.Scan()` (Windows, read only, ~0.4 s on a real machine) and `LeftoverService.ScanAsync()`
  (macOS) give the counts for a tile; `RegistryScanService.CleanerIdOf(type)` names the items of a run ("registry.shareddlls", "registry.apppaths",
  "registry.uninstall", "registry.startup", "registry.muicache", "registry.extensions", "registry.shortcuts"; leftovers: "leftovers") – these ids
  are not in the CleanerCatalog; the history may show them with `Texts.Of(RegistryIssueType)` / "App-Reste".
- **UiTests:** `Every_section_that_is_not_built_yet_shows_its_title_and_its_empty_state` still lists Registry and App-Reste; it passes (the start
  state shows Heading + EmptyText) – the merge may drop those two lines.
- **MainWindow** builds its menu once: in `main-leftovers*` on a Windows host the menu still shows "Registry" and the title bar "ANNA-PC" (the
  page itself shows the Mac demo). Rebuilding the menu / title on `Machine.Changed` would make those pictures fully Mac-like.
- `Pages/ReviewSteps.cs` (TwoLines without wrapping, Shorten, the step cards and notes, ProgressPanel) could move into `Controls/` if other areas
  want the same scan → confirm → result flow.

## (e) Deviations from / additions to DESIGN.md

- **Unused file extensions:** only the user's own (`HKCU\Software\Classes\.ext`), never `HKLM\SOFTWARE\Classes` – and an extension is kept when
  the machine knows it (HKLM), the person chose or used a program for it (FileExts UserChoice / OpenWithList / OpenWithProgids), or it has any
  value besides an empty default (content type, perceived type), a verb, ShellNew or any key besides an OpenWithProgids naming only gone handlers.
- **Broken shortcuts:** the user's Start menu (recursive), the Start menu of all users (recursive, administrator rights) and the user's desktop
  (top only); the public desktop is not read. Reading a .lnk needs `ShortcutTargets` (ShellLink.ReadTarget with SLGP_RAWPATH on this computer, a
  table per MemoryFileSystem in the demo/tests).
- **Obsolete uninstall entries:** only when the uninstaller, its folder and the install location (when given) are all certainly gone and the
  DisplayIcon (when given) too; entries of Windows Installer (msiexec), system components, updates (ParentKeyName / ReleaseType) and nameless ones
  are never touched. Removing one also obeys the policy **DisableUninstall** (skipped with its reason).
- **"Missing" is certain or nothing** (`ProgramPaths`): only `X:\…` on a fixed drive of the machine, outside the Windows folder, not a host program
  (rundll32, msiexec, regsvr32, cmd, powershell …), not behind a link, and the nearest existing folder above it can be read. RunOnce is not
  scanned (its entries are transient).
- **Recheck:** every chosen problem is read again right before the fix; what is no problem any more (or does not lie where problems of its kind
  lie) is skipped "Kein Problem mehr – übersprungen.".
- **App leftovers:** besides the installed apps' own ids, also a helper of an installed app (`com.x.App.*`), any app of the same vendor (the
  first two parts of the bundle id) and an app whose name is the last part are "installed"; the system's LaunchAgents/LaunchDaemons count as
  installed helpers; when Spotlight is missing or fails, nothing is reported. A helper's files (`com.x.App.helper.plist`) join their app's group.
  The page chooses every place by default (all goes into the backup); the action is "Ausgewählte entfernen" (DESIGN: "Ausgewählte beheben").
- **Registry page:** the safe problems are chosen after a scan, "Vorsicht" ones (shared DLLs, extensions) are not.
