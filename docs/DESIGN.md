# ThixCleaner – design

Binding design for the build of ThixCleaner. Keep it in sync with the code (CLAUDE.md links here). UI language **German**, code,
comments and identifiers **English**.

## What ThixCleaner is

A **cleaner and maintenance tool for Windows and macOS** in the family of the Thix apps – the ideas of CCleaner (health check, custom clean,
registry cleaner, startup manager, uninstaller, software updater, disk analyzer, duplicate finder), adapted to each operating system and to
the rules of the Thix apps. A desktop app with a window and a tray / menu bar icon, setup, autostart, over-the-air updates (optional full
auto update) and **ThixCloud** (= MatCloud, sibling repository `../MatCloud`, app id **`clean`**, the general sync).

- Repository `Real-TTX/ThixCleaner` (public), folder `Development/ThixCleaner`, branches `main` (release) and `dev` (nightly).
- Stack: .NET 10, C#, Avalonia 11.3 with the **MatDesktop** copy (from ThixDock, never edited), SQLite (Microsoft.Data.Sqlite).
- Scaffolding (setup, updates, autostart, tray, self test, snapshots, CI, controls, sync) is taken from **ThixDock** (`../ThixDock`).
- Accent **`#4D7C0F`** (lime 700, white text 5.0 : 1). Logo: see branding/README.md.

## The golden rule: journal, backup, revert

**Nothing is removed without a journal entry, and by default everything goes into a backup first, so it can be reverted.**

- Every change is a **run** (`CleanRun`) with its **items** (`RunItem`): what was removed or changed, from where, how big, whether it is in
  the backup, whether it can be reverted, the outcome, a message. Every run also writes its **protocol** (a readable text log).
- The backup of a run is a folder `<data>/backups/<yyyyMMdd-HHmmss>-<first 8 hex of the run id>/` with `items/<item id>/<name>` (the moved
  file, link or folder under its own name; the files of a rule keep their sub folders below the root's name), `journal.json` (the run and all
  items: the backup describes itself even without the database; readable UTF-8), `registry.reg` (Windows: every registry value and key of the
  run in .reg format, for a manual restore), `log.txt` (the protocol), `jobs/` (the jobs of the elevated helper and their results).
- Files are **moved** into the backup file by file (rename on the same volume; copy + delete across volumes; a file in use stays and is
  counted), links as links. Registry keys and values are exported before they are deleted (JSON snapshot in the item + `registry.reg`). Every
  item is in the database the moment it happens (a crash loses nothing: the next run closes the interrupted one as "Abgebrochen" with what
  it did); the journal is written every 100 items and at the end.
- **Revert** (`RevertService`): a whole run or chosen items. Files go back to their original place; if that place is taken now, the file is
  restored next to it as `name (wiederhergestellt).ext`. Registry values/keys are written back. Startup entries are enabled again.
  Each item reports its outcome (`Restored`, `RestoreFailed` with the reason). A run that was reverted shows "Wiederhergestellt" or
  "Teilweise wiederhergestellt".
- **Retention**: backups expire after `BackupRetentionDays` (default 7) or when all backups together exceed `BackupMaxBytes` (default
  10 GB, oldest first – `BackupService.Prune`, after every run with the new one kept). The space of a backed-up item is only free once its
  backup is gone: the UI says so ("1,8 GB bereinigt · 1,8 GB in der Sicherung bis 9.12.", `Texts.BackupLine`) and offers "Sicherung jetzt
  löschen" (the space is free at once; the run is no longer revertible). Expiring or deleting removes `items/` and `registry.reg`; the
  journal and the protocol stay `ProtocolRetentionDays` (90) days, then the folder goes (also a folder no run knows, after the retention).
- **BackupMode** setting: `All` (default: everything is backed up), `Important` (re-creatable caches and temporary files are removed
  directly, everything else is backed up), `None` (nothing is backed up; every confirmation says "Endgültig"). When a backup would exceed
  `BackupMaxBytes`, re-creatable items go without backup first; if that is still not enough, the confirmation tells how much cannot be
  backed up and the user decides ("Ohne Sicherung fortfahren" / "Abbrechen"). The limit is for the run itself: older backups are released
  oldest first to make room (`BackupPlan.ReleasedBytes` tells how much). `BackupService.Plan(needs)` is this pre-check; the confirmed plan
  and the decision go into `BeginRun` (`RunStart.Plan`, `AllowWithoutBackup`). Without a plan (a scheduled run) re-creatable items go
  without a backup once the limit is reached and the others are skipped. Under the policy RequireBackup nothing is ever removed without a
  backup. A registry item keeps its data in the journal in every mode; whether it is "backed up" (revertible) follows the mode.

