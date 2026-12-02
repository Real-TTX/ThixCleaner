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

**State:** the scaffolding (taken from ThixDock): setup, updates, autostart, tray, the cloud sign-in and the generic sync, the SQLite store
machinery (no domain tables yet), self test, snapshots, CI, the generic controls, and the eleven sections of the menu as **stub pages**. The
features of DESIGN.md (Machine abstraction, SafetyGuard, BackupService, the cleaners …) are built on top of it.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), **AvaloniaEdit 11.4** (LogView: protocols and program output), SQLite (Microsoft.Data.Sqlite). The app
follows MatDesign's rules DESK, TRAY and SETUP. Accent **`#4D7C0F`** (lime 700).

## Safety while working here

ThixCleaner deletes things. **Never run a clean, registry fix, uninstall, software update or startup change against this real computer** –
not in a test, not in a development run, not "just to try". Tests work in temp sandboxes and in memory (`TestData`: own data folder, token
store in memory, no policies, `ProcessRunner.ForTests` answers every program, `FileSystemActions.ForTests`, `Ui.OpenExternalForTests`); the
features add `MemoryFileSystem`, `MemoryRegistry`, `ScriptedCommandRunner` (DESIGN.md › Machine abstraction). Reading (an analysis) in a
development run is fine. The setup test writes and removes its own key `HKCU\Software\ThixCleanerTests` and nothing else.

## Build / run / test

- `dotnet build ThixCleaner.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test tests/ThixCleaner.Tests` – `UiTests` (title bar with the computer, the menu of DESIGN.md in order with its keys, every page
  light/dark, the stub pages, the settings tabs and policies, the snapshot, word mark, version, tray, no colour of its own, the copies of
  MatDesktop and MatCloud unchanged), `ControlTests` (ActionBar, LogView, the empty state), `SyncTests` (sign-in with password, in the
  browser and from ThixLauncher against `FakeCloud`, a round, a removed device), `PlatformTests` (setup, autostart, updates).
  `THIXCLEANER_SCREENSHOTS=<folder>` keeps the screenshots. One test file per area.
- `THIXCLEANER_DEMO=1` will run the app on the demo computer (`DemoMachine`, DESIGN.md) once it exists.
- **Snapshots:** `dotnet run --project src/ThixCleaner -- --snapshot <folder>` draws every window headless (light, dark, 1x, natural size)
  with `SampleData`, pinned clock 30.11.2026 14:32, version 1.0.0, computer ANNA-PC: `setup-*`, the scenes of the pages (`main-overview`,
  `main-clean`, `main-registry` (Windows) / `main-leftovers` (macOS), `main-startup`, `main-programs`, `main-software-updates`, `main-disk`,
  `main-duplicates`, `main-history`, `main-profiles`, `main-settings`, `main-cloud`, `main-cloud-code`, `main-updates`, `main-about`,
  `main-folded`), `toast`, `tray-icon-{windows,macos}`. **Every page lists its own pictures** in `public static IEnumerable<SnapshotScene>
  Scenes()` in its file; `Snapshot.MainScenes` only lists the pages. Look at the pictures after a UI change.
- `ThixCleaner.exe --self-test <report>` checks the published (trimmed) program: JSON, SQLite, install options, the token store, COM
  shortcut, every section of the window, the setup window. CI runs it after every Windows publish.
- **The MatCloud contract** (`src/ThixCleaner.Core/MatCloud/`) is a COPY (1.11.0, from ThixDock): never edit it here. Copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixCleaner.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds it. The app
  id `clean` is written once, in `AppInfo.CloudAppId`; it becomes `CloudApps.Clean` when a contract that knows it (1.15.0) is copied in. Until
  then MatCloud refuses the sign-in of the app and there is no hand-over of ThixLauncher (`SyncService.ConnectFromLauncherAsync` checks
  `CloudApps.IsKnown`).
