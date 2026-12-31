# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.
**The binding design is [`docs/DESIGN.md`](docs/DESIGN.md)** (model, business layer, safety, the cleaner catalog, the UI of every section):
follow it, and when you must deviate, change DESIGN.md in the same commit and say so.

## What ThixCleaner is

A **cleaner and maintenance tool for Windows, macOS and Linux** in the family of the Thix apps – the ideas of CCleaner (health check, custom clean,
registry cleaner, startup manager, uninstaller, software updater, disk analyzer, duplicate finder), adapted to each operating system and to
the rules of the Thix apps. A desktop app with a window and – with "Anwendung ins Tray minimieren", on by default – a tray / menu bar icon, setup, autostart, over-the-air updates (optional full
auto update) and **ThixCloud** (= MatCloud, sibling repository `../MatCloud`, app id **`clean`**, the general sync). The golden rule:
nothing is removed without a journal entry, and by default everything goes into a backup first, so it can be reverted (DESIGN.md).
UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Einstellungen › Allgemein) overrides it
at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`SyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

**Tray-Standard (entschieden 13.12.2026):** "Anwendung ins Tray minimieren" **on**, autostart **on** – the schedule and the smart cleaning run
in the process of ThixCleaner and would silently stop after the window closed with it off; `AppSettings.MinimizeToTray` defaults to `true`, so
an installation without a stored value keeps running in the tray. macOS (menu bar icon, in the Dock only while a window is open) is untested on a Mac.

**State:** everything of DESIGN.md is built – **no stub page is left**. The scaffolding (taken from ThixDock: setup, updates, autostart,
tray, the cloud sign-in and the generic sync, self test, snapshots, CI, the generic controls), the **foundation** (the machine abstraction
with the demo computers, the models, the store (Profile, Exclusion, CookieKeep, Run, RunItem), SafetyGuard, AccessGuard, BackupService +
RunSession, RevertService, ElevationService, HistoryService, the profile / exclusion / cookie services, the sync of the four collections)
and the **features** on top of it: the complete cleaner catalog with analysis and clean, the health check, the schedule and the command
line (area "clean"), Verlauf, Profile and the settings of the cleaning (area "history"), Registry and App-Reste ("registry"), Autostart,
Programme and Software-Updates ("startup"), Speicher and Duplikate ("disk"), and **Tweaks** (catalog, states, plan, apply / Standard as one
run, the way back, the elevated allow-list, DisableTweaks, the sync of the tweak sets, the demo seeds, the page with its detail, the
confirmation sheet and the result with the restarts on a click). macOS code is built and tested on the macOS demo computer
and in CI; it has not been tried on a real Mac yet. What really remains is listed under **Open points** at the end.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), **AvaloniaEdit 11.4** (LogView: protocols and program output), SQLite (Microsoft.Data.Sqlite). The app
follows MatDesign's rules DESK, TRAY and SETUP. Accent **`#4D7C0F`** (lime 700).

## Safety while working here

ThixCleaner deletes things. **Never run a clean, registry fix, uninstall, software update or startup change against this real computer** –
not in a test, not in a development run, not "just to try". Tests work in temp sandboxes and in memory (`TestData`: own data folder, token
store in memory, no policies, `ProcessRunner.ForTests` answers every program, `FileSystemActions.ForTests`, `Ui.OpenExternalForTests`, and
**the machine is an empty one in memory**: `Machine.Use(MachineContext.InMemory())` – a test fills its `MemoryFileSystem` / `MemoryRegistry`
/ `ScriptedCommandRunner`, uses `Machine.UseDemo(platform)`, or real files in `TestData.Sandbox` with `KnownPaths.ForSandbox`). The snapshots,
the self test and `THIXCLEANER_DEMO` run on the demo computer. Reading (an analysis) in a development run is fine; the opt-in
`ReadOnlyEndToEndTests` read this computer behind guards that refuse every change. The setup test writes and
removes its own key `HKCU\Software\ThixCleanerTests` and nothing else.

## Build / run / test

