# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.
**The binding design is [`docs/DESIGN.md`](docs/DESIGN.md)** (model, business layer, safety, the cleaner catalog, the UI of every section):
follow it, and when you must deviate, change DESIGN.md in the same commit and say so.

## What ThixCleaner is

A **cleaner and maintenance tool for Windows and macOS** in the family of the Thix apps – the ideas of CCleaner (health check, custom clean,
registry cleaner, startup manager, uninstaller, software updater, disk analyzer, duplicate finder), adapted to each operating system and to
the rules of the Thix apps. A desktop app with a window and a tray / menu bar icon, setup, autostart, over-the-air updates (optional full
auto update) and **ThixCloud** (= MatCloud, sibling repository `../MatCloud`, app id **`clean`**, the general sync). The golden rule:
nothing is removed without a journal entry, and by default everything goes into a backup first, so it can be reverted (DESIGN.md).
UI language German; code, comments and identifiers English.

**State:** the scaffolding (taken from ThixDock: setup, updates, autostart, tray, the cloud sign-in and the generic sync, self test,
snapshots, CI, the generic controls, the eleven sections of the menu as **stub pages**) and the **foundation** of DESIGN.md: the machine
abstraction with the demo computers, the models, the store (Profile, Exclusion, CookieKeep, Run, RunItem), SafetyGuard, AccessGuard,
BackupService + RunSession, RevertService, ElevationService, HistoryService, the profile / exclusion / cookie services, the sync of the four
collections and the starter catalog. The features (scan and clean, registry, leftovers, startup, programs, updates, disk, duplicates, the
pages) are built on top of it.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), **AvaloniaEdit 11.4** (LogView: protocols and program output), SQLite (Microsoft.Data.Sqlite). The app
follows MatDesign's rules DESK, TRAY and SETUP. Accent **`#4D7C0F`** (lime 700).

## Safety while working here

ThixCleaner deletes things. **Never run a clean, registry fix, uninstall, software update or startup change against this real computer** –
not in a test, not in a development run, not "just to try". Tests work in temp sandboxes and in memory (`TestData`: own data folder, token
store in memory, no policies, `ProcessRunner.ForTests` answers every program, `FileSystemActions.ForTests`, `Ui.OpenExternalForTests`, and
**the machine is an empty one in memory**: `Machine.Use(MachineContext.InMemory())` – a test fills its `MemoryFileSystem` / `MemoryRegistry`
/ `ScriptedCommandRunner`, uses `Machine.UseDemo(platform)`, or real files in `TestData.Sandbox` with `KnownPaths.ForSandbox`). The snapshots,
the self test and `THIXCLEANER_DEMO` run on the demo computer. Reading (an analysis) in a development run is fine. The setup test writes and
removes its own key `HKCU\Software\ThixCleanerTests` and nothing else.

## Build / run / test

- `dotnet build ThixCleaner.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test tests/ThixCleaner.Tests` – `UiTests` (title bar with the computer, the menu of DESIGN.md in order with its keys, every page
  light/dark, the stub pages, the settings tabs and policies, the snapshot, word mark, version, tray, no colour of its own, the copies of
  MatDesktop and MatCloud unchanged), `ControlTests` (ActionBar, LogView, the empty state), `SyncTests` (sign-in with password, in the
  browser and from ThixLauncher against `FakeCloud`, a round, a removed device, two computers sharing profiles, exclusions, cookies and the
  summaries of runs without a path), `PlatformTests` (setup, autostart, updates), `MachineTests` (paths of both systems, the file system in
  memory, real files in a sandbox into the backup and back, a junction / symbolic link never entered, the registry snapshot and .reg, the
  programs, the demo computers with the starter catalog), `BackupTests` (every SafetyGuard rule, the backup modes, the limit and the
  pre-check, pruning, deleting a backup, registry in a run and back, the elevated job file, an interrupted run), `FoundationTests` (store and
  tombstones, "Standard", the checks of the services, the policies, the catalog tree, the history, the samples).
  `THIXCLEANER_SCREENSHOTS=<folder>` keeps the screenshots. One test file per area.
- `THIXCLEANER_DEMO=1` (or `windows` / `mac`) runs the app on the demo computer (`DemoMachine`, DESIGN.md) with a data folder of its own in
  the temp folder (fresh at every start) and the samples with their history.