- **MatDesktop** (`src/ThixCleaner/MatDesktop/`) is a COPY from MatDesign (0.2.0): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixCleaner/Assets`
  (see branding/README.md). The logo is still a **placeholder** (ThixDock's, renamed).
- `THIXCLEANER_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixCleaner.app` (Dock icon, ad-hoc signature), the update zip and the dmg.

## Map

```
src/ThixCleaner.Core     (no UI) models, business layer (static classes), infrastructure, native code
  MatCloud/              COPY of MatCloud's contract 1.11.0 (the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Models/                CleanerEntity (Id, CreateDate, UpdateDate, SyncState, SortName() – the base of every own row), AppSettings (+ CloudSettings,
                         ThemeChoice), InstallerConfig (+ InstallChoices, SetupRequest), LogLine, DataPalette, BusinessException
  Business/              SettingsService, SyncService (+ CleanerSyncItems: the items of the general sync), DataEvents, AccessPolicy (LockConfiguration,
                         DisableCloud, DisableUpdates, DisableRegistryCleaner, DisableUninstall, RequireBackup), AutostartService, InstallService,
                         InstallerOptions, UpdateService, MacAppBundle, CommandLine (shell-like split/join), SampleData (empty until the features)
  Infrastructure/        CleanerStore (SQLite cleaner.db: one table per EntityKind – SyncId, Name, Data = JSON, ClientUpdateDate, SyncState + the
                         audit columns; tombstones for the cloud; EntityKind is still empty: a kind is a member + one line in EntityKinds), SettingsStore,
                         TokenStore (DPAPI / Keychain), CloudClient, ProcessRunner, AppPaths (data, cleaner.db, settings.json, backups/, updates/,
                         logs/), AppInfo (version, channel, CloudAppId), AppClock, Log, ProblemReports
  Platform/              FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixCleaner          (Avalonia app)
  App / Program          start-up, setup mode, single instance, tray, sync, the hand-over of ThixLauncher, update notifications
  MainWindow             MatTitleBar (the computer in the middle), MatNav with the sections of DESIGN.md (enum Section; MenuSections: Registry on
                         Windows, App-Reste on macOS); Ctrl/Cmd+1 … 9, +0 Profile, +, settings, +B fold, F5 refresh (IPage); foot: cloud state,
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
  Snapshot / SelfTest    the pictures (SnapshotScene) and the self test of the published program
  Texts                  static partial class: the German words of the model values, one file per area
tests/ThixCleaner.Tests  UiTests, ControlTests, SyncTests, PlatformTests; FakeCloud = MatCloud's general sync in memory; TestData
```

Extension points that keep parallel work apart (DESIGN.md): `static partial class Texts` (one file per area), `static partial class
DemoMachine` (one seed file per area), `Scenes()` of every page in its own file, one test file per area.

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI and models never touch the store, files, the registry, processes or HTTP; validation **and
  permission checks** (AccessPolicy, later AccessGuard and SafetyGuard) live in the business layer. Errors are `BusinessException(message,
  field)`; forms show them at the `MatFormField` whose `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them.
- **Sync rules:** general sync of MatCloud, app `clean`; collections `profiles`, `exclusions`, `cookies`, `runs` (summaries, never a path);
  last writer wins by UpdatedAt; deletes always leave a tombstone (also while signed out). Never log tokens or passwords.
- **UI rules:** toolbar above lists (search, filter, sort) – `ListToolbar`; tables with `DataTable` (pagination below when there is more than one
  page); actions below, left-aligned, positive to negative, delete with a gap (`PageLayout.Delete()`); a list page and one create/update page with
  delete; tabs for areas of one item; hide what does not apply (Windows-only things on macOS and vice versa); cards keep their distance; About
  from the version bottom left; no command palette. **Chrome colours only from MatDesktop's theme** (`Mat.*` resources, `Themed(...)`); the one
  value ThixCleaner gives is its accent `#4D7C0F` (`App.Accent`). Chart colours are the palette in `DataPalette` through `DataColors`; never colour
  alone (a state has its word). `UiTests.No_window_writes_a_colour_of_its_own` holds the UI project to it. Several instances of a page must work.
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()` (later `Machine.Platform`, so the demo can show the
  other system). macOS cannot be checked from Windows: CI builds and tests it, the owner tries it on a Mac.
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