### What can be reverted – and what cannot ("Geht das überhaupt überall?")

No. Every cleaner and action carries a `Revertibility` (`Full`, `Partial`, `None`) shown as a badge before anything happens
("Rückgängig möglich" / "Teilweise" / "Endgültig"):

| Action | Revert | How |
|---|---|---|
| Files and folders (temp, caches, logs, crash dumps, thumbnails, duplicates, app leftovers, old installers) | Full | moved back from the backup |
| Recycle bin / Trash emptied | Full (with backup) | contents moved into the backup with the original path (Windows `$I` metadata); macOS restores into the Trash |
| Browser cookies (all except the kept domains), browser history | Full | the browser's database file is backed up before the change and put back (only while the browser is closed) |
| Registry values and keys (Windows) | Full | snapshot + `.reg` before deletion, written back |
| Autostart entry disabled / deleted | Full | Windows: `StartupApproved` value / registry value backed up; macOS: LaunchAgent plist moved into the backup, login items re-added |
| macOS app uninstalled (app bundle + leftovers) | Full | bundle and leftovers moved into the backup |
| Windows program uninstalled with its own uninstaller | None | the vendor's uninstaller cannot be undone |
| Software update installed (winget / Homebrew) | None | no downgrade |
| DNS cache flushed, clipboard cleared | None | nothing to keep |
| Anything removed with `BackupMode = None` or over the backup limit | None | recorded in the journal as "ohne Sicherung" |

There is deliberately **no** drive wiper, no event-log clearing, no Prefetch cleaning and no deletion of passwords, autofill or bookmarks.

## Safety (SafetyGuard)

`SafetyGuard` (business layer) is asked before **every** removal, whatever the UI did:

- Only paths strictly inside the root of the cleaner rule that found them, or inside a folder the user chose (disk analyzer, duplicates,
  custom folders of a profile). No relative paths, no "." / ".." segments.
- Never: drive roots, every known folder itself (`KnownFolder`: the Windows folder, `ProgramData`, the user profile / home folder, the
  user's top folders Documents, Desktop, Pictures, Music, Videos, Downloads, AppData, `~/Library`, `/Library`, `/Applications` …), the
  profile folder of any user, anything in `Program Files*`, anything in the Windows folder except its temporary and log places (`Temp`,
  `SoftwareDistribution`, `Minidump`, `Logs`, `LiveKernelReports`, the delivery optimization cache, `MEMORY.DMP` – so never `System32`,
  `SysWOW64`, `WinSxS`, `Installer` …), `/System`, `/usr`, `/bin`, `/sbin`, `/etc`, `/dev`, `/cores`, `/opt`, `/private` and `/var` (except
  their temporary folders), ThixCleaner's own data and backup folders, and the data of the other Thix apps (only their `logs/` and
  `updates/` may go).
- Registry: never `HKLM\SYSTEM`, `SAM`, `SECURITY`, `HARDWARE`, `BCD`, the `Policies` keys, Winlogon; never a key with fewer than four parts
  or one of the structural keys themselves (`Run`, `Uninstall`, `App Paths`, `Classes`, `CLSID` …); values only in keys of three parts or more.
- Never follows reparse points, junctions or symbolic links: they are removed as links (if inside the rule) but never entered; a path
  behind one (between the root and the path, the root included) is refused.
- Honours the global **exclusions** and the exclusions of the profile (a pattern without separator matches every name on the path).
- `SafetyGuard.Check(path, root, rules)` answers null or the German reason; `RunSession` turns a refusal into a `Skipped` item with the
  reason (`EnsureRemovable` throws a `BusinessException`). `ProtectionOf(path)` tells the UI a place is never removable,
  `CheckChosenFolder(folder)` whether a folder may be searched at all.

## Machine abstraction (testable, demo-able)