- `dotnet build ThixCleaner.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test tests/ThixCleaner.Tests` – `UiTests` (title bar with the computer, the menu of DESIGN.md in order with its keys (1 … 9, 0 Verlauf,
  Profile without one), every page
  light/dark, every section with its title and the search pages before their first search, the settings tabs and policies, the snapshot,
  word mark, version, tray with its own items, no colour of its own, the copies of MatDesktop and MatCloud unchanged), `ControlTests`
  (ActionBar, LogView, the empty state), `SyncTests` (sign-in with password, in the browser and from MatLauncher against `FakeCloud`, a
  round, a removed device, two computers sharing profiles, exclusions, cookies and the summaries of runs without a path; a delete made while
  a push reads its rows, an own run the cloud holds newer is stamped again; the token goes into the Keychain through the input of
  `security -i`), `PlatformTests` (setup, autostart, updates, the install options with `--minimize-to-tray`; an update never cuts a run, an interrupted run keeps what the elevated helper
  did, a failed full auto update is not tried again for 12 hours, the update channel script `scripts/update-channel.sh` and its per-build
  packages, every branch builds, the Mac bundle's Info.plist asks for System Events and its signature keeps the permissions, the
  LaunchAgent starts the app only while it is there and is repaired after a move), `MachineTests` (paths of both systems, the file system
  in memory, real files in a sandbox into the backup and back, a junction / symbolic link never entered, the registry snapshot and .reg,
  the programs, the demo computers with the catalog, the helper's moves and deletes through checked handles (Windows) or descriptors (macOS) on
  real files – a folder swapped for a link leads nowhere; on a Mac also its folders made, files written (a hard or symbolic link in their place
  replaced, never written into; an append to one refused) and owners given through descriptors, a link above refused, a small file read as
  data never through a link or a FIFO, and the move across volumes (tried on one volume) keeping bytes, write time and extended attributes,
  a link made again, never a set-id bit, never over an entry; the drive and free space of a folder not made yet), `BackupTests` (every SafetyGuard rule – also device
  paths, local admin shares and links above a chosen folder –, the backup modes, the limit and the pre-check (a folder backed up while the limit lasts, as the plan said), the free space of the
  backup's drive (a shortfall answered like the limit, also by a run without a plan and by the elevated helper's part, the drive named;
  1 GB or 5 % stays free), pruning (a failed
  release never releases newer backups), deleting a backup, runs, reverts and the release of backups one at a time across processes (a second
  lock holder on the data folder refuses them with RunBusyException, ours refuses it, a revert holds the lock at the prompt; a real process
  holding work.lock refuses a run and lets go when it is killed), registry in a run and back (a value or key written again since is never
  overwritten, a key deleted in part stays revertible, other names of keys and the policies never changed; the kinds .NET cannot read raw
  into the snapshot, `hex(n)` in registry.reg and back, a key with a value that cannot be read never removed, such a value never removed,
  written over or written back over), the elevated job file (only
  the catalog's admin rules, fixed commands and the features' registry places, each only with its feature's cleaner id; with administrator
  rights – the helper or the app run as administrator – only a change an elevated ThixCleaner made there goes back there, its receipt in
  `HKLM\SOFTWARE\ThixCleaner\Receipts`: a forged Run / RunOnce value, a forged "created key" refused; a helper without its result still counts what it did; on
  macOS it gives back only the folders it made, the deepest first), an interrupted run (a folder removed half way is in the run and comes back), empty folders
  into the backup and back, rules remove only the folders they emptied, file age from creation and write time, a folder put back in part,
  decomposed umlauts of a Mac, an app removed whole or not at all), `OwnershipTests` (the owners of macOS: the helper's record next to the item,
  a user revert of an item of root or into a folder the user may not write waits for the helper, the helper's owner changes of exactly the
  folders it made (`IFileSystem.ChangeFolderOwner`, played by `MemoryFileSystem.OwnerChanges`), from the deepest up (nothing handed over lies on
  the way of a later call), never a set-id bit, never a link or a file, a record of another item, a link, a folder, a file of another account
  or a too big one not read, an owner that could not be read (nobody) recorded as unknown and left to the restore, an incomplete record or an
  entry it cannot give leaves those folders as made and says so, a declined prompt, a backup without a record, Windows untouched; the lstat of
  this computer read in the sandbox only on a Mac), `FoundationTests` (store and tombstones, "Standard", the
  checks of the services, the policies, the catalog tree, the history, the samples).
  The areas: `CatalogTests` (ids unique and described; every browser with cache / cookies / history / session, its risk, blocking processes
  and revertibility; developer, admin and caution cleaners never selected by default; every root of both demos inside its known folder and
  never in a protected tree; never passwords, autofill, bookmarks, the browsers' databases or another Thix app's data; every Chromium profile;
  the Thix apps lose only old logs and update leftovers; the recent lists keep Explorer's Quick Access and the Finder's sidebar),
  `CleanTests` (+ `CleanUiTests`: each file once for the most specific cleaner, the cleaners not chosen inside a chosen root spared before
  the analysis as after it, a place below a folder that may not even be looked at needs administrator rights instead of failing the
  analysis, a cancelled analysis, admin cleaners and Safari without full disk access, a clean through one run with journal, backup, progress and the
  recycle bin with original paths and its revert, BackupMode Important / None, the macOS Trash and the DNS cache through the in-process
  elevated job, one elevated job for all admin cleaners, quiet runs, a declined prompt, a running Edge and Refresh, kept cookies and the
  Firefox history without its bookmarks on real SQLite files in a sandbox (the revert merges the rows into the database as it is now: a
  new bookmark stays, a left -wal refuses), profile runs with own folders, only the chosen findings, the
  health check of both demos with speed and security and "Alles bereinigen", the schedule and smart cleaning (a scheduled run that cannot
  start is tried once per due moment; a due one waits while another run – also one of another process, its running.lock held – is in
  progress, "Bei der Anmeldung" too; expired backups released every hour, never under a run or a revert), the tray waits and says so – the
  menu it shows follows a run of this or another process by itself and never stays disabled after it, nor after a revert or a release of
  backups on another thread –, a failure before a run has its session (the kept cookies, the exclusions) leaves no run in progress and no lock,
  a run another process began during the analysis wins the lock (the schedule waits quietly and runs at the next tick, `--clean` exit code 4, the tray and the window say so as a
  note), a real second ThixCleaner process (`dotnet ThixCleaner.dll --clean` on the demo computer with a data folder of the test, after its
  health check named the demo) waits for the lock with exit code 4, the
  confirmation naming a full drive of the backup, the command line (an unexpected error to stderr and its log, exit code 1, never a problem
  report of the window), releasing
  the backups, the $I formats; two CleanerTrees on one window, the clean page and the overview on both demos light and dark, the overview's
  promise by backup mode without the question, the confirmation's "Alles" only when nothing is final),
  `HistoryTests` (the history of both demos: filters Art / Gerät / Sicherung, search, order, pages; a whole run and checked items put back
  with the outcome of every item and a taken place; a recycle bin entry by its original name, back only with its $I file; "Bereinigt"
  counts what went; a missing backup and the marked protocol line; a run of another device; deleting a
  backup; an expired backup and the export of the protocol; opening a backup; deleting all backups; the rules of the way back that apply to
  a run in its explanation and its question; the tray's revert only after the question of Verlauf; the next expiry written one way on every
  page), `ProfileSettingsTests` (a profile
  created / changed / deleted with the errors at their field and tab, "Standard" protected and following the defaults, the cleaners of the
  other system kept, the schedule fields; exclusions and cookies CRUD in the settings; backup mode and limits, all backups deleted; this
  device's profile and the smart cleaning; LockConfiguration and RequireBackup in every view and in the business layer; the Mac demo),
  `RegistryTests` (every kind found, the careful cases never, fix → backup → revert with HKLM through the helper, a declined prompt, the
  policies and the recheck, the demo computer, a real .lnk read in the sandbox, the page), `LeftoverTests` (the Mac demo, remove → revert,
  every item checked again, Spotlight (nothing when it cannot answer), ForBundle (never the data of another installed edition or copy), the
  page, RequireBackup over the limit), `StartupTests` (StartupApproved like Task Manager, disable / enable / delete and their revert,
  BackupMode None and RequireBackup, a real shortcut of the startup folder, HKLM through the helper, forged entries refused, ThixCleaner's
  own autostart only shown, schtasks with German and English headers in the console's code page, the startup tasks of packaged apps
  (Get-AppxPackage + manifests, the five states and the manifest's default, only `State` written and back, named by the task in Verlauf, a
  policy read only, never deleted, forged tasks refused, a `State` that cannot be read left alone, a state key that may not be read a note, a
  listing that is no JSON – Constrained Language Mode – a note on the page),
  command lines, LaunchAgents with
  bootout / bootstrap, login items through osascript and the Automation hint of a refused Apple event, the page and its way back after
  "Löschen"),
  `ProgramTests` (uninstall entries of both views, an orphaned entry into the backup and back, DisableUninstall and the protected ones, the
  vendor's uninstaller through the shell as final, a Mac app with its leftovers into the backup and back, a running / Apple / forged app
  refused, the page and its way back after "Eintrag entfernen"), `SoftwareUpdateTests` (winget with German and English headers, a missing
  or failing winget, Homebrew JSON and mas, the
  kept check and the final commands, only programs of the last check, the macOS demo, the page), `DiskTests` (categories by extension, tree
  sizes, both demo computers, a link never entered, cancel and the folder checks, removal → backup → revert with the scan counted down, a
  drive or the Windows folder never lets the system go, exclusions and BackupMode None, the page; an item that needs administrator rights comes
  back through the helper after the question of Verlauf), `DuplicateTests` (content only after a
  size match, every criterion, hidden / system / links / unreadable, the checks of a search, the selection helpers and never a whole group,
  removal → backup → revert, a changed file or one without its other copy stays, a macOS package never entered, the same folder under two
  names is one folder and a file is never its own other copy, both demo computers, the page; a copy that needs administrator rights comes back
  through the helper after the question of Verlauf), `TweakTests` (exactly the vetted tweaks, a
  standard for every change, nothing SafetyGuard protects or that lowers security, German texts, the community-only ones "Wirkung nicht
  garantiert", 11 recommended on Windows; the states and their precedence – a value of another type (REG_BINARY for a DWORD, a DWORD for a text)
  and flags that are no number never written, either way, with their reason; apply /
  Standard as one run and back through Verlauf – keys a tweak made go again in any order, a value written since never overwritten, the exact
  type of a macOS value; the feedback frequency – Microsoft's "Nie" (0 / 0) applied too, "Standard" removes both values; BackupMode None and
  RequireBackup; a full drive of the backup named by every item (never "Nichts sichern"), the other way named by side, the Mac deciding its
  backup like the registry; DisableTweaks – a run of "Standard" never goes back under it, an unreadable policy
  file of macOS sets it –; forged ids and plans, managed tweaks; HKLM through the in-process helper and its allow-list with a test catalog, a
  forged job and a forged Restore refused (`AllowsElevatedRestore`), a protected HKCU key never escalated, also on the way back; Windows' own
  2 of "Personalisierte Angebote" as standard; a tweak applied in part and the summary in values; a BusinessException of BeginRun /
  BeginRevert passed on (RequireBackup; RunBusyException while another holder has the lock of the data folder – apply, Standard and the way
  back of the page, Verlauf and the tray refused, nothing changed, no run, no lock of ours left); a cancelled run completed as Abgebrochen and
  revertible, an unexpected error completed with errors – no run in progress, no lock, the tweak set written either way; every way back
  (Verlauf's items, the tray's as the user) writes this device's tweak set again; the restarts – only this session's Explorer, refused when
  elevated –; macOS: a write not confirmed or kept at another value still recorded and revertible, unreadable managed preferences count as
  managed, a domain that does not exist answered either way, the Desktop of the Screenshot app as standard, Siri's 1 (consent) the person's own
  value, `VerifiedThrough` 27 only where Apple's guide documents the switch, the helper never runs a preference's way back; two computers
  sharing their tweak sets against FakeCloud; the set's id from the MachineGuid through a rename, the row of an older version gone; both demo
  computers) + `TweakUiTests`
  (the page on both demo computers: the menu entry after Autostart, the toolbar above the table grouped by area, filter / search / area /
  order, the states and hints – "Admin" only for HKLM –, at the smallest window's width every name and badge whole (the hints under the name,
  the column "Hinweise" left out), the choice never managed, the confirmation sheet with the exact values (each key once,
  every value name whole, the notes naming their tweaks) and "Abbrechen", at the smallest window's width with many notes, the run with its
  result (a restart only on a click, at its note in the card, the card updated after it; a tweak applied in part), the way back; the table
  keeps its height in a short window; a BusinessException of BeginRun and DisableTweaks set meanwhile shown with no run, RunBusyException as a
  note (warning) with the choice kept, and the result card's "Rückgängig machen" waiting the same way; DisableTweaks only shows (no check box
  column); the detail with its tabs, facts and buttons; the offer of another device; a run of tweaks in Verlauf – "Geändert" with its icon, the value names,
  no sizes, its own restart rule – and back; the tray's "Letzten Lauf rückgängig machen" of a run of tweaks after the question of Verlauf,
  the tweak set at once).
  `ReadOnlyEndToEndTests` is **opt-in** (`THIXCLEANER_E2E_READONLY=1`, Windows; without it the test returns at once): the read-only
  analyses against THIS computer – every cleaner of the catalog, the health check, the registry scan, the value kinds .NET cannot read
  (HARDWARE\DESCRIPTION\System), the startup list with the real `schtasks /query` and the Get-AppxPackage listing (a state Windows keeps for a
  task the manifest of an installed package declares and that is not listed fails it), the programs, the real `winget upgrade` listing
  parsed, the disk analysis of %TEMP% – behind guards that refuse every file write outside the test's data folder, every registry write, every elevated start and every other command, with a before/after
  snapshot of what a clean would take; `THIXCLEANER_E2E_REPORT=<file>` also writes the summary there. Never turn a guard off.
  `THIXCLEANER_SCREENSHOTS=<folder>` keeps the screenshots. One test file per area.
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of
  `UiLoop` (`using static ThixCleaner.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job
  it ran: in a window at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is
  gone, and closes the windows a test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and
  `--blame-hang-timeout` (`WorkflowTests`): a test that hangs is named and ends the job.
- `THIXCLEANER_DEMO=1` (or `windows` / `mac`) runs the app on the demo computer (`DemoMachine`, DESIGN.md) with a data folder of its own in
  the temp folder (fresh at every start) and the samples with their history.
- **Snapshots:** `dotnet run --project src/ThixCleaner -- --snapshot <folder> [--language en]` draws every window headless (German without
  `--language`) (light, dark, 1x, natural size)
  on the demo computer of this system with `SampleData` (profiles, exclusions, cookies, the demo history), pinned clock 30.11.2026 14:32,
  version 1.0.0, computer ANNA-PC (on a Mac: "Annas MacBook Pro"): `setup-*`, the scenes of the pages (`main-overview` (after a check),
  `main-clean` (tree + results), `main-clean-confirm`, `main-clean-confirm-drive-full` (the drive of the backups nearly full for this picture
  only: `DemoMachine.NearlyFullBackupDrive`), `main-clean-done`, `main-registry`, `main-registry-confirm`, `main-leftovers`,
  `main-leftovers-confirm` (both on every host: a page of the other system is drawn on that system's demo computer, `ReviewSteps.OnDemoOf`),
  `main-startup`, `main-startup-entry`, `main-startup-package` (the startup task of the new Teams, a packaged app; on a Mac the login item
  of Spotify), `main-tweaks`, `main-tweak`, `main-tweak-changes`, `main-tweaks-confirm`, `main-tweaks-done` (drawn from a plan, nothing
  changed), `main-tweaks-mac`, `main-tweak-mac`, `main-tweaks-confirm-mac` (each on the demo of its system), `main-programs`, `main-program`, `main-software-updates`, `main-disk` (drives), `main-disk-scanning`,
  `main-disk-result`, `main-disk-files`, `main-duplicates-search`, `main-duplicates`, `main-history`, `main-run`, `main-run-items`,
  `main-run-protocol`, `dialog-revert-question` (the question of "Rückgängig machen" and of the tray's "Letzten Lauf rückgängig machen", the
  dialog alone: `SnapshotScene.Capture`), `main-profiles`, `main-profile`, `main-settings`, `main-settings-backup`, `main-settings-exclusions`,
  `main-settings-cookies`, `main-settings-schedule`, `main-cloud`, `main-cloud-code`, `main-updates`, `main-about`, `main-folded`), `toast`,
  `tray-icon-{windows,macos}`. **Every page lists its own pictures** in `public static IEnumerable<SnapshotScene> Scenes()` in its file;
  `Snapshot.MainScenes` only lists the pages. Look at the pictures after a UI change.
- `ThixCleaner.exe --self-test <report>` checks the published (trimmed) program on the demo computer: JSON, SQLite with the samples and the
  demo history, a revert with journal.json, a profile run whose administrator part goes as a real job file with its SHA-256 through the
  elevated helper and back, `--health-check`, install options, the token store, COM shortcut, every section of the window, the setup window.
  CI runs it after every Windows publish.
- `ThixCleaner --elevated-job <job.json> <sha256>` is the elevated helper run (ElevationService; Program handles it before Avalonia).
- `ThixCleaner --clean [profile]` cleans headless (`CleanCommand`; exit code 0, 1 errors, 2 arguments or profile, 3 cancelled, also by Ctrl+C,
  4 busy – another run or revert of ThixCleaner is in progress (`BackupService.IsAnyRunActive` before the analysis, `RunBusyException` of the
  lock after it), nothing was cleaned; it runs the housekeeping of the backups first, not while another one holds the lock) and
  `ThixCleaner --health-check` prints the four areas of the health check; with `THIXCLEANER_DEMO=1` on the demo computer. Both have their
  own crash handling (`CleanCommand.InstallCrashHandling` instead of `ProblemReports.Install`): an unexpected error goes to stderr and into
  `logs/command-line-yyyyMMdd.log`, exit code 1. On Windows the
  output appears in cmd / PowerShell or when redirected to a file or pipe (not under `dotnet run` in Git Bash / mintty).
- **The MatCloud contract** (`src/ThixCleaner.Core/MatCloud/`) is a COPY (1.17.0, the first contract with `CloudApps.Clean`): never edit it here.
  Copy it again with `node ../MatCloud/tools/contract-copy.js src/ThixCleaner.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged`
  holds it. The app id `clean` is `CloudApps.Clean`, used through `AppInfo.CloudAppId`.
- **MatDesktop** (`src/ThixCleaner/MatDesktop/`) is a COPY from MatDesign (0.6.8): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
  The menu of the program on macOS is MatDesktop's (`MatAppMenu.Install` in `App.Initialize`; no `UseMatAppMenu()`: the program's own
  `MacOSPlatformOptions` set `DisableDefaultApplicationMenuItems`, which the menu reads): "Über ThixCleaner" opens the main window on About, "Einstellungen …" (⌘,) on the settings, "ThixCleaner beenden" (⌘Q) ends it like the tray's "Beenden".
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixCleaner/Assets`
  (see branding/README.md). The logo: a broom with two sparkles on a lime tile.
- `THIXCLEANER_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixCleaner.app` (Dock icon; Info.plist with the usage descriptions – NSAppleEventsUsageDescription for
  the login items must stay; signed with `MAC_SIGN_IDENTITY`, a code-signing certificate of our own, so the macOS permissions survive
  updates, else ad hoc), the update zip and the dmg. `scripts/update-channel.sh` holds the decisions of the CI's channel publish (tested).
- **Linux** (x86-64): `scripts/package-linux.sh` builds `ThixCleaner-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/ThixCleaner`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an empty
  desktop in the CI job `linux`. There: cleaning, disk space, duplicates, history, profiles. Not there: registry, autostart, programs,
  software updates, the health check's parts of Windows. The three scripts and `LinuxApp.cs`, `LinuxFiles.cs` (temporary files belong to one user) are COPIES from MatLauncher (`tools/linux`;
  package, places and limits: its docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs
  ../ThixCleaner`.

## Map

```
src/ThixCleaner.Core     (no UI) models, business layer (static classes), infrastructure, native code
  MatCloud/              COPY of MatCloud's contract 1.17.0 (the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Machine/               namespace ThixCleaner.Core.Machines (plural: a namespace "Machine" would hide the class Machine in ThixCleaner.Core.*):
                         Machine (static: Files, Registry, Processes, Commands, Paths, Platform, IsElevated, ComputerName, IsDemo, BackupFolder;
                         UseThisComputer / UseDemo / Use) + MachineContext (ThisComputer, InMemory), OsPlatform, MachinePath + Wildcard (paths of
                         both systems), IFileSystem + FileEntry + DriveSpace (DriveOf: the drive of a path with its free space) + UnixOwner
                         (PhysicalFileSystem + VerifiedPaths: the checked handles / descriptors of the helper, MemoryFileSystem + OwnerChange),
                         IRegistry + RegistryValue +
                         RegistryPath + RegistrySnapshots + IncompleteSnapshotException (WindowsRegistry: the kinds .NET cannot read raw through
                         RegQueryValueEx / RegSetValueEx, MemoryRegistry), IProcessList (the session of this process and what runs in it;
                         SystemProcessList, MemoryProcessList),
                         ICommandRunner (ProcessCommandRunner, ScriptedCommandRunner), KnownFolder + KnownPaths, DemoMachine (+ .Windows, .Mac,
                         .History; DemoBuilder, DemoHistory, DemoBrowserData: real SQLite cookie/history databases; one seed file per area:
                         .Clean (SeedClean: Brave, Vivaldi, Opera, Opera GX with their Mac apps, sessions, Yarn, Teams/Discord/VS Code on the Mac,
                         recent items, the Thix apps on the Mac, ipconfig / cmd / dscacheutil / killall answer), .Registry (SeedRegistry,
                         SeedLeftovers), .Startup (SeedStartup, SeedPrograms, SeedUpdates: real .lnk shortcuts, schtasks, winget, brew, mas,
                         osascript answers, the packaged apps of Get-AppxPackage with their manifests and states, the Mac apps with their data), .Disk (SeedDisk: big files of every category, a game in Program Files
                         (x86), pagefile / hiberfil as system files in use, an unreadable folder, a junction / symlink; SeedDuplicates),
                         .Tweaks (SeedTweaks: the version of Windows / macOS, tweak values applied, in part, of their own, managed, one not
                         available; the Mac's defaults in memory)), Preferences (PreferenceValue: a macOS preference with its exact type),
                         MemoryDefaults (the defaults tool in memory, routed by ScriptedCommandRunner.Route; MissingDomainFails: the
                         export of a missing domain answered like defaults read)
  Models/                CleanerEntity (Id, CreateDate, UpdateDate, SyncState, SortName() – the base of every own row), CleanerDefinition (+ FileRule,
                         Category, Risk, Revertibility, CleanerAction, CleanerGroup, CleanerCategory), CleanProfile (+ IncludeFolder, Schedule,
                         ScheduleKind, ProfileInput, ExclusionRule, ExclusionKind, ExclusionInput, CookieKeep, CookieKeepInput), CleanRun (+ RunKind,
                         RunTrigger, BackupState, RunOutcome, RunItem, RunItemKind, RunItemOutcome), Backup (BackupMode, BrowserCloseMode, BackupNeed,
                         BackupPlan, RunStart, RunProgress, ItemOptions, RevertResult, PruneResult, BackupJournal, RegistryItemData), ElevationJob
                         (+ JobOperation, JobOperationKind, ElevationResult), Ownership (OwnershipRecord, OwnedEntry), HistoryQuery (RunQuery, RunSort, RunPage, ItemQuery, ItemPage,
                         HistoryTotals), CleanScan (ScanRequest, ScanFinding + FindingState, ScanLocation + ScanLocationKind, ScanResult (Only,
                         Spared, Find), ScanProgress, CleanOptions, CleanPreview, CleanResult, RecycleBinItemData, HealthReport + HealthSection +
                         HealthArea + HealthState, DueRun, SmartCleaningResult), RegistryIssue (+ RegistryIssueType, RegistryFix), AppLeftover
                         (LeftoverArea, LeftoverItem, LeftoverGroup), StartupEntry (+ StartupSource, InstallScope, StartupState, StartupImpact,
                         PackagedTaskState, StartupList, StartupSummary, StartupItemData, ChangeResult), InstalledProgram (+ ProgramLeftover), SoftwareUpdate
                         (UpdateTool, OutdatedProgram, UpdateToolState, UpdateCheck), DiskAnalysis (FileCategory, DiskScanProgress, CategoryUsage,
                         DiskEntry, DiskScanResult, DiskRemovalRequest, FileRemovalResult), Duplicates (DuplicateCriteria, DuplicateKeep,
                         DuplicateSearch, DuplicateProgress, DuplicateFile, DuplicateGroup, DuplicateResult, DuplicateRemovalRequest), AppSettings
                         (+ CloudSettings, ThemeChoice; MinimizeToTray = "Anwendung ins Tray minimieren", on by default; the main window WindowX /
                         WindowY / WindowWidth / WindowHeight / WindowMode – MatDesktop's
                         MatWindowPlacement, only SettingsService.Remember writes it), InstallerConfig (+ InstallChoices, SetupRequest), LogLine, DataPalette, BusinessException
                         (+ RunBusyException: another run or revert holds the lock), Tweak (TweakDefinition + TweakChange: RegistryChange, RegistryBitChange, PreferenceChange; TweakCondition, TweakPolicy,
                         TweakCategory, TweakEffect, TweakState, ChangeSide, TweakEntry, TweakChangeState, TweakList, TweakQuery, TweakSide,
                         TweakStep, TweakSkip, TweakPlan, TweakResult, TweakHistoryEntry, TweakSet (synced "tweaks"), TweakOffer,
                         PreferenceItemData)
  Business/              SafetyGuard (+ RemovalRules), AccessGuard, BackupService + RunSession (the golden rule), RevertService, ElevationService
                         (+ FeaturePlaces: which feature's cleaner id changes which HKLM place; HelperReceipts: what an elevated ThixCleaner changed
                         at those places, in HKLM\SOFTWARE\ThixCleaner\Receipts – only that goes back there with administrator rights),
                         MacOwnership (+ RestoreTrace: the owners of macOS through the backup and back), MacPackages,
                         FileRules, HistoryService, HistoryActions (the protocol as lines with the errors marked, "Protokoll exportieren…" through
                         Machine.Files and never into a protected tree, "Alle Sicherungen löschen"), ProfileService, ExclusionService,
                         CookieKeepService, SettingsService, SyncService (+ CleanerSyncItems: the items of the general sync; runs as summaries),
                         DataEvents, AccessPolicy (LockConfiguration, DisableCloud, DisableUpdates, DisableRegistryCleaner, DisableUninstall,
                         RequireBackup, DisableTweaks), AutostartService, InstallService, InstallerOptions (SETUP-08: installer.json offers desktop
                         shortcut, autostart – on –, automatic updates and minimizeToTray – on –; --quiet / --update / --configure with
                         --desktop-shortcut / --autostart / --automatic-updates / --minimize-to-tray=yes|no, a wrong value = exit code 2), UpdateService,
                         MacAppBundle, CommandLine (shell-like
                         split/join), SampleData (profiles, exclusions, cookies; the demo history on the demo computer).
                         Cleaning: CleanerCatalog (+ .Definitions: the complete catalog of DESIGN.md – Windows user and admin, the Chromium family
                         Edge, Chrome, Brave, Vivaldi, Opera, Opera GX with every profile "Default;Profile *", Firefox, Safari, Teams, Discord, Slack,
                         Spotify, Zoom, developer caches, Thix apps "Thix*/logs" and "Thix*/updates", macOS), ScanService (analysis: per cleaner and
                         place, each file once for the deepest root, lazy, cancellable, progress; recycle bin with $I original paths; databases
                         counted; Refresh after a browser closed), CleanService (one RunSession: rule roots deepest first, recycle bin / Trash
                         entries, BrowserData, DNS and clipboard commands, admin cleaners as ONE elevated job, quiet runs skip them; Preview = the
                         confirmation; RunProfileAsync; ReleaseBackups = HistoryActions.DeleteAllBackups), BrowserData (SQL on a copy: Chromium
                         cookies/history, Firefox moz_cookies and places.sqlite without its bookmarks, Safari History.db; a database with
                         -wal/-journal is left alone), HealthCheckService (privacy + space; + .Checks: speed = StartupService's entries, security =
                         the outdated programs of the last search of SoftwareUpdateService – it never searches itself; CleanAllAsync = the safe
                         part), ScheduleService (LastDue, NextDue, IsDue, DueRuns, SmartCheck), CleanCommand (--clean [profile], --health-check;
                         its own crash handling: stderr + ProblemReports.WriteCommandLineError, exit code 1).
                         Registry and leftovers: RegistryScanService (the seven kinds of problems, careful by rule, Recheck before a fix, CleanerIdOf
                         "registry.*"), RegistryFixService (Plan, NeedingElevation, FixAsync: one RunSession RunKind.Registry, HKLM / all-users Start
                         menu as one elevated job, policies DisableRegistryCleaner + DisableUninstall; RevertAsync), ProgramPaths (TargetState
                         Present/Missing/Unknown: ProgramOf a command line, Expand %VARIABLES% with the machine's folders, StateOf a path,
                         RememberDrives), ShortcutTargets (target of a .lnk: ShellLink on this computer, a table per MemoryFileSystem for the demo
                         and tests), LeftoverService (macOS: ScanAsync, ForBundle(bundleId) – also the leftovers of ProgramService's uninstall –,
                         Plan, Remove: one RunSession RunKind.Leftovers, RevertAsync; never com.apple.*, never ThixCleaner, never an installed app /
                         helper / same vendor, Spotlight via mdfind, nothing when Spotlight cannot answer), RunRevert (the one way back of every
                         page: as the user, the rest through the helper – AllAsync directly, RestOfAsync after the question of Verlauf, also Speicher
                         and Duplikate; AsUserAsync for the tray and the notification; RegisterFollowUp: what follows every revert of a kind of
                         run – the tweak set).
                         Startup, programs, updates: StartupService (+ .Mac: LaunchAgents, login items; the way back of a login item is registered by
                         a module initializer; + .Packaged: the startup tasks of packaged apps, only their value "State" switched), ProgramService
                         (uninstall entries / app bundles + their leftovers), SoftwareUpdateService (winget, brew, mas; the last check kept in
                         software-updates.json of the data folder), parsers WingetOutput, BrewOutput (+ MasOutput), ScheduledTaskOutput (schtasks
                         CSV, localized headers), AppPackages (the Get-AppxPackage listing as JSON, the StartupTask of an AppxManifest.xml),
                         ShortcutFile (.lnk read/build), Plist (XML; binary via plutil), WindowsCommand (split / expand / program path).
                         Disk: DiskAnalyzerService (Drives, LabelOf, CheckFolder, CategoryOf, Scan: own folder walk with progress/cancel, links
                         counted never entered, unreadable counted, other volumes below "/" left out; RemovalRefusal, PlanRemoval, Remove = one
                         RunSession of kind DiskCleanup with the scanned root as allowed area, AfterRemoval/AfterRevert, ShowInFolder),
                         DuplicateService (DefaultFolders, Validate, Search: name/size/date keys, SHA-256 only after a size match – first block, then
                         streamed whole file; SelectAllBut, Toggle, CheckSelection: never a whole group; SelectedBytes, PlanRemoval, Remove = one
                         RunSession of kind Duplicates, a file stays when it changed or no other copy is left; AfterRemoval, Refresh, ShowInFolder)
                         Tweaks: TweakCatalog (+ .Windows, .Mac: the vetted tweaks as data; ById, FromCleanerId, CategoryName; IsElevatedPlace +
                         AllowsElevated + AllowsElevatedRestore: the elevated helper's allow-list from the compiled catalog), TweakService
                         (RevertRefusal: the guard of DisableTweaks for a run of "Standard", RevertService.RegisterGuard; + .State: the states and their
                         precedence, the targets; .Windows: the registry through RunSession, HKLM as one elevated job, a refused HKCU write never
                         escalated, a value of another type never written, Polish: name, no bytes, the real reason of a change without a backup,
                         CreatedKeys of the tweak on each of its values; .Mac: defaults read / write / delete / read back, the backup decided like a
                         registry value's (RunSession.DecideBackup), items of kind Preference, the way back, the guard and the follow-up registered
                         by a module initializer; .Sync: ThisDeviceSetId (from MachineGuid / IOPlatformUUID, else the computer's name; the row an
                         older version wrote under the name goes), Offers, HideOffer, PlanOfferAsync, RememberThisDeviceAsync – the follow-up of every revert of a run of
                         tweaks, never throws; ListAsync, Query, PlanAsync, ApplyAsync (nothing fails between BeginRun and its guard: a cancelled
                         run completes as Abgebrochen, any other error through Abort), ResetAsync, RevertAsync = RunRevert.AllAsync, HistoryOf,
                         RestartAsync),
                         MacDefaults (export as typed XML, write, delete, managed preferences; domains and keys checked, argument lists only)
  Infrastructure/        CleanerStore (SQLite cleaner.db: one table per EntityKind Profile, Exclusion, CookieKeep, Run, TweakSet – SyncId, Name, Data = JSON,
                         ClientUpdateDate, SyncState + the audit columns; tombstones for the cloud; RunItem with real columns, local only; Json and
                         ReadableJson), GermanText (sizes, counts, dates of the business layer's texts), SettingsStore, TokenStore (DPAPI /
                         Keychain), CloudClient, ProcessRunner, AppPaths (data, cleaner.db, settings.json, backups/, updates/, logs/), AppInfo
                         (version, channel, CloudAppId), AppClock, Log, ProblemReports (+ the log of the command line, never shown by the window),
                         RunLock (running.lock: a run alive in another process), WorkLock (work.lock of the data folder: one run or revert at a
                         time across every ThixCleaner process – BeginRun / BeginRevert take it, Prune and deleting backups too); GermanText.Quoted
                         (a name in „…“, its own quotes nested as ‚…‘)
  Platform/              FileSystemActions, WindowActivation, Windows/ShellLink (+ .Read: ReadTarget), Windows/RedirectionGuard (the helper),
                         Windows/PackageResources ("ms-resource:" names of packaged apps), Mac/ObjC, Mac/MacTrash, Mac/MacOwner (lstat and access
                         of macOS), Mac/MacVerifiedPaths (the helper's descriptors: folders opened from the root with O_NOFOLLOW and checked by
                         F_GETPATH, renameatx_np / unlinkat / mkdirat / fchown / fchmod relative to them, files replaced by a rename, a small
                         file read with O_NOFOLLOW | O_NONBLOCK)
src/ThixCleaner          (Avalonia app)
  App / Program          start-up, setup mode, single instance, tray, sync, the scheduler, the hand-over of MatLauncher, update notifications;
                         Program handles --elevated-job, --clean and --health-check before Avalonia; a start in the background (--autostart,
                         --tray) stays hidden only with "Anwendung ins Tray minimieren", else the window shows; with it off closing the window ends
                         ThixCleaner like "Beenden" (MainWindow.ExitRequested → ExitApplication); macOS: ShowInDock = !MinimizeToTray
  TrayBehavior           "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray): Title, Description per system, ApplyTrayIcon (the icon shown
                         or hidden at once after every change – the TrayIcon stays for the notifications), ApplyDock (macOS: in the Dock only while
                         the window is shown when the option is on; NSApplication's activation policy)
  MainWindow             starts where it was (MatWindow.RestorePlacement: off the screens connected now centred in its default size, maximised
                         or full screen again on the screen where it was – else the primary one – with normal bounds that fit; PlacementChanged →
                         SettingsService.Remember); MatTitleBar (Machine.ComputerName in the middle), MatNav with the sections of DESIGN.md (enum Section in the order of
                         the menu; MenuSections by Machine.Platform: Registry on Windows, App-Reste on macOS, Tweaks after Autostart on both);
                         Ctrl/Cmd+1 … 9, +0 Verlauf (Profile has no key), +, settings, +B fold, F5 refresh
                         (IPage); foot: cloud state, version = About; Show(Section), ShowRun(runId, tab) ("Im Verlauf ansehen" of every page and
                         notification), ShowSettings(tab), ShowAbout(), ShowMachine() (title and menu of the machine now – the pictures of a page
                         of the other system); closing (X, Alt+F4, the title bar's close) = CloseToTrayOrExit: HideToTray (the page leaves) with
                         "Anwendung ins Tray minimieren", else ExitRequested (App ends ThixCleaner like "Beenden")
  Scheduler              the schedule in the running process – after the window closed only with "Anwendung ins Tray minimieren" (on by
                         default; off: only while the window is open) (every minute; missed runs once; "Bei der Anmeldung"; smart cleaning; a run that
                         cannot start is told once and tried again at the next due moment; a due run waits while another run or a revert is in
                         progress, also in another process – BackupService.IsAnyRunActive before the analysis, RunBusyException of the lock after
                         it; every hour BackupService.PruneWhenIdle; IsBusy holds an
                         automatic update) and the notification "ThixCleaner hat 1,2 GB bereinigt" with "Rückgängig" (a click opens the run in
                         Verlauf); RevertAsync – "Rückgängig" and the tray's "Letzten Lauf rückgängig machen" – is RunRevert.AsUserAsync
  Pages/                 OverviewPage (Zustandsprüfung: hero "Zustand prüfen" → four tiles with links, "Alles bereinigen", last run, backups +
                         "Sicherungen freigeben"), CleanPage (CleanerTree + profile, "Analysieren", result table with toolbar and pagination,
                         "Reinigen" with the confirmation sheet, progress, the result with "Rückgängig machen" / "Im Verlauf ansehen") +
                         CleanResultView (+ CleanProgressView), RegistryPage (scan → table grouped by kind with check boxes → confirmation card →
                         fix → result with "Rückgängig machen" / "Im Verlauf ansehen"), LeftoversPage (the same for app leftovers, grouped by app),
                         ReviewSteps (+ ProgressPanel: the check box, two-line cells, Shorten, the cards and notes, OnDemoOf, ShowInHistory – the
                         shared steps of the scan pages), StartupPage (+ StartupDetailView), TweaksPage (tiles System / Geändert / Empfohlen offen /
                         Verwaltet, the offer of another device, toolbar Alle | Geändert | Standard | Empfohlen + area + order, the table grouped by
                         area with check boxes, badges, hints and the state; Anwenden, Empfohlene auswählen, <gap> Auf Standard zurücksetzen; the
                         result with the restarts on a click, Im Verlauf ansehen, Rückgängig machen; WhenLoaded for the pictures) + TweakDetailView
                         (Übersicht | Änderungen | Verlauf), ProgramsPage (+ ProgramDetailView: Übersicht | Reste on
                         macOS), SoftwareUpdatesPage, DiskPage (+ DiskViews: CategoryBars, DiskCards – drive cards with SegmentedBar + folder card →
                         scan with progress → tabs Kategorien | Größte Ordner | Größte Dateien), DuplicatesPage (search form → groups with check
                         boxes, "Auswählen" menu), HistoryPage ("Verlauf": totals, toolbar Art / Gerät / Sicherung / order, the runs; RunDetailView
                         with the tabs Übersicht | Elemente | Protokoll, revert of a run or of checked items, delete / open the backup, export the
                         protocol), ProfilesPage + ProfileForm (Allgemein | Bereiche (CleanerTree) | Eigene Ordner | Ausnahmen | Zeitplan;
                         "Standard" protected), SettingsPage (Allgemein – "Anwendung ins Tray minimieren" after the autostart, Sprache (MatLanguageRow) after Erscheinungsbild – | Reinigung & Sicherung | Ausnahmen | Cookies | Zeitplan | Cloud | Updates |
                         Erweitert) with Settings/ BackupSettingsView, ExclusionsView + ExclusionForm, CookiesView + CookieForm,
                         ScheduleSettingsView, SettingsParts; Confirmation (the question a view asks through its Confirm – tests answer it),
                         TableCells (one-line cells), AboutPage
  Controls/              ListToolbar (search, filter, sort, extras), DataTable (+ TableColumn, TableGroup, Pager; cells Text/TwoLines/Badge;
                         SetColumnHidden: a column left out with its room),
                         PageLayout (List, Form, Header, Tab, EmptyState, buttons, ShowError) + FormFields, FitOrScroll (a page that scrolls only
                         when the window is too short for its table's least height), ActionBar (one line: buttons lose their words
                         from the right when needed), RowsEditor (generic), StatePill, LogView (AvaloniaEdit), LineChart, BarChart, ChartPaint,
                         DataColors, SegmentedBar, StatTile, TilePanel, IconLabel, InfoBar, FormErrors, Chips (a word in a tinted pill, a quiet mark –
                         the cleaner tree and the tweaks), CleanerTree (shared by Reinigung and the
                         profile: category › group › cleaner with check boxes, "Vorsicht", "Teilweise" / "Endgültig", the quiet revert mark with its
                         legend, admin hint, ShowFindings; AllIds, SelectedIds; scroll: false inside a page that scrolls)
  Tray/ Setup/ Dialogs/  TrayIcon (open, Zustand prüfen, Jetzt reinigen, Letzten Lauf rückgängig machen – after RunDetailView.RevertQuestion –,
                         quit; "Ein Lauf ist im Gange" and both disabled while a run or a revert is in progress – refreshed by DataEvents, by
                         BackupService.WorkEnded (its process gave the lock of runs and reverts back) and every 30 s by WatchAsync for another
                         process, as Windows shows the menu of the last refresh; Confirm answers in tests),
                         ThixCleanerSetup (the options of installer.json, "tray" = "Anwendung ins Tray minimieren" after the autostart), ConfirmDialog,
                         CleanConfirmSheet (the confirmation of a clean over a page), TweakConfirmSheet (the confirmation of tweaks over the page: the
                         exact values, backup, rights, restarts, what is left out), ProblemReportDialog
  Snapshot / SelfTest    the pictures (SnapshotScene) and the self test of the published program (both on the demo computer)
  Texts                  static partial class: the German words of the model values (Texts.Of(value) for every enum, BackupLine), one file per area:
                         Texts.Clean (findings, states, the confirmation, the health check, the notification), Texts.History (icons and colours of
                         run kinds / item kinds / states, the run title, the revert explanation, question and rules, the name of an item,
                         OutcomeOf ("Geändert" for a changed setting), HasNoSizes / RemovedOf / ChangedOf (runs of values without "0 B"),
                         DoesNotFit (the limit or the full drive of the backup), NextExpiry, the backup mode hints, the weekdays, the lock
                         text), Texts.Registry (kinds, areas of ~/Library, icons), Texts.Startup, Texts.Disk (Of(FileCategory),
                         IconOf, ColorOf, Share, Of(DuplicateCriteria), Describe, Of(DuplicateKeep), DiskRemovalLine, DiskPlanLine), Texts.Tweaks
                         (StateOf an entry or a change, IconOf an area or effect, the effects and restarts – EffectNote with the tweaks it is
                         about, EffectRule of a run's way back –, StandardOf, SystemOf / BuildOf, PlaceOf a step, QuestionOf a plan)
tests/ThixCleaner.Tests  UiTests, ControlTests, SyncTests, PlatformTests, MachineTests (+ Links: junction / symlink), BackupTests, OwnershipTests, FoundationTests,
                         CatalogTests, CleanTests (+ CleanUiTests), HistoryTests (+ PageDriver), ProfileSettingsTests, RegistryTests (+ PageWindow),
                         LeftoverTests, StartupTests, ProgramTests, SoftwareUpdateTests, DiskTests, DuplicateTests, TweakTests (+ TweakUiTests);
                         ReadOnlyEndToEndTests (opt-in,
                         this computer read behind guards); FakeCloud = MatCloud's general sync in memory; TestData (+ Sandbox)
```

Extension points that keep parallel work apart (DESIGN.md): `static partial class Texts` (one file per area), `static partial class
DemoMachine` (one seed file per area: implement `SeedClean`, `SeedRegistry`, `SeedLeftovers`, `SeedStartup`, `SeedPrograms`, `SeedUpdates`,
`SeedDisk`, `SeedDuplicates`, `SeedTweaks` (`DemoBuilder`) or `SeedHistory` (`DemoHistory`)), `static partial class CleanerCatalog`
(`AddDefinitions`, or CleanerCatalog.Definitions.cs), `RevertService.RegisterHandler(kind, …)` (a feature's own way back),
`RevertService.RegisterGuard(runKind, …)` (what a feature does not let go back), `RunRevert.RegisterFollowUp(runKind, …)` (what follows every
revert of a feature's runs: the tweak set), `Scenes()` of every page in its own file, one test file per area.

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI and models never touch the store, files, the registry, processes or HTTP; validation **and
  permission checks** (AccessPolicy, AccessGuard, SafetyGuard) live in the business layer. Errors are `BusinessException(message,
  field)`; forms show them at the `MatFormField` whose `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **The machine:** the business layer reaches files, registry, processes and programs only through `Machine` (never `File`, `Directory`,
  `Registry`, `Process` – the own data files of Infrastructure excepted); paths of the machine through `MachinePath` (never
  `System.IO.Path`: the demo shows the other system). Platform differences of the cleaning behind `Machine.Platform` / `Machine.IsWindows`.
- **Every removal and change goes through a `RunSession`** (`BackupService.BeginRun` … `Complete`): it asks `SafetyGuard`, decides the backup
  (mode, re-creatable, the limit), moves into the backup, records the item and the protocol. A feature never deletes a file or a registry
  value itself. What needs administrator rights goes as `JobOperation`s through `ElevationService.RunElevatedAsync` into the same run. The
  confirmation shows `BackupService.Plan(...)` first; its answer goes into `RunStart`.
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them.
- **Sync rules:** general sync of MatCloud, app `clean`; collections `profiles`, `exclusions`, `cookies`, `runs` (summaries via
  `CleanRun.ForCloud()`, never a path, never an item; a run from the cloud is stored `IsRemote`, is never sent back, and the cloud never
  changes or deletes a run of this device), `tweaks` (`TweakSet`: per device the ids of its applied tweaks, never a key, value or path; the
  cloud never changes this device's row; other devices' rows are offers, never applied by the sync); last writer wins by UpdatedAt; deletes always leave a tombstone (also while signed out). The
  summary text of a run must never contain a path. Never log tokens or passwords.
- **UI rules:** toolbar above lists (search, filter, sort) – `ListToolbar`; tables with `DataTable` (pagination below when there is more than one
  page); actions below, left-aligned, positive to negative, delete with a gap (`PageLayout.Delete()`); a list page and one create/update page with
  delete; tabs for areas of one item; hide what does not apply (Windows-only things on macOS and vice versa); cards keep their distance; About
  from the version bottom left; no command palette. **Chrome colours only from MatDesktop's theme** (`Mat.*` resources, `Themed(...)`); the one
  value ThixCleaner gives is its accent `#4D7C0F` (`App.Accent`). Chart colours are the palette in `DataPalette` through `DataColors`; never colour
  alone (a state has its word). `UiTests.No_window_writes_a_colour_of_its_own` holds the UI project to it. Several instances of a page must work.
- **Platforms:** one code base; what the machine is (menu sections, cleaners, paths) follows `Machine.Platform`, so the demo can show the
  other system; what the running program is (window, tray, setup, P/Invoke) follows `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be
  checked from Windows: CI builds and tests it, the owner tries it on a Mac.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Dateien", "{0} files", n)`
  in `src/ThixCleaner` (global static using of `MatDesktop.MatLanguage`; `MatLanguage.T` in a generic class with a type parameter `T`), the same in
  `src/ThixCleaner.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`;
  `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`; `--clean` / `--health-check`
  apply the setting too, the elevated helper speaks the system's language (it reads no settings). Sizes, counts and dates follow the culture
  (`GermanText` and `Ui.Format*` keep their names; `GermanText.Quoted` gives „…“ or “…”). The catalogs (cleaners, tweaks) are built once per
  language. Stays German, as data: the protocol of a backup (log.txt with `GermanText.ProtocolStamp`; `HistoryActions` reads its German words), names
  on the disk (" (wiederhergestellt)", the backup folders), registry.reg, the demo computer, its demo history and the samples (profiles,
  exclusions, cookies – the person's own, synced), the built-in profile's name "Standard" (stored, synced and found by `--clean Standard`), log
  lines and problem reports. A run's `Summary` and its items' `Message` are stored in the language in force when the run was made: compare a stored
  message only through the helpers that know both (`RunSession.IsNothingToRemove` / `IsPending`, `RevertService.IsAdminNeeded`; the consts
  `RevertService.AdminNeeded`, `ProtectedByWindows`, `RunSession.PendingMessage` and `RunBusyException.Text` stay German for the tests, the shown
  ones are `…Text` / `Localized`). Never change the German text of a pair without the tests (they read German: `GermanTexts` pins German words and
  de-DE formats; `THIXCLEANER_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push); `LanguageTests`
  draws every picture of the snapshots and the settings tabs in English and fails for a German word. The self test runs in German.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor (0.1). CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261201` (main), nightly `nightly-43-20261201` (dev), local `local-20261201` (every other branch, pull requests, manual runs).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixCleanerSetup.exe`, self test), macOS (test, publish
  osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip, signed with the secrets `MAC_SIGN_CERTIFICATE` / `MAC_SIGN_PASSWORD` when they
  exist), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (manifest `thixcleaner-update.json` with `installer` naming the per-build packages `<name>-<build>.<attempt>` (the dmg too:
  the store on thixapps.de links the manifest's zip as .dmg), uploaded after them; a re-run older than the channel's build publishes nothing; `scripts/update-channel.sh` keeps the newest two; rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main, replaced on a re-run). Every branch builds and tests; only
  main and dev publish. GitHub Actions must be enabled for the repository
  (Settings › Actions › General) before the first push builds anything.
- Repository `Real-TTX/ThixCleaner` (`AssemblyMetadata ThixCleanerRepository`), macOS bundle id / policy domain `info.schmoldt.thixcleaner`,
  Windows policy key `HKLM\SOFTWARE\Policies\ThixCleaner`.

## Open points

- **Needs a real Mac: the owners through the backup and back** (`MacOwnership`, `MacOwner`, DESIGN.md › Elevation). Built and tested only in
  memory, on the macOS demo and with the scripted command runner; the sandbox test of `MacOwner` (lstat of Darwin's struct stat, `lstat$INODE64`
  on Intel, `lstat` on Apple silicon) runs only in the macOS job of CI. To try on a Mac (an administrator account, a throwaway app): uninstall an
  app of root from /Applications in "Programme" (e.g. one of the App Store; `ls -le@`/`stat -f '%Su:%Sg %Sp'` before), look at
  `items/<id>/<App>.app.owner.json` in its backup, then "Rückgängig machen": the system must ask for the password, and the app must come back
  with its owner, group and mode as before (also a folder of it with another owner); a revert of the user's own caches must not ask.
- **Needs a real Mac (and Apple silicon): the helper's descriptors** (`MacVerifiedPaths`, DESIGN.md › Elevation). Tried on real files only in
  the macOS job of CI, which runs on Intel (x64) – and only from the first push of review round 3 on (until then the new Mac tests, and the
  existing swap test on the descriptor path, have run nowhere). fcntl and openat are variadic: on Apple silicon their declarations fill the free
  registers so the argument goes on the stack, as Apple's arm64 ABI wants – that variant has never run. F_GETPATH is expected to spell a
  firmlinked place (/Users, /Applications, /private) as realpath does; if it does not, the helper refuses every path (it never acts on a wrong one).
- **macOS: a file of root swapped in the backup** (older than the descriptors, DESIGN.md › Owners on macOS): the backup folders belong to the
  user, so a process of the user can replace a file of root in a backup with a file of its own. A revert by the helper then moves it into the
  place of root and only says that its owner changed – root could run the user's file (e.g. the program of a daemon put back). Closing it needs
  an owner check after the rename inside the root-owned target folder (fstatat) that refuses or undoes such a file. Also older, on both
  systems: a process of the user that may write a source folder can swap a file for a folder between the check and the rename, and the whole
  folder moves.
- **Smaller macOS points:** A rule's item in a folder of root goes to the helper even when every file in it is the user's (one
  password prompt more). The helper still reads its job file (checked by its hash) and, after a failure, its partial result by path: a FIFO
  swapped in there by a process of the user could block that helper run (it acts on nothing through it); a crash report of an unhandled error
  (`ProblemReports`, never on the way of a job's own errors) is still written by path. A folder of an item whose owner could
  not be read when the record was taken (nobody) comes back with the owner of the restore, not its own. A move of the helper across volumes
  (a backup on another drive) keeps a file's bytes, extended attributes, access list, owner, permission bits and times, but not its creation
  date or file flags (e.g. hidden), and a link made again belongs to root (the item's message names a changed owner). A log file of the day,
  the logs folder or a log.txt that the helper makes in the user's data folder belongs to root (as with the old `File.AppendAllText`).
  `MacOwnership.GiveOwner` catches neither `ArgumentOutOfRangeException` (only a forged job with a negative owner) nor
  `NotSupportedException`; the job still writes a result (`ExecuteJobFile`'s catch-all).
- **Windows registry, raw kinds:** the raw write-back (RegSetValueEx of `RegistryKind.Raw`) is tested only with `MemoryRegistry` – nothing may
  be written to this computer; the raw read side was checked read-only. A DWORD or QWORD shorter than its size is written back at full size
  (kept as its number on purpose: the registry cleaner checks numbers such as SystemComponent=1). A key that is itself a registry link is not
  detected (no place the features delete holds one).
- **Packaged startup tasks:** only `State` is written – `UserEnabledStartupOnce` deliberately not (decided by evidence, DESIGN.md › Startup of
  packaged apps: Windows makes it 0 itself, only the Settings app is reported to set it, nothing shows Task Manager doing so, its effect is
  undocumented); look again if Microsoft documents it or Task Manager is seen writing it. A revert compares the value as it is now: a value
  changed and set back to the same since (State 1 → 2 → 1) is not seen as changed.
- **The lock of runs and reverts** (`WorkLock`, DESIGN.md › The golden rule): a revert with a question between its two parts (Verlauf, Speicher,
  Duplikate: "Administratorrechte nötig") gives the lock back while the question is open – a run that begins meanwhile makes the helper's part
  wait (its note, the item stays in the backup). The result pages' "Rückgängig machen" (`RunRevert.AllAsync`, no question) also gives it back
  for a moment between the part as the user and the helper's part: a run that begins exactly then makes the helper's part refuse with the busy
  note (the items stay in the backup), and when the helper's part throws, the page shows only the note and Verlauf shows the run as it was until
  it reloads. A data folder whose `work.lock` may not be opened at all (its rights) keeps runs exclusive in the process only (a warning in the
  log). A ThixCleaner older than the lock (during an update) does not take it. `BackupService.HasActiveRuns` (the automatic update, "Beenden")
  counts only runs: an update restart or "Beenden" can still end the process in the middle of a revert or a pruning. `WorkLock.IsHeld` (the
  quick look) does not retry: if the tray's 30-second look and the start of a `--clean` meet in the same instant, `--clean` can end with exit
  code 4 although nothing runs (the task tries again next time). `ProgramService.UninstallWindowsAsync` calls `Registry.KeyExists`,
  `RecordCommand` and `Skip` outside its `Abort` guard – an exception there (unlikely: the key was readable when the program was listed) would
  leave the run active with its lock until the process ends.
- **Taste:** with BackupMode None the protocol line can still name the drive's room.
- **Receipts of administrator changes** (`HelperReceipts`, DESIGN.md › Elevation): with administrator rights only a change an elevated
  ThixCleaner made at the features' HKLM places goes back there. A run made before the receipts has none: its HKLM items there do not come
  back through the helper any more (their values are in the backup's registry.reg; a backup lasts at most 90 days). The key
  `HKLM\SOFTWARE\ThixCleaner\Receipts` stays after an uninstall (the per-user setup cannot remove it). Still open on the same path: a forged
  job may still *remove* values and keys at the features' places with their own cleaner ids (after the person confirms the prompt of
  ThixCleaner) – a removal is journaled and comes back, but a forged job could remove, say, a Run entry of a security program; and the
  receipts live in the real HKLM only on Windows (nothing of it was written on this computer; tested in memory).
- **Tweaks:** built and tested in memory and on both demo computers (core and page). Not in the catalog although vetted,
  because SafetyGuard never lets a feature write a Policies key or HKU: the web search of Start (DisableSearchBoxSuggestions), only required
  diagnostic data (AllowTelemetry), the activity history. The macOS `defaults` path (export of NSGlobalDomain, cfprefsd, the managed
  preferences) has never run on a real Mac – to try there: how `defaults export` answers a domain that does not exist yet (an empty plist or
  "Domain … does not exist"; both are taken as empty, any other refusal as unknown), e.g. with "Keine .DS_Store-Dateien auf Netzlaufwerken" on
  a fresh account, and the read back right after a write. The restart of the Explorer (taskkill of this session + AutoRestartShell,
  `cmd /c start explorer.exe` as the fallback; refused while ThixCleaner runs elevated) and of Finder / Dock were never tried on this computer
  (nothing may be changed here). Windows' UCPD may refuse more HKCU keys over time: such a write stays a skipped item, never escalated – on the
  way back too. The demo history has no tweak run yet (`SeedHistory` is still free), so the
  tab "Verlauf" of a tweak is empty in the pictures. The menu has eleven sections now: Profile has no Ctrl/Cmd key (0 is Verlauf). The result
  card's "Rückgängig machen" of an HKLM tweak (none in the vetted catalog) gives the lock back between the part as the user and the helper's
  part, like every result page (the lock of runs and reverts above).
  From the catalog review (3.12.2026), still to try or to watch: on a real Mac how `defaults write -float 0.2` reads back (as a 32-bit float
  it reads 0.2000000029…; `PreferenceValue.SameMeaning` takes numbers within 1e-6 of each other as the same since, so "Dock ohne
  Verzögerung" still shows its standard after macos-defaults.com's own "back to default" command); whether UCPD's plain "Taskbar" rule also covers TaskbarAl or
  TaskbarDeveloperSettings (only a write would tell – a refused write stays a skipped item); when a raw write of Start_IrisRecommendations
  takes effect (the catalog says after an Explorer restart; sources differ); whether the second class of the classic context menu
  (KB5132061, November 2026) keeps working – it carries "Wirkung nicht garantiert", as do the startup delay and the language list. The Siri
  tweak recommends writing the explicit "no" (2) also where the key is not set – CIS and the STIG check for 2 –, while "nicht gesetzt" is its
  standard (Apple shares nothing without consent). The id of the tweak set falls back to the computer's name where MachineGuid or
  IOPlatformUUID cannot be read (then a renamed computer still leaves its old row as an offer); cloned Windows installations that were not
  generalized share a MachineGuid and so one row; `ioreg` has not run on a real Mac.