- **Snapshots:** `dotnet run --project src/ThixCleaner -- --snapshot <folder>` draws every window headless (light, dark, 1x, natural size)
  on the demo computer of this system with `SampleData` (profiles, exclusions, cookies, the demo history), pinned clock 30.11.2026 14:32,
  version 1.0.0, computer ANNA-PC (on a Mac: "Annas MacBook Pro"): `setup-*`, the scenes of the pages (`main-overview`,
  `main-clean`, `main-registry` (Windows) / `main-leftovers` (macOS), `main-startup`, `main-programs`, `main-software-updates`, `main-disk`,
  `main-duplicates`, `main-history`, `main-profiles`, `main-settings`, `main-cloud`, `main-cloud-code`, `main-updates`, `main-about`,
  `main-folded`), `toast`, `tray-icon-{windows,macos}`. **Every page lists its own pictures** in `public static IEnumerable<SnapshotScene>
  Scenes()` in its file; `Snapshot.MainScenes` only lists the pages. Look at the pictures after a UI change.
- `ThixCleaner.exe --self-test <report>` checks the published (trimmed) program on the demo computer: JSON, SQLite with the samples and the
  demo history, a revert with journal.json, install options, the token store, COM shortcut, every section of the window, the setup window.
  CI runs it after every Windows publish.
- `ThixCleaner --elevated-job <job.json> <sha256>` is the elevated helper run (ElevationService; Program handles it before Avalonia).
- **The MatCloud contract** (`src/ThixCleaner.Core/MatCloud/`) is a COPY (1.17.0, the first contract with `CloudApps.Clean`): never edit it here.
  Copy it again with `node ../MatCloud/tools/contract-copy.js src/ThixCleaner.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged`
  holds it. The app id `clean` is `CloudApps.Clean`, used through `AppInfo.CloudAppId`.
- **MatDesktop** (`src/ThixCleaner/MatDesktop/`) is a COPY from MatDesign (0.2.0): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixCleaner/Assets`
  (see branding/README.md). The logo: a broom with two sparkles on a lime tile.
- `THIXCLEANER_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixCleaner.app` (Dock icon, ad-hoc signature), the update zip and the dmg.

## Map

```
src/ThixCleaner.Core     (no UI) models, business layer (static classes), infrastructure, native code
  MatCloud/              COPY of MatCloud's contract 1.17.0 (the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Machine/               namespace ThixCleaner.Core.Machines (plural: a namespace "Machine" would hide the class Machine in ThixCleaner.Core.*):
                         Machine (static: Files, Registry, Processes, Commands, Paths, Platform, IsElevated, ComputerName, IsDemo, BackupFolder;
                         UseThisComputer / UseDemo / Use) + MachineContext (ThisComputer, InMemory), OsPlatform, MachinePath + Wildcard (paths of
                         both systems), IFileSystem + FileEntry + DriveSpace (PhysicalFileSystem, MemoryFileSystem), IRegistry + RegistryValue +
                         RegistryPath + RegistrySnapshots (WindowsRegistry, MemoryRegistry), IProcessList (SystemProcessList, MemoryProcessList),
                         ICommandRunner (ProcessCommandRunner, ScriptedCommandRunner), KnownFolder + KnownPaths, DemoMachine (+ .Windows, .Mac,
                         .History; DemoBuilder, DemoHistory, DemoBrowserData: real SQLite cookie/history databases)
  Models/                CleanerEntity (Id, CreateDate, UpdateDate, SyncState, SortName() – the base of every own row), CleanerDefinition (+ FileRule,
                         Category, Risk, Revertibility, CleanerAction, CleanerGroup, CleanerCategory), CleanProfile (+ IncludeFolder, Schedule,
                         ScheduleKind, ProfileInput, ExclusionRule, ExclusionKind, ExclusionInput, CookieKeep, CookieKeepInput), CleanRun (+ RunKind,
                         RunTrigger, BackupState, RunOutcome, RunItem, RunItemKind, RunItemOutcome), Backup (BackupMode, BrowserCloseMode, BackupNeed,
                         BackupPlan, RunStart, RunProgress, ItemOptions, RevertResult, PruneResult, BackupJournal, RegistryItemData), ElevationJob
                         (+ JobOperation, JobOperationKind, ElevationResult), HistoryQuery (RunQuery, RunSort, RunPage, ItemQuery, ItemPage,
                         HistoryTotals), AppSettings (+ CloudSettings, ThemeChoice), InstallerConfig (+ InstallChoices, SetupRequest), LogLine,
                         DataPalette, BusinessException
  Business/              SafetyGuard (+ RemovalRules), AccessGuard, BackupService + RunSession (the golden rule), RevertService, ElevationService,
                         FileRules, HistoryService, ProfileService, ExclusionService, CookieKeepService, CleanerCatalog (+ .Definitions: the starter
                         set), SettingsService, SyncService (+ CleanerSyncItems: the items of the general sync; runs as summaries), DataEvents,
                         AccessPolicy (LockConfiguration, DisableCloud, DisableUpdates, DisableRegistryCleaner, DisableUninstall, RequireBackup),
                         AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle, CommandLine (shell-like split/join),
                         SampleData (profiles, exclusions, cookies; the demo history on the demo computer)
  Infrastructure/        CleanerStore (SQLite cleaner.db: one table per EntityKind Profile, Exclusion, CookieKeep, Run – SyncId, Name, Data = JSON,
                         ClientUpdateDate, SyncState + the audit columns; tombstones for the cloud; RunItem with real columns, local only; Json and
                         ReadableJson), GermanText (sizes, counts, dates of the business layer's texts), SettingsStore, TokenStore (DPAPI /
                         Keychain), CloudClient, ProcessRunner, AppPaths (data, cleaner.db, settings.json, backups/, updates/, logs/), AppInfo
                         (version, channel, CloudAppId), AppClock, Log, ProblemReports
  Platform/              FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixCleaner          (Avalonia app)
  App / Program          start-up, setup mode, single instance, tray, sync, the hand-over of ThixLauncher, update notifications
  MainWindow             MatTitleBar (Machine.ComputerName in the middle), MatNav with the sections of DESIGN.md (enum Section; MenuSections by
                         Machine.Platform: Registry on Windows, App-Reste on macOS); Ctrl/Cmd+1 … 9, +0 Profile, +, settings, +B fold, F5 refresh
                         (IPage); foot: cloud state,
                         version = About; Show(Section), ShowSettings(tab), ShowAbout()
  Pages/                 stubs (PageLayout.List + PageLayout.EmptyState, const Heading/Intro/EmptyText, Scenes()): OverviewPage, CleanPage,
                         RegistryPage, LeftoversPage, StartupPage, ProgramsPage, SoftwareUpdatesPage, DiskPage, DuplicatesPage, HistoryPage,
                         ProfilesPage; SettingsPage (Allgemein | Cloud | Updates | Erweitert – the features add Reinigung & Sicherung, Ausnahmen,
                         Cookies, Zeitplan), AboutPage
  Controls/              ListToolbar (search, filter, sort, extras), DataTable (+ TableColumn, TableGroup, Pager; cells Text/TwoLines/Badge),
                         PageLayout (List, Form, Header, Tab, EmptyState, buttons, ShowError) + FormFields, ActionBar (one line: buttons lose their words
                         from the right when needed), RowsEditor (generic), StatePill, LogView (AvaloniaEdit), LineChart, BarChart, ChartPaint,
                         DataColors, SegmentedBar, StatTile, TilePanel, IconLabel, InfoBar, FormErrors
  Tray/ Setup/ Dialogs/  TrayIcon (open, quit; the own items come with the features), ThixCleanerSetup, ConfirmDialog, ProblemReportDialog
  Snapshot / SelfTest    the pictures (SnapshotScene) and the self test of the published program (both on the demo computer)
  Texts                  static partial class: the German words of the model values (Texts.Of(value) for every enum, BackupLine), one file per area