The business layer never calls `File`, `Directory`, `Registry` or `Process` directly; it uses `Machine` (namespace
`ThixCleaner.Core.Machines`, folder `src/ThixCleaner.Core/Machine/` – plural because a namespace `…Machine` holding the class `Machine` would
hide the class from all code in `ThixCleaner.Core.*`):

- `MachinePath` – paths of the machine, not of the running system (the demo shows a Mac on Windows): "C:\…" / "\\server\share" are Windows
  paths, "/…" Unix paths; `Combine`, `GetParent`, `GetFileName`, `IsInside`, `Relative`, `Normalize` (case ignored everywhere). `Wildcard`:
  "*", "?", ";" for several patterns.
- `IFileSystem` – `Info`, `List`, `Enumerate` (lazily, cancellable, pre-order, a link is an entry of kind `Link` and never entered, an
  unreadable folder goes to `onError`), `SizeOf`, `CreateFolder`, `MoveFile` (a file or a link; folders are moved file by file by
  `RunSession`), `CopyFile`, `DeleteFile` (a link as a link), `DeleteEmptyFolder`, `DeleteFolder` (links as links), read/write/append small
  files, `Drives`. `PhysicalFileSystem` (real: every reparse point of a folder is a link) and `MemoryFileSystem` (in memory:
  separator-agnostic, case-insensitive, files with size and optional content – without content a pattern of their size, the same
  `contentSeed` gives the same bytes – times, attributes, links, `NeedsAdmin` folders readable once `IsElevated`, files `SetInUse`; used
  by the demo, the snapshots and unit tests).
- `IRegistry` – keys written "HKCU\Software\…", "HKLM\SOFTWARE\WOW6432Node\…" (the 32-bit view by its name, the real registry opened in its
  64-bit view), values (`RegistryValue`: kind and data, JSON-friendly), sub keys, set/delete values, create/delete keys.
  `RegistrySnapshots` takes a key with everything in it, writes it back and writes the .reg file. `WindowsRegistry` (real, Windows only) and
  `MemoryRegistry` (HKLM needs `IsElevated`).
- `IProcessList` – running process names (a browser that must be closed). `SystemProcessList` / `MemoryProcessList`.
- `ICommandRunner` – external commands (`winget`, `brew`, `mas`, `ipconfig /flushdns`, `osascript`, `launchctl`, `mdfind`) with output,
  `Find` (installed?), `RunElevatedAsync` (runas / osascript; a declined prompt is `DeclinedExitCode`). `ProcessCommandRunner` (through
  `ProcessRunner`) / `ScriptedCommandRunner` (answers from a table by arguments prefix, records calls, `Elevated` decides what an elevated
  start does).
- `KnownPaths` – the resolved folders (`KnownFolder` enum: UserTemp, WindowsTemp, LocalAppData, RoamingAppData, LocalLowAppData,
  ProgramData, ProgramFiles(X86), UserProfile = Home, Users, SystemDrive, Windows, System, Recent, StartMenu, CommonStartMenu, Startup,
  CommonStartup, RecycleBin, Desktop, Documents, Downloads, Pictures, Music, Videos, Library, LibraryCaches, LibraryLogs, ApplicationSupport,
  Preferences, Containers, LaunchAgents, DiagnosticReports, Trash, Applications, UserApplications, SystemLibrary, SystemCaches, SystemLogs,
  SystemLaunchAgents, SystemLaunchDaemons, ThixCleanerData); `DataFolder`, `BackupFolder`, `Resolve(folder, relative)`; `ForThisComputer()`,
  `ForDemo(platform)`, `ForSandbox(folder, platform)`.
- `Machine` static: `Files`, `Registry`, `Processes`, `Commands`, `Paths`, `Platform` (`OsPlatform.Windows` / `OsPlatform.MacOS` – a
  test or the demo may simulate macOS on Windows), `IsWindows`, `IsMacOS`, `IsElevated`, `ComputerName` (the title bar shows it), `IsDemo`,
  `BackupFolder`; `Machine.UseThisComputer()`, `Machine.UseDemo(platform?)`, `Machine.Use(MachineContext)` (tests:
  `MachineContext.InMemory(platform)`), `Machine.Changed`.
