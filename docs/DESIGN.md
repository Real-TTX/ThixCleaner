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
- The backup of a run is a folder `<data>/backups/<yyyyMMdd-HHmmss>-<run id>/` with `items/<item id>` (the moved files and folders),
  `journal.json` (all items: the backup describes itself even without the database), `registry.reg` (Windows: every registry value and key
  of the run in .reg format, for a manual restore), `log.txt` (the protocol).
- Files are **moved** into the backup (rename on the same volume; copy + delete across volumes). Registry keys and values are exported
  before they are deleted (JSON snapshot in the item + `registry.reg`).
- **Revert** (`RevertService`): a whole run or chosen items. Files go back to their original place; if that place is taken now, the file is
  restored next to it as `name (wiederhergestellt).ext`. Registry values/keys are written back. Startup entries are enabled again.
  Each item reports its outcome (`Restored`, `RestoreFailed` with the reason). A run that was reverted shows "Wiederhergestellt" or
  "Teilweise wiederhergestellt".
- **Retention**: backups expire after `BackupRetentionDays` (default 7) or when all backups together exceed `BackupMaxBytes` (default
  10 GB, oldest first). The space of a backed-up item is only free once its backup is gone: the UI says so ("1,8 GB bereinigt · 1,8 GB in der
  Sicherung bis 9.12.") and offers "Sicherung jetzt löschen" (the space is free at once; the run is no longer revertible).
- **BackupMode** setting: `All` (default: everything is backed up), `Important` (re-creatable caches and temporary files are removed
  directly, everything else is backed up), `None` (nothing is backed up; every confirmation says "Endgültig"). When a backup would exceed
  `BackupMaxBytes`, re-creatable items go without backup first; if that is still not enough, the confirmation tells how much cannot be
  backed up and the user decides ("Ohne Sicherung fortfahren" / "Abbrechen").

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

- Only paths inside the root of the cleaner rule that found them, or inside a folder the user chose (disk analyzer, duplicates, custom
  folders of a profile).
- Never: drive roots, the Windows folder itself and `System32`/`SysWOW64`/`WinSxS`, `Program Files*`, `ProgramData` itself, the user
  profile / home folder itself, the user's top folders themselves (Documents, Desktop, Pictures, Music, Videos, Downloads), `/System`,
  `/Library` itself, `/Applications` itself, `/usr`, `/bin`, `/sbin`, `/etc`, `/private` (except temp), ThixCleaner's own data and backup
  folders, the folders of other Thix apps' databases.
- Never follows reparse points, junctions or symbolic links: they are removed as links (if inside the rule) but never entered.
- Honours the global **exclusions** and the exclusions of the profile.
- Refuses with a `BusinessException` (German message), which becomes a `Skipped` item with the reason.

## Machine abstraction (testable, demo-able)

The business layer never calls `File`, `Directory`, `Registry` or `Process` directly; it uses `Machine` (namespace
`ThixCleaner.Core.Machine`):

- `IFileSystem` – enumerate (lazily, without following links), file/folder info (size, times, attributes, is link), move, copy, delete,
  exists, create folder, read/write small files. `PhysicalFileSystem` (real) and `MemoryFileSystem` (in memory: separator-agnostic,
  case-insensitive, files with size and optional content; used by the demo, the snapshots and unit tests).
- `IRegistry` – open keys of a hive/view, values with kind and data, sub keys, delete/write values and keys. `WindowsRegistry` (real,
  Windows only) and `MemoryRegistry`.
- `IProcessList` – running process names (a browser that must be closed). `SystemProcessList` / `MemoryProcessList`.
- `ICommandRunner` – external commands (`winget`, `brew`, `mas`, `ipconfig /flushdns`, `osascript`, `launchctl`, `mdfind`) with output.
  `ProcessCommandRunner` / `ScriptedCommandRunner` (answers from a table, records calls).
- `KnownPaths` – the resolved folders (`KnownFolder` enum: UserTemp, WindowsTemp, LocalAppData, RoamingAppData, ProgramData,
  UserProfile, Windows, Recent, StartMenu, CommonStartMenu, Startup, CommonStartup, Desktop, Documents, Downloads, Home, Library,
  LibraryCaches, LibraryLogs, ApplicationSupport, Preferences, Trash, Applications, UserApplications, …).
- `Machine` static: `Files`, `Registry`, `Processes`, `Commands`, `Paths`, `Platform` (`OsPlatform.Windows` / `OsPlatform.MacOS` – a
  test or the demo may simulate macOS on Windows), `IsElevated`, `ComputerName`; `Machine.UseThisComputer()`, `Machine.UseDemo()`,
  `Machine.Use(...)` (tests).
- `DemoMachine` builds a believable demo computer (Windows "ANNA-PC" and a macOS variant) in memory: temp files, browser caches and
  cookie databases of Edge/Chrome/Firefox, crash dumps, logs, a full recycle bin, registry issues, startup entries, installed programs,
  outdated programs (scripted winget answers), big folders and duplicates. `THIXCLEANER_DEMO=1` runs the app on it; snapshots always do.

**Tests never touch this computer**: no real file outside a temp sandbox, no real registry, no real process, no real command.
Agents building ThixCleaner never run a clean, fix, uninstall, update or startup change against the real machine; an analysis (read only)
in a development run is fine.

## Elevation

The app runs as the user. Cleaners and fixes marked `RequiresAdmin` (Windows temp, Windows Update downloads, delivery optimization cache,
system error reports and dumps, HKLM registry fixes, machine-wide startup entries) are executed by an **elevated helper run** of the same
program: `ThixCleaner --elevated-job <job.json>` started with `runas` (UAC) on Windows, `osascript … with administrator privileges` on macOS.
The job is a list of primitive operations prepared by the normal process (remove file, remove the matches of a rule below a root, remove /
set registry value, remove registry key, run command); the elevated run executes them through the same `RunSession` into the same backup
folder and writes its results next to the job; the normal process merges them into the run. Declining the prompt skips those items with
"Administratorrechte abgelehnt". Without elevation the scan shows "Administratorrechte nötig" instead of a size where it cannot read.

## Model

`ThixCleaner.Core.Models` – every own row derives from the base entity of the scaffolding (Id, CreateDate, UpdateDate, SyncState):

- `CleanerDefinition` (record, not stored): `Id` (`win.system.temp`, `browser.edge.cache`, `mac.system.caches`…), `Category`
  (`System`, `Browser`, `Application`, `Developer`, `Privacy`, `ThixApps`), `Group` (display group: "Windows", "Microsoft Edge", "Discord"),
  `Name`, `Description` (German), `Platform`, `Risk` (`Safe`, `Caution`), `SelectedByDefault`, `RequiresAdmin`, `Revertibility`,
  `Recreatable` (caches/temp: come back by themselves), `BlockingProcesses` (must be closed, e.g. `msedge`), `Action` (`Files`,
  `RecycleBin`, `BrowserCookies`, `BrowserHistory`, `FlushDns`, `ClearClipboard`, `RegistryValues`), `Rules` (`FileRule`: `Root`
  KnownFolder, `RelativePath` with `*` for one segment (`Google/Chrome/User Data/*/Cache`), `FilePattern`, `Recursive`, `MinAge`,
  `RemoveEmptyFolders`).
- `CleanProfile` (synced `profiles`): Name, Description, IsDefault, SelectedCleanerIds, IncludeFolders (path, pattern, subfolders,
  min age), ExcludePatterns, Schedule (`None`, `AtLogin`, `Daily`, `Weekly` + time + weekday), Quiet (no window, only a notification).
- `ExclusionRule` (synced `exclusions`): Path or pattern, Kind (`Folder`, `File`, `Pattern`), Note.
- `CookieKeep` (synced `cookies`): Domain (`example.com` keeps its sub domains), Note.
- `CleanRun` (summary synced `runs`, never with paths): Kind (`Clean`, `Registry`, `Leftovers`, `Startup`, `Programs`, `Duplicates`,
  `DiskCleanup`), ProfileName, Trigger (`Manual`, `Schedule`, `Tray`, `CommandLine`, `HealthCheck`), StartedAt, FinishedAt, DeviceName,
  ItemCount, RemovedBytes, BackedUpBytes, BackupFolder, BackupExpiresAt, BackupState (`Backed`, `Partial`, `None`, `Expired`, `Deleted`,
  `Restored`, `PartlyRestored`), Outcome (`Completed`, `CompletedWithErrors`, `Cancelled`), Summary (German), IsRemote (from another device:
  only the summary, no items, not revertible here).
- `RunItem` (local only): RunId, Kind (`File`, `Folder`, `RegistryValue`, `RegistryKey`, `StartupEntry`, `DatabaseRows`, `Command`,
  `Program`), CleanerId, Location (original path / registry path / entry), BackupPath (relative to the backup folder), Bytes, Outcome
  (`Removed`, `Skipped`, `Failed`, `Restored`, `RestoreFailed`), Revertible, BackedUp, Message, Data (JSON: registry snapshot, startup entry).
- `AppSettings` (JSON settings store of the scaffolding): window, autostart, start in tray, BackupMode, BackupRetentionDays, BackupMaxBytes,
  ConfirmBeforeCleaning, CloseBrowsers (`Skip` / `Ask`), DefaultProfileId, SmartCleaning (notify when the junk exceeds N MB, checked at most
  daily), update channel and full auto update, cloud settings.

Store: SQLite `cleaner.db` with the relational rules of the Thix apps (PascalCase, `Id` 64 bit, `CreateDate`, `CreateUserId`, `UpdateDate`,
`UpdateUserId`, `UpdateState`, `SyncId` GUID, tombstones until the cloud has them). Tables: Profile, Exclusion, CookieKeep, Run, RunItem.

## Business layer (static classes, `ThixCleaner.Core.Business`)

- Foundation: `Machine`, `SafetyGuard`, `AccessPolicy` (machine policies: `LockConfiguration`, `DisableCloud`, `DisableUpdates`,
  `DisableRegistryCleaner`, `DisableUninstall`, `RequireBackup` – forces BackupMode `All`), `AccessGuard` (every change asks it: policies,
  admin rights, BackupMode), `BackupService` (`BeginRun(...)` → `RunSession`: `RemoveFile`, `RemoveFolder`, `RemoveRuleMatches`,
  `RemoveRegistryValue`, `RemoveRegistryKey`, `SetRegistryValue`, `RecordCommand`, `Log`, `Complete`; `Prune`, `DeleteBackup`,
  `TotalBytes`), `RevertService`, `ElevationService`, `HistoryService` (queries of runs and items), `SettingsService`, `SyncService`,
  `CleanerSyncItems`, `AutostartService`, `InstallService`, `UpdateService`, `MacAppBundle`, `CommandLine`, `SampleData`.
- Cleaning: `CleanerCatalog` (`For(platform)`: the definitions, data-driven, Windows + macOS + browsers + apps + developer + Thix apps),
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

Extension points that keep parallel work apart: `static partial class Texts` (one file per area), `static partial class DemoMachine`
(one seed file per area), every page has `public static IEnumerable<SnapshotScene> Scenes()` in its own file (Snapshot.cs only lists the
pages), one test file per area.

## Versioning, CI, setup

As ThixDock: `Directory.Build.props` (major 0, minor 1), release `0.1.<run>-<yyyyMMdd>` on main, nightly `nightly-<run>-<yyyyMMdd>` on dev,
local `local-<yyyyMMdd>`. `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixCleanerSetup.exe`, self test),
macOS (test, publish osx-arm64 + osx-x64, `scripts/package-macos.sh` → dmg/zip), publish (manifest `thixcleaner-update.json`, rolling
releases `release-channel` / `nightly-channel`, versioned release `v<version>` on main). Commits are authored by Matthias Schmoldt only –
no co-author trailers, no other names, no "generated with" lines.