tests/ThixCleaner.Tests  UiTests, ControlTests, SyncTests, PlatformTests, MachineTests (+ Links: junction / symlink), BackupTests, FoundationTests;
                         FakeCloud = MatCloud's general sync in memory; TestData (+ Sandbox)
```

Extension points that keep parallel work apart (DESIGN.md): `static partial class Texts` (one file per area), `static partial class
DemoMachine` (one seed file per area: implement `SeedClean`, `SeedRegistry`, `SeedLeftovers`, `SeedStartup`, `SeedPrograms`, `SeedUpdates`,
`SeedDisk`, `SeedDuplicates` (`DemoBuilder`) or `SeedHistory` (`DemoHistory`)), `static partial class CleanerCatalog` (`AddDefinitions`, or
CleanerCatalog.Definitions.cs), `RevertService.RegisterHandler(kind, …)` (a feature's own way back), `Scenes()` of every page in its own
file, one test file per area.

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
  changes or deletes a run of this device); last writer wins by UpdatedAt; deletes always leave a tombstone (also while signed out). The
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
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor (0.1). CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261201` (main), nightly `nightly-43-20261201` (dev), local `local-20261201` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixCleanerSetup.exe`, self test), macOS (test, publish
  osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), publish (manifest `thixcleaner-update.json` with `installer`, rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the repository
  (Settings › Actions › General) before the first push builds anything.
- Repository `Real-TTX/ThixCleaner` (`AssemblyMetadata ThixCleanerRepository`), macOS bundle id / policy domain `info.schmoldt.thixcleaner`,
  Windows policy key `HKLM\SOFTWARE\Policies\ThixCleaner`.