- `DemoMachine` builds a believable demo computer (Windows "ANNA-PC" and "Annas MacBook Pro") in memory: temp files, browser caches and
  real SQLite cookie / history databases of Edge/Chrome/Firefox (`DemoBrowserData`), crash dumps, logs, a full recycle bin ($I metadata) /
  Trash, registry issues, startup entries with StartupApproved, installed programs (uninstall entries, app bundles with Info.plist),
  LaunchAgents, app leftovers, big folders and duplicates; folders that need administrator rights, files in use, Edge running. Its
  elevation runs the helper's job in-process. `SampleData` adds the history: real runs at earlier moments with real backups in memory.
  `THIXCLEANER_DEMO=1` (or `windows` / `mac`) runs the app on it with a data folder of its own; the snapshots and the self test always do.

**Tests never touch this computer**: no real file outside a temp sandbox, no real registry, no real process, no real command.
Agents building ThixCleaner never run a clean, fix, uninstall, update or startup change against the real machine; an analysis (read only)
in a development run is fine.

## Elevation

The app runs as the user. Cleaners and fixes marked `RequiresAdmin` (Windows temp, Windows Update downloads, delivery optimization cache,
system error reports and dumps, HKLM registry fixes, machine-wide startup entries) are executed by an **elevated helper run** of the same
program: `ThixCleaner --elevated-job <job.json>` started with `runas` (UAC) on Windows, `osascript … with administrator privileges` on macOS.
The job is a list of primitive operations prepared by the normal process (remove file / folder, remove the matches of a rule below a root,
remove / set registry value, remove registry key, run command, restore items); the elevated run executes them through the same `RunSession`
into the same backup folder and writes its results next to the job (`<backup>/jobs/<job id>.json` → `.result.json`); the normal process
merges them into the run. Declining the prompt skips those items with "Administratorrechte abgelehnt". Without elevation the scan shows
"Administratorrechte nötig" instead of a size where it cannot read. The helper trusts nothing it reads: it is started as
`--elevated-job <job.json> <sha256 of the job>` (a job changed after the prompt is refused), the backup folder must lie in a folder
`backups`, every path passes `SafetyGuard` again, a rule's root must be one the helper resolves itself, a command must be one of
`ElevationService.AllowedCommands` (ipconfig, dscacheutil, killall, launchctl, winget); on macOS it gives the folders it made back to the
user (`chown`). Items that need administrator rights to go back are restored the same way (`RevertService.RevertElevatedAsync`).

## Model

`ThixCleaner.Core.Models` – every own row derives from the base entity of the scaffolding (Id, CreateDate, UpdateDate, SyncState):

- `CleanerDefinition` (record, not stored): `Id` (`win.system.temp`, `browser.edge.cache`, `mac.system.caches`…), `Category`
  (`System`, `Browser`, `Application`, `Developer`, `Privacy`, `ThixApps`), `Group` (display group: "Windows", "Microsoft Edge", "Discord"),
  `Name`, `Description` (German), `Platform` (null: both systems – the id is the same on both, so a synced profile selects it everywhere),
  `Risk` (`Safe`, `Caution`), `SelectedByDefault`, `RequiresAdmin`, `Revertibility`,
  `Recreatable` (caches/temp: come back by themselves), `BlockingProcesses` (must be closed, e.g. `msedge`), `Action` (`Files`,
  `RecycleBin`, `BrowserCookies`, `BrowserHistory`, `FlushDns`, `ClearClipboard`, `RegistryValues`), `Rules` (`FileRule`: `Root`
  KnownFolder or an absolute `Folder` (the own folders of a profile), `RelativePath` with `*` for one segment
  (`Google/Chrome/User Data/*/Cache`), `FilePattern` (";" for several; with a separator it is matched against the path below the root),
  `Recursive`, `MinAge`, `RemoveEmptyFolders`, `Platform` (null: both)). `CleanerCategory` › `CleanerGroup` › cleaners is the tree.
- `CleanProfile` (synced `profiles`): Name, Description, IsDefault (the built-in "Standard": fixed id
  `ProfileService.DefaultProfileId`, created with an old date so a change of any device wins, never deleted or renamed; without its own
  selection it is the catalog's defaults), SelectedCleanerIds (of both systems; each device uses its own), IncludeFolders (`IncludeFolder`:
  path, pattern, subfolders, min age in days – what the person typed; a folder missing on a device is skipped there), ExcludePatterns,
  `Schedule` (`ScheduleKind` `None`, `AtLogin`, `Daily`, `Weekly` + `TimeOnly` time + weekday), Quiet (no window, only a notification).
- `ExclusionRule` (synced `exclusions`): Value (path or pattern), Kind (`Folder`, `File`, `Pattern`), Note.
- `CookieKeep` (synced `cookies`): Domain (`example.com` keeps its sub domains; typed addresses are reduced to the domain without "www."),
  Note.
- `CleanRun` (summary synced `runs`, never with paths): Kind (`Clean`, `Registry`, `Leftovers`, `Startup`, `Programs`, `Duplicates`,
  `DiskCleanup`), ProfileName, Trigger (`Manual`, `Schedule`, `Tray`, `CommandLine`, `HealthCheck`), StartedAt, FinishedAt, DeviceName,
  ItemCount, SkippedCount, FailedCount, RemovedBytes, BackedUpBytes (what lies in the backup now), BackupFolder (its name, local only:
  `ForCloud()` leaves it out), BackupExpiresAt, BackupState (`Backed`, `Partial`, `None`, `Expired`, `Deleted`, `Restored`,
  `PartlyRestored`), Outcome (`Running`, `Completed`, `CompletedWithErrors`, `Cancelled`), Summary (German), IsRemote (from another device:
  only the summary, no items, not revertible here; never sent back), `HasBackup`.
- `RunItem` (local only): RunId, Kind (`File`, `Folder`, `Files` = the matches of a rule below a folder, `RegistryValue`, `RegistryKey`,
  `StartupEntry`, `DatabaseRows`, `Command`, `Program`), CleanerId, Location (original path / registry path / entry), BackupPath (relative to
  the backup folder: `items/<id>/<name>`), Bytes, FileCount, Outcome (`Removed`, `Skipped`, `Failed`, `Restored`, `RestoreFailed`),
  Revertible, BackedUp, Message, Data (JSON: `RegistryItemData` – key, value name, value before / after, key before – or a feature's own).
- Backup models: `BackupNeed`, `BackupPlan` (the pre-check), `RunStart`, `ItemOptions`, `RunProgress`, `RevertResult`, `PruneResult`,
  `BackupJournal`; the elevated helper: `ElevationJob`, `JobOperation`, `ElevationResult`; history: `RunQuery`, `RunPage`, `ItemQuery`,
  `ItemPage`, `HistoryTotals`.
- `AppSettings` (JSON settings store of the scaffolding): window, BackupMode, BackupRetentionDays (1–90), BackupMaxBytes (256 MB–2 TB),
  ConfirmBeforeCleaning, CloseBrowsers (`Skip` / `Ask`), DefaultProfileId (this device's profile of "Jetzt reinigen", null = "Standard"),
  SmartCleaning + SmartCleaningThresholdMegabytes (+ LastSmartCleaningCheck, remembered), update checks and full auto update, cloud
  settings. Autostart is the system's entry (AutostartService); an autostart always starts in the tray.

Store: SQLite `cleaner.db` with the relational rules of the Thix apps (PascalCase, `Id` 64 bit, `CreateDate`, `CreateUserId`, `UpdateDate`,
`UpdateUserId`, `UpdateState`, `SyncId` GUID, tombstones until the cloud has them). Tables: Profile, Exclusion, CookieKeep, Run (the JSON
shape of the scaffolding: SyncId, Name, Data, ClientUpdateDate, SyncState), RunItem (real columns; `RunId` → `Run.Id`; local only, goes with
its run). The app is not live yet: no migrations, schema version 1.

## Business layer (static classes, `ThixCleaner.Core.Business`)

- Foundation: `Machine`, `SafetyGuard`, `AccessPolicy` (machine policies: `LockConfiguration`, `DisableCloud`, `DisableUpdates`,
  `DisableRegistryCleaner`, `DisableUninstall`, `RequireBackup` – forces BackupMode `All`), `AccessGuard` (every change asks it: policies,
  admin rights, BackupMode: `EffectiveBackupMode`, `Ensure…`, `Can…`), `BackupService` (`Plan(needs)`, `BeginRun(RunStart)` →
  `RunSession`: `RemoveFile`, `RemoveFolder`, `RemoveRuleMatches`, `RemoveRule(cleaner, rule)`, `BackUpBeforeChange` (a database before
  SQL changes it), `RemoveRegistryValue`, `RemoveRegistryKey`, `SetRegistryValue`, `RecordCommand`, `RunCommandAsync`, `Record`, `Skip`,
  `Update`, `Log`, `Complete`; `Prune`, `DeleteBackup`, `TotalBytes`, `FolderOf`, `ReadJournal`, `CloseInterruptedRuns`), `RevertService`
  (`RevertRun`, `RevertItems`, `RevertElevatedAsync`, `CanRevert`, `FreeName`, `RegisterHandler(kind, …)` for a feature's own way back),
  `ElevationService` (`CreateJob(session, operations)`, `RunElevatedAsync(session, job)`, `ExecuteJobFile` = `--elevated-job`),
  `FileRules` (`Roots(rule)`, `Matches(rule, root)`), `HistoryService` (`Runs(query)`, `Get`, `Items(run[, query])`, `Devices`, `Totals`,
  `LastRun`, `LastRevertibleRun`, `Protocol`, `BackupFolderOf`), `SettingsService`, `SyncService`, `CleanerSyncItems`, `AutostartService`,
  `InstallService`, `UpdateService`, `MacAppBundle`, `CommandLine`, `SampleData`.
- Cleaning: `CleanerCatalog` (`For(platform)`, `ById(id[, platform])`, `Find(id)`, `Defaults(platform)`, `Tree(platform)`: the
  definitions, data-driven, Windows + macOS + browsers + apps + developer + Thix apps; the foundation has a starter set),
  `ScanService` (analysis: per cleaner the items, count, bytes, blocked by a running process, needs admin), `CleanService` (clean a scan
  result through a `RunSession`; special actions recycle bin, browser cookies/history via SQLite on the database file, DNS, clipboard),
  `HealthCheckService` (privacy, space, speed = startup entries, security = outdated programs).
- `RegistryScanService` + `RegistryFixService` (Windows), `LeftoverService` (macOS app leftovers).
- `StartupService`, `ProgramService`, `SoftwareUpdateService` (winget on Windows; Homebrew and `mas` on macOS when present).
- `DiskAnalyzerService`, `DuplicateService`.
- `ProfileService`, `ExclusionService`, `CookieKeepService`, `ScheduleService` (next due run, smart cleaning check).

Validation and permission checks live in the business layer; errors are `BusinessException(message, field)`.

## Cleaner catalog (content)

Windows, user: temporary files (`%TEMP%`, older than 24 h), recycle bin, thumbnail cache (`thumbcache_*.db`, locked ones skipped),
Windows error reports (user), crash dumps (`CrashDumps`), DirectX shader cache, recent documents and jump lists (Privacy, Caution),
DNS cache (None), clipboard (None). Windows, admin: Windows temp, Windows Update downloads (`SoftwareDistribution\Download`), delivery
optimization cache, system error reports (`ProgramData\Microsoft\Windows\WER`), system memory dumps (`Minidump`, `MEMORY.DMP`).

Browsers – Chromium family (Edge, Chrome, Brave, Vivaldi, Opera / Opera GX; every profile folder): cache (`Cache`, `Code Cache`, `GPUCache`,
`Service Worker/CacheStorage`), cookies (all rows except the kept domains, Caution), history (Caution), session. Firefox (every profile):
cache (`cache2`), cookies, history (SQL on `places.sqlite` – **never the file itself: it holds the bookmarks**), session. macOS also
Safari (cache; history needs "Festplattenvollzugriff" – a missing permission is reported, not an error). Never passwords, autofill,
payment data or bookmarks. Cookies and history need the browser closed (`BlockingProcesses`); caches are cleaned while it runs (locked
files skipped).

Applications: Microsoft Teams, Discord, Slack, Spotify, Zoom caches. Developer (not selected by default): NuGet HTTP cache, npm cache,
pip cache, Yarn cache, VS Code caches and logs; macOS also Xcode DerivedData, CoreSimulator caches, Homebrew cache, CocoaPods cache.
Thix apps (the family twist): old logs (older than 14 days) and left-over update downloads of the installed Thix apps.

macOS, user: user caches (`~/Library/Caches`), logs (`~/Library/Logs`), crash reports (`DiagnosticReports`), Trash, old installers in
Downloads (`*.dmg`, `*.pkg` older than 30 days, not selected, Caution), recent items (Caution), clipboard (None); admin: DNS cache (None).

## Registry (Windows) and app leftovers (macOS)

Registry issue types (each with a risk and the reason it is an issue): missing shared DLLs (HKLM, admin), invalid application paths
(`App Paths`), obsolete uninstall entries (program folder gone), invalid startup entries (Run values pointing to a missing program),
MUI cache entries of missing programs, unused file extensions (no handler, Caution), broken shortcuts in Start menu / desktop (file items).
Fixing writes the backup first (snapshot + `registry.reg`).

App leftovers (macOS): folders and files named after a bundle id (`com.vendor.app`) in `~/Library/Application Support`, `Caches`,
`Preferences` (`*.plist`), `Containers`, `Saved Application State`, `HTTPStorages`, `WebKit`, `Logs`, `LaunchAgents` whose app is not
installed (`/Applications`, `~/Applications`, Spotlight `mdfind kMDItemCFBundleIdentifier`). Never `com.apple.*`. Caution; backed up.

## Startup, programs, software updates

- Startup (Autostart): Windows `HKCU`/`HKLM` `Run` and `RunOnce` (+ `WOW6432Node`), the startup folders (user, all users), scheduled tasks
  that start at log-on (read only). Disable = the `StartupApproved` value like Task Manager (revertible); delete = value / shortcut into the
  backup. macOS `~/Library/LaunchAgents` (disable = plist moved into the backup + `launchctl bootout`), `/Library/LaunchAgents` and
  `LaunchDaemons` (read only, admin), login items (System Events via `osascript`; removal and re-adding).
- Programs: Windows uninstall entries (HKLM/HKCU + WOW6432Node: name, publisher, version, install date, size, uninstall command), action
  "Deinstallieren" (the vendor's uninstaller, `None`), "Eintrag entfernen" for an orphaned entry (registry, revertible). macOS apps in
  `/Applications` and `~/Applications` (Info.plist: name, version, bundle id, size): "Deinstallieren" moves the bundle and its leftovers into
  the backup (revertible).
- Software updates: `winget upgrade` (Windows), `brew outdated --json=v2` and `mas outdated` (macOS, when installed); update one or all
  ("Aktualisieren", `None`); "Nicht verfügbar" when the tool is missing.

## Disk analyzer and duplicates

- Disk analyzer (Speicher): a drive or folder; categories by extension (Bilder, Musik, Videos, Dokumente, Archive, Installationsdateien,
  Programme, Sonstige), the biggest folders and files; actions "Im Ordner zeigen" and "Entfernen" (through `RunSession`, revertible).
- Duplicates: folders, criteria (name, size, date, content = SHA-256 after size match), minimum size, skip hidden/system; groups; select
  "alle außer der neuesten / ältesten"; remove (revertible).

## Profiles, exclusions, cookies, schedule

- Profiles (Reinigungsprofile): which cleaners, own folders, exclusions, schedule. The default profile "Standard" is the cleaner defaults.
- Global exclusions and the cookie keep list.
- Schedule: the tray process runs a due profile (also missed ones after start-up, at most once), "Quiet" shows only a notification.
- Smart cleaning: at most daily, a quick scan of the default profile; above the threshold a notification "1,2 GB können bereinigt werden".
- Command line: `--clean [profile]` (headless run, exit code), `--health-check`, `--elevated-job <file>`.

## ThixCloud (MatCloud)

General sync of MatCloud, app id `clean`, collections `profiles`, `exclusions`, `cookies`, `runs` (summaries of every device:
date, kind, profile, counts, bytes, device; never a path). Last writer wins by `UpdatedAt`; deletes leave tombstones. The settings page
shows the sign-in (browser), the state and what is synced. History shows runs of other devices (filter "Gerät").

## UI (MatDesktop, rules DESK, TRAY, SETUP of MatDesign)

Navigation (MatNav), in this order, Ctrl/Cmd+1…9 for the first nine, +0 for Profile, +, for Einstellungen (MatNav's settings slot):

1. **Übersicht** – Zustandsprüfung: one button "Zustand prüfen", then tiles Datenschutz, Speicherplatz, Geschwindigkeit, Sicherheit with
   what was found, "Alles bereinigen" (the default profile's safe part) and links into the pages; last run, backups (size, "freigeben").
2. **Reinigung** – the cleaner tree (category › group › cleaner, check boxes, risk and revert badges), profile chooser, "Analysieren",
   result table (toolbar: search, filter category, sort size/name; pagination), "Reinigen" with the confirmation (sizes, backup, Endgültig).
3. **Registry** (Windows only) / **App-Reste** (macOS only) – scan, issue table with toolbar, select, "Ausgewählte beheben".
4. **Autostart** – list with toolbar (filter Quelle/Status), detail with Aktivieren/Deaktivieren, Im Ordner zeigen, <gap> Löschen.
5. **Programme** – list with toolbar, detail (facts), Deinstallieren, Eintrag entfernen.
6. **Software-Updates** – list of outdated programs, Aktualisieren / Alle aktualisieren.
7. **Speicher** – disk analyzer.
8. **Duplikate** – duplicate finder.
9. **Verlauf** – runs (toolbar: search, filter Art/Gerät/Sicherung, sort; pagination); detail with tabs **Übersicht** (facts, "Rückgängig
   machen", "Protokoll exportieren", "Sicherung öffnen", <gap> "Sicherung löschen") | **Elemente** (items with toolbar, check boxes,
   "Ausgewählte wiederherstellen") | **Protokoll** (the log).
10. **Profile** – list page + create/update page (tabs Allgemein | Bereiche | Eigene Ordner | Ausnahmen | Zeitplan) with delete.
11. **Einstellungen** – tabs Allgemein | Reinigung & Sicherung | Ausnahmen | Cookies | Zeitplan | Cloud | Updates | Erweitert. Ausnahmen and
    Cookies are list + create/update with delete (CRUD rule).

Foot of the menu: cloud state, version → About page. No command palette.
UI rules of the Thix apps: toolbar above every list (search, filter, sort – `ListToolbar`); tables with `DataTable`, pagination below;
actions below, left-aligned, one line, positive to negative, delete with a gap; icons where they help; tabs for areas of one item; hide what
does not apply (Windows-only things on macOS and vice versa, the time of a schedule "Bei der Anmeldung"); cards keep their distance; colours
only from MatDesktop's theme; several instances of a control on one page must work.

Tray / menu bar: Zustand prüfen, Jetzt reinigen (default profile), Letzte Reinigung rückgängig machen, ThixCleaner öffnen, Beenden.
Notification after a scheduled or tray run: "ThixCleaner hat 1,2 GB bereinigt" (+ "Rückgängig").

## Build structure and ownership

```
src/ThixCleaner.Core    Models, Business (static), Machine (abstractions + real + memory + DemoMachine), Infrastructure, Platform,
                        MatCloud (COPY of the contract)
src/ThixCleaner         Avalonia app: App, MainWindow, Pages, Controls, Tray, Setup, Dialogs, MatDesktop (COPY), Snapshot, SelfTest
tests/ThixCleaner.Tests
```

Extension points that keep parallel work apart: `static partial class Texts` (one file per area; Texts.cs has `Texts.Of(value)` for every
enum of the models and `BackupLine(run)`), `static partial class DemoMachine` (one seed file per area implementing one of the partial
methods `SeedClean`, `SeedRegistry`, `SeedLeftovers`, `SeedStartup`, `SeedPrograms`, `SeedUpdates`, `SeedDisk`, `SeedDuplicates` with a
`DemoBuilder`, and `SeedHistory(DemoHistory)` for runs), `static partial class CleanerCatalog` (`AddDefinitions`; the starter set is in
CleanerCatalog.Definitions.cs), `RevertService.RegisterHandler`, every page has `public static IEnumerable<SnapshotScene> Scenes()` in its
own file (Snapshot.cs only lists the pages), one test file per area.

## Versioning, CI, setup

As ThixDock: `Directory.Build.props` (major 0, minor 1), release `0.1.<run>-<yyyyMMdd>` on main, nightly `nightly-<run>-<yyyyMMdd>` on dev,
local `local-<yyyyMMdd>`. `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixCleanerSetup.exe`, self test),
macOS (test, publish osx-arm64 + osx-x64, `scripts/package-macos.sh` → dmg/zip), publish (manifest `thixcleaner-update.json`, rolling
releases `release-channel` / `nightly-channel`, versioned release `v<version>` on main). Commits are authored by Matthias Schmoldt only –
no co-author trailers, no other names, no "generated with" lines.
