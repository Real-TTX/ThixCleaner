# ThixCleaner – design

Binding design for the build of ThixCleaner. Keep it in sync with the code (CLAUDE.md links here). UI in **German and English** (MatDesign docs/LANGUAGES.md; the German words of this document are the German texts of the pairs), code,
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
- Files are **moved** into the backup file by file (rename on the same volume; copy + delete across volumes – a copy whose original could not
  be deleted is no move; a file in use stays and is counted), links as links (a symbolic link is made again at the target, never copied).
  Registry keys and values are exported before they are deleted (JSON snapshot in the item + `registry.reg`, UTF-16 with its BOM as regedit
  reads it; a key whose delete stopped at a protected sub key keeps its snapshot and stays revertible). Every kind of value comes along – the
  kinds .NET cannot read (REG_LINK, REG_RESOURCE_LIST, REG_FULL_RESOURCE_DESCRIPTOR, REG_RESOURCE_REQUIREMENTS_LIST, REG_DWORD_BIG_ENDIAN, a
  DWORD or QWORD with more bytes than one holds – a shorter one .NET reads as its number) raw, as type number and bytes (`RegistryKind.Raw`,
  `hex(n):…` in `registry.reg`, written back with RegSetValueEx); a key with a value that cannot be read at all is never removed
  (`IncompleteSnapshotException`: no key goes without a full snapshot), and such a value itself is never removed or written over
  (`RegistrySnapshots.IsUnreadable`: it is neither "missing" nor "no value before", whose way back would delete it) – nor written back over by a
  revert. Every item is in the database the
  moment it happens – a folder or a rule's root is recorded *before* its first file moves and saves its progress; a crash loses nothing:
  `BackupService.CloseInterruptedRuns` (at the next run, at the start of the app and of `--clean`) closes the interrupted run as "Abgebrochen",
  counts such an item again from what lies in the backup, takes in the elevated helper's results that never came back and writes journal.json,
  registry.reg and the end of the protocol again. A run in progress in another ThixCleaner process (its `running.lock` in the backup folder is
  held) is never closed, pruned or deleted. **One run or revert at a time**, in every ThixCleaner process with the same data folder (the window
  with its tray and schedule, `--clean` of a task): `BackupService.BeginRun` and `BeginRevert` take the lock of runs and reverts atomically
  themselves – `WorkLock`, `work.lock` in the data folder opened with FileShare.None (Windows: no sharing; macOS: flock), held until the run is
  complete (`Complete`, `Abort`; it prunes under its own lock first) or the revert ends (also while the system asks for the helper's rights). The
  system lets go of it when a process ends, also a crashed one, so a lock of a dead process never blocks; the file stays. A second run or revert –
  of this or another process – gets `RunBusyException` ("Ein anderer Lauf oder ein Rückgängigmachen ist gerade im Gange …", nothing changed): the
  schedule waits for its next look (a line in the log), the tray and the notification's "Rückgängig" say it in a notification, `--clean` ends with
  exit code 4, the pages show it as a note (InfoBar, warning). `Prune`, the housekeeping and deleting backups take the same lock.
  `BackupService.IsAnyRunActive` (a run or a revert here, the lock or a run's `running.lock` held elsewhere) is only the quick hint of the tray's
  state, the schedule and `--clean` before an analysis. The journal is written every 100 items and at the end. An unexpected error ends a feature's run as
  "mit Fehlern" (`BackupService.Abort`), never leaves it "running". A run is never cut on purpose: an automatic update waits while a run is
  in progress (`BackupService.HasActiveRuns`) or the schedule is busy or "Bei der Anmeldung" has still to run, an install from the settings
  is refused then, and "Beenden" and the setup's exit signal let the run finish first (bounded; the schedule's run is cancelled and completes
  as "Abgebrochen"; the setup waits up to 2 minutes before it kills).
- **Revert** (`RevertService`): a whole run or chosen items. Files go back to their original place; if that place is taken now, the file is
  restored next to it as `name (wiederhergestellt).ext` (an empty folder comes back too). A browser database is **never swapped back**: the
  rows the clean removed go back into the database as it is now (the copy attached, missing rows inserted, ids mapped), so bookmarks, logins
  and history written since stay; the database before the revert stays in the backup; a browser that runs or left a `-wal` / `-journal`
  refuses the revert. Registry values/keys are written back – only while the place is as the change left it: a value or key written again
  since (a program installed anew) is never overwritten ("Seit der Änderung verändert", final); a key a write made because it was missing
  (`RegistryItemData.CreatedKeys`) goes again while it holds nothing. Startup entries are enabled again. Each item
  reports its outcome (`Restored`, `RestoreFailed` with the reason). A run that was reverted shows "Wiederhergestellt" or "Teilweise
  wiederhergestellt". A revert holds the lock of runs and reverts from its beginning to its end and reads the run again under it: no pruning or
  deleting of any process touches its backup meanwhile. A recycle bin entry goes back only with its `$I`
  file (`HistoryService.WithCompanions`): chosen alone the `$I` file is refused, chosen with its `$R` file it comes along; the history names
  such items by their original path ("Papierkorb · …"). The overview of a run and every question before a revert say these rules – only the
  ones that apply to its items (`Texts.RevertRules`) – and until when the backup lasts; after it expired nothing comes back. "Rückgängig
  machen" of Verlauf and "Letzten Lauf rückgängig machen" of the tray ask the same question (`Texts.RevertQuestion`: which run, what comes
  back, what went without a backup).
- **Retention**: backups expire after `BackupRetentionDays` (default 7) or when all backups together exceed `BackupMaxBytes` (default
  10 GB, oldest first – `BackupService.Prune`, after every run with the new one kept, at the start of the app and every hour in the tray
  process's schedule, under the lock of runs and reverts – never while a run or a revert of any process is in progress: `BackupService.Prune`
  takes it, `PruneWhenIdle` waits for the next look). A backup stops counting
  before it is deleted: one that cannot be deleted completely (a file open) is no backup any more, never makes a newer one go in its place, and
  its rest goes at the next pruning. The space of a backed-up item is only free once its
  backup is gone: the UI says so ("1,8 GB bereinigt · 1,8 GB in der Sicherung bis 9.12.", `Texts.BackupLine`) and offers "Sicherung jetzt
  löschen" (the space is free at once; the run is no longer revertible). Expiring or deleting removes `items/` and `registry.reg`; the
  journal and the protocol stay `ProtocolRetentionDays` (90) days, then the folder goes (also a folder no run knows, after the retention).
- **BackupMode** setting: `All` (default: everything is backed up), `Important` (re-creatable caches and temporary files are removed
  directly, everything else is backed up), `None` (nothing is backed up; every confirmation says "Endgültig"). When a backup would exceed
  `BackupMaxBytes`, re-creatable items go without backup first; if that is still not enough, the confirmation tells how much cannot be
  backed up and the user decides ("Ohne Sicherung fortfahren" / "Abbrechen"). Then a folder or a rule's root goes into the backup file by file
  while the limit lasts and only the rest goes without (an item of its own says so); a single file or an app bundle goes whole or not at all
  (`BackupNeed.Divisible`, `ItemOptions.KeepWhole`) – the plan counts it the same way. The limit is for the run itself: older backups are released
  oldest first to make room (`BackupPlan.ReleasedBytes` tells how much). **A backup never fills its drive**: the limit of a run is the smaller of
  `BackupMaxBytes` and what the drive of the backup folder can take – its free space (`IFileSystem.DriveOf`) less 1 GB, 5 % of a small drive
  (`BackupService.SpaceForBackup`; older backups released after the run do not count, they are still there during it). A shortfall of the drive
  is answered like the limit (`BackupPlan.SpaceBytes`, `IsShortOfSpace`; the words name the drive – `Texts.DoesNotFit`, "… – auf „Windows (C:)“
  sind nur noch 1,50 GB frei"; the note of the review pages is titled "Laufwerk der Sicherung voll" instead of "Sicherung voll"), and the
  session's budget is the same, so also a run without a plan stops backing up there – the elevated helper's part too, whose job carries the
  drive's name (`ElevationJob.BackupDriveName`) so its words name the drive as well. The measure is
  deliberately simple: what goes into the backup counts against the free space, also a move on the same drive (which takes no new space).
  `BackupService.Plan(needs)` is this pre-check; the confirmed plan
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
| Browser cookies (all except the kept domains), browser history | Full | the browser's database file is backed up before the change; the revert puts the removed rows back into the database as it is now (only while the browser is closed and closed cleanly) |
| Registry values and keys (Windows) | Full | snapshot + `.reg` before deletion (every kind of value, the ones .NET cannot read raw), written back – never over a value or key written again since; a key with a value that cannot be read is never removed |
| Autostart entry disabled / deleted | Full | Windows: `StartupApproved` value / registry value backed up (a packaged app: its value `State`, never deleted); macOS: LaunchAgent plist moved into the backup, login items re-added |
| Tweak applied or set to its standard | Full | Windows: every value before in the journal and in `registry.reg`, written back only while it is what the run left, keys the tweak made go again; macOS: the value before in the journal with its exact type, written back with `defaults` under the same rule. A run that set tweaks to their standard does not go back under the policy DisableTweaks (it would apply them again); "Auf Standard zurücksetzen" / "Anwenden" stay possible |
| macOS app uninstalled (app bundle + leftovers) | Full | bundle and leftovers moved into the backup; an app of root comes back through the helper with the owner, group and mode it had (`MacOwnership`) |
| Windows program uninstalled with its own uninstaller | None | the vendor's uninstaller cannot be undone |
| Software update installed (winget / Homebrew / mas) | None | no downgrade (recorded as a run of kind `Programs`: there is no run kind of its own) |
| DNS cache flushed, clipboard cleared | None | nothing to keep |
| Anything removed with `BackupMode = None` or over the backup limit (or without room on the backup's drive) | None | recorded in the journal as "ohne Sicherung" |
| Anything whose backup expired or was deleted | None | only the journal and the protocol stay |

On macOS "disabled" lives in the backup: a disabled LaunchAgent or login item is shown as "Deaktiviert" only while its backup exists – once
the backup expires (or is pruned or deleted) it is gone for good, and the detail says so ("liegt in der Sicherung bis …"). Disabling is
therefore refused under BackupMode `None` (deleting is allowed there and final). A revert from Verlauf puts the plist back without
`launchctl bootstrap` (it loads at the next sign-in); "Aktivieren" on the page does the bootstrap.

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
  `updates/` may go: `CheckChosenFolder` accepts such a folder as the root of a rule, the folder itself is never removed).
- Registry: only `HKCU` and `HKLM` (never `HKU`, `HKCC`, `HKCR` – other names of the same keys); never `HKLM\SYSTEM`, `SAM`, `SECURITY`,
  `HARDWARE`, `BCD`, the `Policies` keys (`SOFTWARE\Policies` and `CurrentVersion\Policies` of both hives and views), Winlogon (both hives);
  never a key with fewer than four parts or one of the structural keys themselves (`Run`, `Uninstall`, `App Paths`, `Classes`, `CLSID` …);
  values only in keys of three parts or more.
- Never follows reparse points, junctions or symbolic links: they are removed as links (if inside the rule) but never entered; a path
  behind one (between the root and the path, the root included) is refused. Device paths (`\\?\…`, `\\.\…`) and shares of this computer
  (`\\localhost\C$\…`) are refused: the rules compare text. A folder the person typed or picked (disk analyzer, duplicates, own folders) is
  also checked where it really is (`IFileSystem.FinalPath`: links, subst drives, short names, `/Volumes/Macintosh HD` resolved).
- A place that may not even be looked at (`Info` throws `UnauthorizedAccessException`: a folder of another account, macOS's privacy
  protection) is not "missing": a rule's root below it is kept (unreadable – the admin cleaner's elevated job looks again), the way to a path
  cannot be checked and it is not removed.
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
  files, `Drives`, `DriveOf` (the drive or volume of a path with its free space: Windows GetVolumePathName + GetDiskFreeSpaceEx, elsewhere
  statvfs; in memory the deepest drive added; null when unknown), `FinalPath` (where a path really is), on macOS `OwnerOf` (owner, group and
  mode by lstat – `UnixOwner`; `MacOwner` reads Darwin's struct stat and trusts it only where it agrees with .NET; nobody (-2) is not known),
  `CanWrite` (access W_OK), `ChangeFolderOwner` (the helper: fchown / fchmod of a folder opened without a link on the way, never a set-id bit)
  and `ReadPlainFile` (a small regular file read as data: never through a link, never waiting on a FIFO, of the owners given).
  `Info` / `FileExists` / `FolderExists` throw `UnauthorizedAccessException` for a place
  that may not even be looked at (`TryInfo` answers without throwing). `PhysicalFileSystem` (real: every reparse point of a folder is a link) and `MemoryFileSystem` (in memory:
  separator-agnostic, case-insensitive, files with size and optional content – without content a pattern of their size, the same
  `contentSeed` gives the same bytes – times, attributes, links, `NeedsAdmin` folders readable once `IsElevated`, files `SetInUse`, the owners
  of macOS with `UserId` and `SetOwner` – what is made while elevated belongs to root, a move keeps the owner, `ChangeFolderOwner` refuses a
  link or file and is recorded in `OwnerChanges`; used by the demo, the snapshots and unit tests).
- `IRegistry` – keys written "HKCU\Software\…", "HKLM\SOFTWARE\WOW6432Node\…" (the 32-bit view by its name, the real registry opened in its
  64-bit view), values (`RegistryValue`: kind and data, JSON-friendly; `RegistryKind.Raw` = type number + bytes for the kinds .NET cannot
  read), the names of all values (`ValueNames`, also of one that cannot be read), sub keys, set/delete values, create/delete keys.
  `RegistrySnapshots` takes a key with everything in it (or throws `IncompleteSnapshotException`), writes it back and writes the .reg file.
  `WindowsRegistry` (real, Windows only; RegQueryValueEx / RegSetValueEx for the raw kinds) and `MemoryRegistry` (HKLM needs `IsElevated`;
  `SeedUnreadable` for a value that cannot be read; `DenyWrites` for a key Windows protects from programs).
- `PreferenceValue` (Machine/Preferences.cs) – a value of the macOS preferences with its exact type (bool, integer, real, string; JSON-friendly),
  its `defaults write` arguments, `SameData` (exact) and `SameMeaning` (true = 1 = "YES", for the state only). `MemoryDefaults` is the
  `defaults` tool in memory (export as XML, read, typed write, delete, a domain that refuses writes), routed into a `ScriptedCommandRunner`
  (`Route(program, handler)`: a program with a state of its own).
- `IProcessList` – running process names (a browser that must be closed), the session of this process and whether a program runs in it (the
  Explorer of this session, never another signed-in user's). `SystemProcessList` / `MemoryProcessList` (`StartElsewhere`: another session).
- `ICommandRunner` – external commands (`winget`, `brew`, `mas`, `ipconfig /flushdns`, `osascript`, `launchctl`, `mdfind`, `powershell`
  Get-AppxPackage) with output,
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
  test or the demo may simulate macOS on Windows), `IsWindows`, `IsMacOS`, `IsElevated`, `UserId` (macOS), `ComputerName` (the title bar shows it), `IsDemo`,
  `BackupFolder`; `Machine.UseThisComputer()`, `Machine.UseDemo(platform?)`, `Machine.Use(MachineContext)` (tests:
  `MachineContext.InMemory(platform)`), `Machine.Changed`.
- `DemoMachine` builds a believable demo computer (Windows "ANNA-PC" and "Annas MacBook Pro") in memory: temp files, browser caches and
  real SQLite cookie / history databases of Edge/Chrome/Firefox (`DemoBrowserData`), crash dumps, logs, a full recycle bin ($I metadata) /
  Trash, registry issues, startup entries with StartupApproved, packaged apps with startup tasks (Teams on, Xbox off by the person),
  installed programs (uninstall entries, app bundles with Info.plist), LaunchAgents, app leftovers, big folders and duplicates; folders that
  need administrator rights, files in use, Edge running; on the Mac the owners (Anna 501, `/Applications` of root and admin, Slack and Xcode
  of root). Its elevation runs the helper's job in-process. `SampleData` adds the history: real runs at earlier moments with real backups in
  memory.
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
`backups`, every path passes `SafetyGuard` again – right before each move, nothing remembered –, the folders of the backup it writes into
must be no links, a rule is the catalog's own rule of an administrator cleaner with a root the helper resolves itself (never the job's
rule), a registry change must lie in the places of the features (`ElevationService.IsJobRegistryKey`: CurrentVersion's Run, RunOnce,
App Paths, Uninstall, SharedDLLs, StartupApproved of HKLM, and exactly the HKLM places of the tweak catalog – there each operation must be
exactly the catalog tweak's key, value name and data, `TweakCatalog.AllowsElevated`, and each item it puts back exactly what the catalog
tweak changed, `TweakCatalog.AllowsElevatedRestore`) and, at a place of a feature, carry that feature's cleaner id (`FeaturePlaces`: the
startup manager's `startup` Run, RunOnce and StartupApproved, `registry.startup` Run, `registry.apppaths` App Paths, `registry.uninstall`
and `programs.entry` Uninstall, `registry.shareddlls` SharedDLLs – a tweak's id never changes Run), a command is one of
`ElevationService.AllowedCommands` – a fixed program with fixed arguments (`ipconfig /flushdns`, `dscacheutil -flushcache`, `killall -HUP
mDNSResponder`). **What goes back there with administrator rights is only what an elevated ThixCleaner changed there** (`HelperReceipts`):
every registry change at a place of a feature made with administrator rights – by the helper or by the app run as administrator – leaves a
receipt in `HKLM\SOFTWARE\ThixCleaner\Receipts` (only administrators write there), a value named by the SHA-256 of what decides its way back
(key, value name, data before and after, the key's snapshot, the keys the write made; not the name shown), kept 100 days (a backup lasts at
most 90). A process with administrator rights puts an item back below HKLM only with its receipt (`ElevationService.AllowsRestore`; the
receipt goes with the revert): a job or a journal a process of the user forged – a Run or RunOnce value for every user, an App Paths or
uninstall entry – has none and stays refused ("… dafür fehlt der Beleg"), so does an item of a run made before the receipts (its value is in
the backup's registry.reg). A feature's own way back (`RevertService.RegisterHandler`: a login item, a preference of macOS) never needs
administrator rights, so the helper never runs it. On Windows the helper turns on the
system's redirection guard and moves and deletes through handles whose final path it checked (`PhysicalFileSystem.VerifyEveryPath`): a
junction swapped in after the check leads nowhere. On macOS it works through descriptors (`MacVerifiedPaths`): the folder of every move,
delete, new folder and written file – and every folder it gives an owner – is opened from the root folder by folder with O_DIRECTORY |
O_NOFOLLOW (a link anywhere on the way is refused; /var, /tmp and /etc are spelled through /private as the system's own links lead), checked
(fstat: a folder; F_GETPATH: where its path says), and the call goes relative to it – renameatx_np (never over an entry that is there; across
volumes a copy with the bytes, extended attributes, access list, owner, permission bits and times of the original – never a set-id bit –, a
link made again, then unlinkat), unlinkat, mkdirat, fchown / fchmod of the folder opened itself. A file it writes (its
result, the partial items, an owner record) is a new file renamed over the name – a link or a second name of another file (a hard link) in its
place is replaced, never written into –, it appends (the protocol, its log in the user's data folder) only to a file with no other name. It
writes its items as they happen (`<job>.partial.json`), stops between operations when `<job>.cancel` appears (a cancel waits for it and merges
what it did) and always leaves a result. On macOS it gives back exactly the folders it made (fchown of each, opened as above; never recursive,
never a file: what root moved keeps its owner; the deepest first, so a folder handed back never lies on the way of one still to come). Items that need
administrator rights to go back are restored the same way (`RevertService.RevertElevatedAsync`); a folder put back in part as the user asks for
them too.

**Owners on macOS** (`MacOwnership`): for everything the helper moves, and for every item moved out of a folder of root (the user's process
removing from `/Applications`), the backup keeps a record next to the item – `items/<id>/<name>.owner.json` with owner, group and mode (lstat,
`IFileSystem.OwnerOf`) of the item and of the entries inside that differ from it (folders also by their mode; at most 10 000 – a record that
had to leave some out says so (`Incomplete`): an entry it does not name is then not known, never given the top's owner), taken before
anything moves; never in the database or the cloud. An entry whose owner cannot be read then (owned by nobody, or lstat and .NET disagree) is
recorded as unknown (`OwnedEntry.OwnerUnknown`), never as having the top's owner: a restore leaves it to the owner the restore gives (what the
user puts back is hers; a folder the helper makes stays root's and the item says so), and alone it never sends a revert to the helper.
A revert of the user never moves an item that – or something inside which – belonged to another user (or whose record is incomplete), nor one whose folder it may not write (`IFileSystem.CanWrite`): the item waits for the helper ("Administratorrechte nötig."; the
pages ask for the rights as for every such item), so an app of root never comes back as the user's. A backup without a record (made before, or
the record could not be written) of something in a folder of root is judged by the owners its files kept. The helper puts the item back and
gives exactly the folders of the item it made again the owner and mode of the record – the top's, or the entry's where one differed – with
fchown / fchmod of each folder opened from the root without following a link and checked (`IFileSystem.ChangeFolderOwner`), from the deepest
up (a folder only after every folder below it: one already handed over to the user, or opened to a group, never lies on the way of a later
call) – never recursive, never a set-user-id or set-group-id bit, never write for everybody, never a folder that was there already, never one
above the item; a folder whose owner the record does not know, or that is no real folder any more (a link on the way), stays as the helper
made it and the item's message says so; files and links
keep their owner and mode by the move (a rename) and are only checked (a copy across volumes that lost its owner is said in the item's message,
as a failing change of owner is). The record is data: it is read only as a regular file of root or of the backup's owner and at most 8 MB,
opened without following a link and without waiting (O_NOFOLLOW | O_NONBLOCK, then fstat of what was opened – a FIFO swapped in never blocks
the helper); one written for another item or place is not used. Windows records nothing. This has not run on a real Mac yet (CLAUDE.md › Open
points).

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
  `DiskCleanup`, `Tweak`), ProfileName, Trigger (`Manual`, `Schedule`, `Tray`, `CommandLine`, `HealthCheck`), StartedAt, FinishedAt, DeviceName,
  ItemCount, SkippedCount, FailedCount, RemovedBytes, BackedUpBytes (what lies in the backup now), BackupFolder (its name, local only:
  `ForCloud()` leaves it out), BackupExpiresAt, BackupState (`Backed`, `Partial`, `None`, `Expired`, `Deleted`, `Restored`,
  `PartlyRestored`), Outcome (`Running`, `Completed`, `CompletedWithErrors`, `Cancelled`), Summary (German), IsRemote (from another device:
  only the summary, no items, not revertible here; never sent back), `HasBackup`.
- `RunItem` (local only): RunId, Kind (`File`, `Folder`, `Files` = the matches of a rule below a folder, `RegistryValue`, `RegistryKey`,
  `StartupEntry`, `DatabaseRows`, `Command`, `Program`, `Preference`), CleanerId, Location (original path / registry path / entry), BackupPath
  (relative to the backup folder: `items/<id>/<name>`), Bytes, FileCount, Outcome (`Removed`, `Skipped`, `Failed`, `Restored`,
  `RestoreFailed`), Revertible, BackedUp, Message, Data (JSON: `RegistryItemData` – key, value name, value before / after, key before, the
  keys the write made (`CreatedKeys`), a name – or a feature's own, e.g. `PreferenceItemData` of a macOS tweak).
- Tweaks (Models/Tweak.cs): `TweakDefinition` with its `TweakChange`s (`RegistryChange`, `RegistryBitChange`, `PreferenceChange`),
  `TweakCondition`, `TweakPolicy`, `TweakCategory`, `TweakEffect`; `TweakState`, `ChangeSide`, `TweakEntry`, `TweakChangeState`, `TweakList`,
  `TweakQuery`; `TweakSide`, `TweakStep`, `TweakSkip`, `TweakPlan`, `TweakResult`, `TweakHistoryEntry`; `TweakSet` (synced `tweaks`: device,
  system, the applied ids) and `TweakOffer`; `PreferenceItemData`.
- Backup models: `BackupNeed`, `BackupPlan` (the pre-check), `RunStart`, `ItemOptions`, `RunProgress`, `RevertResult`, `PruneResult`,
  `BackupJournal`; the elevated helper: `ElevationJob`, `JobOperation`, `ElevationResult`, `OwnershipRecord` + `OwnedEntry` (macOS, a file
  in the backup next to the item – never a column, never synced); history: `RunQuery`, `RunPage`, `ItemQuery`,
  `ItemPage`, `HistoryTotals`.
- `AppSettings` (JSON settings store of the scaffolding): window, BackupMode, BackupRetentionDays (1–90), BackupMaxBytes (256 MB–2 TB),
  ConfirmBeforeCleaning, CloseBrowsers (`Skip` / `Ask`), DefaultProfileId (this device's profile of "Jetzt reinigen", null = "Standard"),
  SmartCleaning + SmartCleaningThresholdMegabytes (+ LastSmartCleaningCheck, remembered), update checks and full auto update, cloud
  settings, the tweak offers the person hid (`HiddenTweakOffers`, local). Autostart is the system's entry (AutostartService); an autostart always starts in the tray. On macOS the LaunchAgent starts the
  bundle only while it is there (else it removes itself), is written only for an installed bundle and repaired at the start after a move. The
  full auto update remembers the version it installs (`update-attempt`): when the old version comes back it does not try that version again
  for 12 hours (no loop of downloads and restarts; "Update installieren" always installs); a Mac bundle on a disk image or translocated never
  updates itself (`MacAppBundle.IsInstalledLocation`).

Store: SQLite `cleaner.db` with the relational rules of the Thix apps (PascalCase, `Id` 64 bit, `CreateDate`, `CreateUserId`, `UpdateDate`,
`UpdateUserId`, `UpdateState`, `SyncId` GUID, tombstones until the cloud has them). Tables: Profile, Exclusion, CookieKeep, Run, TweakSet (the
JSON shape of the scaffolding: SyncId, Name, Data, ClientUpdateDate, SyncState), RunItem (real columns; `RunId` → `Run.Id`; local only, goes with
its run). The app is not live yet: no migrations, schema version 1.

## Business layer (static classes, `ThixCleaner.Core.Business`)

- Foundation: `Machine`, `SafetyGuard`, `AccessPolicy` (machine policies: `LockConfiguration`, `DisableCloud`, `DisableUpdates`,
  `DisableRegistryCleaner`, `DisableUninstall`, `RequireBackup` – forces BackupMode `All` –, `DisableTweaks`), `AccessGuard` (every change asks it: policies,
  admin rights, BackupMode: `EffectiveBackupMode`, `Ensure…`, `Can…`), `BackupService` (`Plan(needs)`, `BeginRun(RunStart)` →
  `RunSession`: `RemoveFile`, `RemoveFolder`, `RemoveRuleMatches`, `RemoveRule(cleaner, rule)`, `BackUpBeforeChange` (a database before
  SQL changes it), `RemoveRegistryValue`, `RemoveRegistryKey`, `SetRegistryValue`, `RecordCommand`, `RunCommandAsync`, `Record`, `Skip`,
  `Update`, `Log`, `Complete`; `BeginRevert`, `SpaceForBackup`, `Prune`, `PruneWhenIdle`, `IsAnyRunActive` (a hint), `WorkEnded`, `DeleteBackup`, `TotalBytes`, `FolderOf`,
  `ReadJournal`, `CloseInterruptedRuns`), `RevertService`
  (`RevertRun`, `RevertItems`, `RevertElevatedAsync`, `CanRevert`, `FreeName`, `RegisterHandler(kind, …)` for a feature's own way back),
  `ElevationService` (`CreateJob(session, operations)`, `RunElevatedAsync(session, job)`, `ExecuteJobFile` = `--elevated-job`),
  `MacOwnership` (macOS: the owners of what goes into the backup and back – `NeedsHelper`, `Settle`),
  `FileRules` (`Roots(rule)`, `Matches(rule, root)`), `HistoryService` (`Runs(query)`, `Get`, `Items(run[, query])`, `Devices`, `Totals`,
  `LastRun`, `LastRevertibleRun`, `Protocol`, `BackupFolderOf`), `HistoryActions` (the protocol as lines with the errors marked,
  "Protokoll exportieren…" through `Machine.Files` and never into a protected tree, "Alle Sicherungen löschen"), `SettingsService`,
  `SyncService`, `CleanerSyncItems`, `AutostartService`, `InstallService`, `UpdateService`, `MacAppBundle`, `CommandLine`, `SampleData`.
- Cleaning: `CleanerCatalog` (`For(platform)`, `ById(id[, platform])`, `Find(id)`, `Defaults(platform)`, `Tree(platform)`: the
  definitions, data-driven, Windows + macOS + browsers + apps + developer + Thix apps, in CleanerCatalog.Definitions.cs),
  `ScanService` (analysis: per cleaner the items, count, bytes, blocked by a running process, needs admin; a file two cleaners find is
  counted once, for the deeper root), `CleanService` (clean a scan result through one `RunSession`; special actions recycle bin, browser
  cookies/history via SQLite on the database file (`BrowserData`), DNS, clipboard; all admin cleaners as one elevated job; `RunProfileAsync`),
  `HealthCheckService` (privacy, space; speed = the startup entries of `StartupService`, security = the outdated programs of the last search
  of `SoftwareUpdateService` – the health check never starts winget / brew / mas itself; "Nicht geprüft" until somebody searched),
  `ScheduleService` (next due run, missed runs, smart cleaning check), `CleanCommand` (`--clean [profile]`, `--health-check`).
- `RegistryScanService` + `RegistryFixService` (Windows; `ProgramPaths` decides whether a program is missing, `ShortcutTargets` reads a
  .lnk), `LeftoverService` (macOS app leftovers; `ForBundle` also gives the leftovers of an app's uninstall), `RunRevert` (the one way back of
  every page: as the user, the rest through the elevated helper – `AllAsync` directly, `RestOfAsync` after a question; `AsUserAsync` for the
  tray and the notification, the rest from Verlauf; every way ends with the follow-up a feature registers for its kind of run,
  `RegisterFollowUp` – the tweaks write this device's tweak set again).
- `StartupService`, `ProgramService`, `SoftwareUpdateService` (winget on Windows; Homebrew and `mas` on macOS when present) with the parsers
  `WingetOutput`, `BrewOutput` / `MasOutput`, `ScheduledTaskOutput`, `AppPackages` (Get-AppxPackage, AppxManifest.xml), `ShortcutFile`, `Plist`,
  `WindowsCommand`.
- `DiskAnalyzerService`, `DuplicateService`.
- `TweakCatalog` (+ .Windows, .Mac; `All`, `For(platform)`, `ForThisMachine`, `ById`, `FromCleanerId`, `CategoryName`, `IsElevatedPlace`,
  `AllowsElevated`, `AllowsElevatedRestore`), `TweakService` (+ .State, .Windows, .Mac, .Sync; `ListAsync`, `GetAsync`, `Query`, `PlanAsync`,
  `ApplyAsync`, `ResetAsync`, `RevertAsync` (+ the guard `RevertRefusal`), `HistoryOf`, `RestartAsync`, `SystemVersionAsync`, `Offers`,
  `HideOffer`, `PlanOfferAsync`), `MacDefaults` (the `defaults` tool: export – a domain that does not exist yet is empty –, typed write, delete,
  managed preferences – a file there that cannot be read counts as managed).
- `ProfileService`, `ExclusionService`, `CookieKeepService`.

Validation and permission checks live in the business layer; errors are `BusinessException(message, field)` – `RunBusyException` when another run
or revert holds the lock of runs and reverts.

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
Thix apps (the family twist): old logs (older than 14 days) and left-over update downloads of the installed Thix apps – two data-driven
cleaners ("Alte Protokolle" `Thix*/logs`, "Update-Reste" `Thix*/updates` older than a day) instead of one per app, so every installed Thix
app is found without code per app (ThixInstall's machine agent in ProgramData is not covered).

macOS, user: user caches (`~/Library/Caches`), logs (`~/Library/Logs`), crash reports (`DiagnosticReports`), Trash, old installers in
Downloads (`*.dmg`, `*.pkg` older than 30 days, not selected, Caution), recent items (Caution), clipboard (None); admin: DNS cache (None).

Details of the clean as built:

- The ids: `browser.<browser>.<cache|cookies|history|session>`, `win.system.*`, `mac.system.*`, `app.*`, `dev.*`, `thix.logs`,
  `thix.updates`; the tree's categories follow the enum `Category` (System, Browser, Programme, Entwickler, Datenschutz, Thix-Apps).
- A browser database with a non-empty `-wal` or `-journal` next to it is skipped ("noch geöffnet") instead of being merged: the browser was
  not closed cleanly, and this never risks a database (the revert refuses it the same way). Safari's cookies (`Cookies.binarycookies`, not
  SQLite) are not cleaned.
- The age of a file (`FileRule.MinAge`) is the newer of its write and creation time (a file unpacked a minute ago keeps an old write time). A
  rule removes only the empty folders it emptied itself, only when they are older than its age, and they go into the backup too.
- A cleaner that is not chosen keeps its places inside a chosen one's root (`ScanResult.Spared`): the user caches of macOS leave Chrome's cache,
  Homebrew or Spotify alone when those are not ticked – before the analysis as after it.
- The recent lists never take Explorer's Quick Access (`f01b4d95cf55d32a.automaticDestinations-ms`, `FileRule.ExcludePattern`) nor the
  Finder's sidebar (FavoriteItems, FavoriteVolumes, FavoriteServers, ProjectsItems, iCloudItems): on macOS only the `Recent*` lists and
  `ApplicationRecentDocuments`.
- The recycle bin of Windows is `$Recycle.Bin` on every fixed drive – on a real computer only this user's SID folder.
- Scheduled runs never prompt: administrator cleaners are skipped without the rights; a profile without "Quiet" additionally opens its
  result in the window.

## Registry (Windows) and app leftovers (macOS)

Registry issue types (each with a risk and the reason it is an issue): missing shared DLLs (HKLM, admin), invalid application paths
(`App Paths`), obsolete uninstall entries (program folder gone), invalid startup entries (Run values pointing to a missing program),
MUI cache entries of missing programs, unused file extensions (no handler, Caution), broken shortcuts in Start menu / desktop (file items).
Fixing writes the backup first (snapshot + `registry.reg`).

Careful by rule – in doubt nothing is a problem:

- **"Missing" is certain or nothing** (`ProgramPaths`): only `X:\…` on a fixed drive of the machine, outside the Windows folder, not a host
  program (rundll32, msiexec, regsvr32, cmd, powershell …), not behind a link, and the nearest existing folder above it can be read. RunOnce
  is not scanned (its entries are transient).
- **Unused file extensions:** only the user's own (`HKCU\Software\Classes\.ext`), never `HKLM\SOFTWARE\Classes`; an extension stays when the
  machine knows it (HKLM), the person chose or used a program for it (FileExts UserChoice / OpenWithList / OpenWithProgids), or it has any
  value besides an empty default (content type, perceived type), a verb, ShellNew or any key besides an OpenWithProgids naming only gone
  handlers.
- **Broken shortcuts:** the user's Start menu (recursive), the Start menu of all users (recursive, administrator rights) and the user's
  desktop (top only); the public desktop is not read.
- **Obsolete uninstall entries:** only when the uninstaller, its folder, the install location (when given) and the DisplayIcon (when given)
  are all certainly gone; entries of Windows Installer (msiexec), system components, updates (ParentKeyName / ReleaseType) and nameless ones
  are never touched; removing one also obeys the policy `DisableUninstall`.
- **Recheck:** every chosen problem is read again right before the fix; what is no problem any more (or does not lie where problems of its
  kind lie) is skipped "Kein Problem mehr – übersprungen.". The policy `DisableRegistryCleaner` refuses the whole fix.
- The page chooses the safe problems after a scan; the "Vorsicht" ones (shared DLLs, extensions) are not chosen.

App leftovers (macOS): folders and files named after a bundle id (`com.vendor.app`) in `~/Library/Application Support`, `Caches`,
`Preferences` (`*.plist`), `Containers`, `Saved Application State`, `HTTPStorages`, `WebKit`, `Logs`, `LaunchAgents` whose app is not
installed (`/Applications`, `~/Applications`, Spotlight `mdfind kMDItemCFBundleIdentifier == 'id'c`; Spotlight must find the Finder first,
else – indexing off or still running – nothing is reported). Never `com.apple.*`. Caution; backed up. The uninstall of an app takes its
leftovers (`LeftoverService.ForUninstall`) without those of another installed edition whose id begins with its own (Chrome Canary of
Chrome) and none at all while another copy with the same id is installed.
Besides the installed apps' own ids, a helper of an installed app (`com.x.App.*`), any app of the same vendor (the first two parts of the
bundle id) and an app whose name is the last part count as installed; the system's LaunchAgents / LaunchDaemons count as installed
helpers; when Spotlight is missing or fails, nothing is reported. A helper's files (`com.x.App.helper.plist`) join their app's group. The
page chooses every place by default (all goes into the backup); its action is "Ausgewählte entfernen".

## Startup, programs, software updates

- Startup (Autostart): Windows `HKCU`/`HKLM` `Run` and `RunOnce` (+ `WOW6432Node`), the startup folders (user, all users), scheduled tasks
  that start at log-on (read only), the startup tasks of packaged apps (MSIX / Microsoft Store). Disable = the `StartupApproved` value like
  Task Manager (revertible; a packaged app: its value `State`); delete = value / shortcut into the backup (never a packaged app's task). macOS `~/Library/LaunchAgents` (disable = plist moved into the backup + `launchctl bootout`), `/Library/LaunchAgents` and
  `LaunchDaemons` (read only, admin), login items (System Events via `osascript`; removal and re-adding – Apple events: the app's Info.plist
  carries `NSAppleEventsUsageDescription`, without it macOS refuses them (-1743) without asking; a refusal names the Automation switch).
- Programs: Windows uninstall entries (HKLM/HKCU + WOW6432Node: name, publisher, version, install date, size, uninstall command), action
  "Deinstallieren" (the vendor's uninstaller, `None`), "Eintrag entfernen" for an orphaned entry (registry, revertible). macOS apps in
  `/Applications` and `~/Applications` (Info.plist: name, version, bundle id, size): "Deinstallieren" moves the bundle and its leftovers into
  the backup (revertible).
- Software updates: `winget upgrade` (Windows), `brew outdated --json=v2` and `mas outdated` (macOS, when installed); update one or all
  ("Aktualisieren", `None`); "Nicht verfügbar" when the tool is missing.

Details as built:

- Startup: scheduled tasks below `\Microsoft\Windows\` (tasks of Windows itself) are left out, only tasks with a log-on trigger are listed
  (read only; schtasks' output in the console's code page, its localized "N/A" is no value). ThixCleaner's own autostart (the Run value
  "ThixCleaner", the LaunchAgent `info.schmoldt.thixcleaner`) is listed read only – it is switched in the settings (`launchctl bootout` would
  end the running ThixCleaner; a "switched off" of Task Manager counts as off there and is cleared when it is switched on). The impact is an estimate (Task Manager measures it): missing program → none; known heavy names (Teams, Discord, Steam,
  OneDrive, Spotify …) high; small helpers (SecurityHealth, Realtek, the Thix apps …) low; else by the size of the program (≥ 50 MB high,
  ≥ 5 MB medium). The publisher: Windows – the publisher of the uninstall entry whose folder holds the program, "Microsoft Corporation" for
  the Windows folder and Microsoft paths, else (only on this computer) the company of the file's version information; macOS – the vendor
  part of the bundle id / label ("com.spotify.webhelper" → "Spotify").
- Startup of packaged apps (`StartupService.Packaged.cs`, source "App-Paket", its own filter "App-Pakete"): the packages of the person from
  `powershell -EncodedCommand` Get-AppxPackage (`AppPackages.ListScript`: JSON, every non-ASCII character escaped, frameworks left out), the
  `<StartupTask TaskId Enabled DisplayName>` of each `AppxManifest.xml` (any namespace, inside an Extension of the category
  `windows.startupTask`; the program is the Extension's or else the Application's Executable), the name (the task's, else its app's, else
  the package's; a `ms-resource:` name is looked up in the package – only on this computer, SHLoadIndirectString), the publisher
  (PublisherDisplayName, else the common name of the package's publisher). The state is the DWORD `State` in
  `HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\<package family>\<task id>`:
  0 off, 1 off by the person, 2 on, 3 off by a policy, 4 on by a policy (`PackagedTaskState`); no value (or another) = the manifest's
  Enabled. "Aktivieren" / "Deaktivieren" write only that value – 2 / 1 like Task Manager – through `RunSession.SetRegistryValue` (journaled,
  the value before or none comes back; a value `State` that is there but cannot be read is left alone); Verlauf names the item by the task
  (`RegistryItemData.Name`: every such value is called "State"); a policy's state is read only with its reason; such a task is never deleted
  (it belongs to its app and goes with it), and "Im Ordner zeigen" stays off (Explorer does not open WindowsApps for the person). A change
  reads the packages again: a page can only name a task, never a key. A task whose state key cannot be read is a note, the rest of the list
  stays. A listing that is no JSON at all (PowerShell in the Constrained Language Mode an administrator can enforce answers with an error) is the
  note "App-Pakete konnten nicht gelesen werden …" (`StartupService.PackagesUnreadableNote`) – unknown, never an empty list without a word.
  Get-AppxPackage and schtasks run at the same time. `UserEnabledStartupOnce`, the value beside `State`, is deliberately never written (decided
  by evidence, 12/2026): Windows makes it itself, 0, for every task (seen read-only on a real Windows 11: also beside an enabled `State` 2 of
  the new Teams), only the Settings app is reported to set it when the person enables a task, nothing shows Task Manager doing so (whose `State`
  2 / 1 ThixCleaner writes), and its meaning is undocumented – one report has a 0 keep the new Teams from starting; a value of unknown effect is
  not written.
- Programs: the Windows uninstall runs through PowerShell `Start-Process -Wait` (`powershell -NoProfile -NonInteractive -EncodedCommand …`)
  instead of starting the uninstaller directly: like Windows' own "Apps" page it uses the shell, so an uninstaller that needs administrator
  rights asks for them itself and shows its window, and the run waits for it; it is recorded as a `Program` item (`None`); exit codes
  3010 / 1641 count as done ("Neustart"), 1223 as declined. "Eintrag entfernen" only for orphaned entries (neither the folder nor the
  uninstaller exists). A macOS app in `/Applications` is removed through the elevated helper (its files may belong to root; a half-moved
  bundle would break the app), apps in `~/Applications` as the user; its leftovers (`LeftoverService.ForBundle`) go only when the bundle is
  gone. Protected: ThixCleaner itself, the apps of macOS (`com.apple.*` except Apple's App Store apps such as Xcode, Pages …), entries with
  `NoRemove=1`.
- The policy `DisableUpdates` is about ThixCleaner's own updates and does not block software updates; `DisableUninstall` blocks uninstalling
  and removing entries in the business layer.
- `software-updates.json` in the data folder keeps the last search (written through `Machine.Files`): the page shows it when it opens, the
  health check reads it.

## Disk analyzer and duplicates

- Disk analyzer (Speicher): a drive or folder; categories by extension (Bilder, Musik, Videos, Dokumente, Archive, Installationsdateien,
  Programme, Sonstige), the biggest folders and files; actions "Im Ordner zeigen" and "Entfernen" (through `RunSession`, revertible).
- Duplicates: folders, criteria (name, size, date, content = SHA-256 after size match), minimum size, skip hidden/system; groups; select
  "alle außer der neuesten / ältesten"; remove (revertible).

Details as built:

- **System files** (attribute System: `pagefile.sys`, `hiberfil.sys`, "System Volume Information", macOS `sleepimage`) are never removed by
  the disk analyzer, on top of SafetyGuard (which allows files directly below a chosen drive); `DiskEntry.Protection` says why. The scanned
  drive or folder itself is never removed (it is the allowed area of SafetyGuard).
- Speicher and Duplikate do **not** start the elevated helper to remove: what needs administrator rights (e.g. `C:\Windows\MEMORY.DMP` when the
  Windows folder is analyzed) becomes a skipped item "Administratorrechte nötig." – the cleaners of "Reinigung" are the place for those. Their
  "Rückgängig machen" puts back as the user, and what needs administrator rights to go back (an item of root, or in a folder the user may not
  write, on macOS) after the question of Verlauf ("Administratorrechte nötig", `Confirmation.AdminRevert`) through the elevated helper – the one
  way back of Verlauf (`RunRevert.RestOfAsync`); declined, it stays in the backup ("nicht – siehe Verlauf").
- A scan of "/" on macOS leaves out the roots of the other drives below it (everything in `/Volumes/…`, network shares and disk images
  included) and `/System/Volumes` (the data volume shows the same files as `/Users` through firmlinks and would count twice); the result
  names them.
- macOS packages (`MacPackages`: `.app`, `.photoslibrary`, `.sparsebundle`, Pages documents …) are one thing: the duplicate finder never enters
  one, and nothing is removed out of one (half a Photos library is a broken one) – a package goes whole or not at all. A search refuses the same
  folder under two names, and a file is never removed as "a copy" of itself (where both really are must differ).
- Duplicates compare the content in two steps after the size match – the SHA-256 of the first 64 KB, then of the whole file (streamed) only
  where the first block matched. A search refuses folders that lie inside each other ("ein Ordner genügt") and the date as the only
  criterion; empty files are always left out; folders in a protected tree are not entered. Before a file is removed it must be unchanged
  since the search and another copy of its group must still be there, unchanged and not chosen – a whole group is never chosen.

## Tweaks

A **tweak** is a named, catalogued setting of the system made of one or more changes (`TweakDefinition`, `TweakCatalog`): on Windows a
registry value or a key the tweak makes (`RegistryChange`, `RegistryBitChange` for one bit of a number such as the sticky keys' flags), on macOS
a key of the person's preferences (`PreferenceChange`, written with `defaults`). Every change knows its applied data and the system's standard
(absent, a value, other values the system writes itself and treats as standard – Windows' 2 of "Personalisierte Angebote" while diagnostic
data is "required" only, the Desktop chosen in the Screenshot app –, "any value" for a value the tweak only removes) and other data that count
as applied too, never written (`AlsoApplied`: Microsoft's documented "Nie" of the feedback frequency keeps PeriodInNanoSeconds at 0, the
Settings app removes it). Ids are stable (`win.explorer.file-extensions`, `mac.finder.show-path-bar`); the items of a run carry `tweak.<id>`.

- **The catalog** holds exactly the vetted tweaks (TweakCatalog.Windows.cs: 30, TweakCatalog.Mac.cs: 23) with German names, descriptions and
  notes, the version they need (`MinVersion`, `BeforeVersion`; Windows 10.0.&lt;build&gt;.&lt;UBR&gt; – Windows 11 is build 22000 and newer,
  never `ProductName`; macOS from `sw_vers`, 16.x counts as 26; `VerifiedThrough`: how far a source reaches – macOS 27 only where Apple's
  guide for 27 documents the same switch, macOS 15 for keys only the community documents; a newer macOS shows "nicht geprüft" and is never
  recommended), what else must exist (`TweakCondition`: a class Windows registers, a folder of the person such as iCloud Drive or Pictures;
  per change too: the CPSS mirrors are written only where their key already is, the second class of the classic context menu only where
  Windows registers it), the policies that manage it (read only) and whether the effect is uncertain ("Wirkung nicht garantiert": the
  community-only classic context menu and startup delay, the language list – Microsoft documents the switch, not which programs honour it –,
  and the private keys of macOS). A text says only what its source says: the Siri tweak's standard is "nicht gesetzt" (Apple shares
  recordings only after consent; 1 – consent given – is the person's own value), the language list is not recommended (today's browsers send a
  language list of their own). Its edge is `SafetyGuard`, unchanged:
  no tweak writes a Policies key, HKLM\SYSTEM, Winlogon, HKU or HKCR – so "Websuche im Startmenü aus" (HKCU\Software\Policies, written
  through HKU), "Nur erforderliche Diagnosedaten" and "Aktivitätsverlauf nicht speichern" (HKLM\SOFTWARE\Policies) are not in the catalog
  although they were vetted. Nothing lowers security (Defender, SmartScreen, UAC, firewall, updates, Gatekeeper, quarantine, SIP), nothing
  UCPD protects (TaskbarDa, the Search and SearchSettings keys, the feeds), no service, no keys of sandboxed apps or /Library/Preferences.
  `TweakTests` holds these rules on the catalog.
- **States** (`TweakService.ListAsync`, `TweakEntry`), in this precedence: *Nicht verfügbar* (another system, the version unknown or out of
  range, a missing class or folder, no change applies) → *Von der Organisation verwaltet* (a value of one of the tweak's policies, or on
  macOS a key in the managed preferences of the device or the user – a policy or managed preferences that cannot be read count as set) →
  *Unbekannt* (a value of its own, "Eigener Wert bei „MenuShowDelay“: \"0\"", or one that cannot be read or has another type – a REG_BINARY
  where the catalog knows a DWORD, flags that are no number, an array of macOS: "„HideFileExt“ hat einen anderen Typ (REG_BINARY) –
  ThixCleaner ändert diesen Wert nicht.", never written, neither way) → *Geändert* / *Standard* / *Teilweise*. A domain of macOS that does not exist yet is empty ("not set"), whether `defaults export`
  answers with an empty plist or with "Domain … does not exist"; any other refusal leaves its keys unknown.
  Managed and unavailable tweaks can be neither applied nor set back; the page hides the unavailable ones and counts them.
  `TweakService.Query` filters (Alle | Geändert | Standard | Empfohlen), searches (name, description, area, value names) and sorts (area,
  name, state).
- **Applying and "Auf Standard zurücksetzen"** (`PlanAsync` → the confirmation → `ApplyAsync(plan)`): the plan lists exactly the changes not
  at their target yet ("HKCU\…\Advanced › HideFileExt: 1 → 0"), the tweaks left out with their reason, the restarts, the backup's pre-check
  and whether Windows asks for administrator rights. The run reads every tweak again (the page names ids, never keys) and makes only the
  confirmed changes that are still to do: ONE run of kind `Tweak`, one item per change, summary "„Dateiendungen anzeigen“ angewendet" /
  "3 Tweaks auf Standard zurückgesetzt" / "„Werbe-ID ausschalten“ teilweise angewendet · 1 Wert übersprungen" (tweaks counted as tweaks, a
  tweak with only some values changed "teilweise", what was skipped or failed counted as values; never a path). Windows writes only through
  `RunSession.SetRegistryValue` / `RemoveRegistryValue` / `RemoveRegistryKey` (with its snapshot); HKLM goes as one job of the elevated
  helper. A write Windows refuses below HKCU stays a skipped item "Windows lässt diesen Wert nicht von Programmen ändern" and is never
  escalated. macOS reads the key right before (type and value, or not set), writes it typed (`-bool`, `-int`, `-float`, `-string`) or deletes
  it, reads it back (a second time when that fails) and records an item of kind `Preference` with both values (`PreferenceItemData`; the same
  precedent as the login items: no plist file is copied, cfprefsd caches them). A write `defaults` took but macOS does not confirm is recorded
  with the value written ("nicht bestätigt"), a key macOS keeps at another value with that value – both revertible, as the way back never
  writes over anything else. The backup of a preference (its value before in the journal) is decided as a registry value's is
  (`RunSession.DecideBackup`: the mode, the limit and the drive of the backup, "Ohne Sicherung fortfahren", RequireBackup) – what the
  confirmation said is what the run does on both systems. An item without a backup names the real reason – "ohne Sicherung (Einstellung
  „Nichts sichern“)" or "(auf „Windows (C:)“ war kein Platz mehr für die Sicherung)" (`RunSession.WithoutBackupReason`) – and the other way that
  stays possible: "„Auf Standard zurücksetzen“ bleibt möglich" after applying, "„Anwenden“ bleibt möglich" after setting back. The items carry
  the tweak's name (`RegistryItemData.Name`) and no bytes ("Bereinigt" counts nothing of a tweak). A BusinessException of `BeginRun`
  (`RunBusyException`: another run or revert of any ThixCleaner process holds the lock of runs and reverts; RequireBackup) goes to the page
  unchanged and leaves no run. Once the run has begun nothing fails outside the guard that completes it: a cancellation completes it as
  "Abgebrochen" with what it changed, any other error through `BackupService.Abort` – never a run left active with its lock (the elevated job
  of HKLM runs inside the run, under its lock); either way this device's tweak set is written for what it changed. A tweak is never applied by
  the health check, "Alles bereinigen", a schedule or the command line.
- **The way back** is the one of every page (`RunRevert`): the result card's "Rückgängig machen" (`TweakService.RevertAsync` =
  `RunRevert.AllAsync`), Verlauf (`RestOfAsync` after its question), the tray's "Letzten Lauf rückgängig machen" (`AsUserAsync`) – each ends
  with the tweaks' follow-up (`RunRevert.RegisterFollowUp`): this device's tweak set is written again. A registry value or key goes back only
  while it is what the run left; a value written since is never overwritten ("Seit der Änderung verändert", final). Keys a write made because they were missing
  (`RegistryItemData.CreatedKeys`, from the topmost down) are deleted again, the deepest first, while they hold nothing – every value of a
  tweak in such a key carries them, so the last one that goes back removes them, whatever the order (the classic context menu comes back to
  Windows' own). macOS: the preference handler (`RevertService.RegisterHandler(RunItemKind.Preference, …)`) writes the value before in its
  exact type or deletes the key – only while the key is still what the run left, else final; the elevated helper never runs it (a preference
  never needs administrator rights). Under BackupMode None the items are not revertible (the confirmation says "Endgültig – „Auf Standard
  zurücksetzen“ bleibt möglich", for a run of "Standard" "„Anwenden“ bleibt möglich"); RequireBackup forces the backup. A write
  Windows refuses below HKCU on the way back (a value it protects since) is "Windows lässt diesen Wert nicht von Programmen ändern" and never
  asks for administrator rights (the helper never writes HKCU). A revert cannot restart Explorer or Finder: the item's message says when the
  change shows.
- **Restarts** (`RestartAsync`): only on the person's click – Windows `taskkill /f /fi "SESSION eq <this session>" /im explorer.exe` (only the
  Explorer of this session; Windows starts the shell again; when no Explorer of this session runs within 5 s – another user's never counts –,
  `cmd /c start "" explorer.exe`), macOS `/usr/bin/killall Finder | Dock | SystemUIServer`. Fixed commands, never elevated, no run: while
  ThixCleaner itself runs with administrator rights it refuses (taskkill and killall would reach every session, and a shell it started would
  be elevated). Signing out or restarting the computer is never done by ThixCleaner.
- **The elevated helper** takes a tweak's HKLM change only when it is exactly the catalog's: `TweakCatalog.IsElevatedPlace` (the HKLM keys of
  the catalog's changes and the trees of their keys to remove) extends `ElevationService.IsJobRegistryKey`, `TweakCatalog.AllowsElevated`
  checks the cleaner id, key, value name and data of each operation, and `TweakCatalog.AllowsElevatedRestore` each item it puts back there
  (the change's key and value name with the catalog's data before – absent only where absent is allowed –, or exactly its key to remove
  holding nothing but that change's value) – from the compiled catalog, never from the job. The vetted catalog has no HKLM change today, so
  the list is empty; the tests run it with a catalog of their own.
- **Policy** `DisableTweaks`: the page only shows; applying, "Standard" and "Übernehmen" are refused in the business layer. A revert from
  Verlauf of a run that applied tweaks stays possible (it puts back the system's values); a run that set tweaks to their standard does not go
  back (`TweakService.RevertRefusal`, registered with `RevertService.RegisterGuard`: it would apply them again). A policy file of macOS that
  cannot be read sets DisableTweaks too (`AccessPolicy.LockedWhenUnreadable`).
- **Sync** (collection `tweaks`, `TweakSet`): one row per device with the ids of the applied tweaks – never a key, a value or a path; its id
  comes from the system and the id of the machine (`TweakService.ThisDeviceSetId`: Windows' MachineGuid, the IOPlatformUUID of a Mac – only
  their hash leaves the device; a reinstall and a renamed computer keep it, the row takes the new name), from the computer's name where that
  cannot be read. The row an older version wrote under the name goes with its tombstone and is never an offer – to this device or another.
  The row is written after a run of tweaks – also one cancelled or ended by an error, for what it changed – and after every revert of one
  (Verlauf, the page, the tray – a failure to write it is logged, never thrown: the run or revert is done) and kept up to date once it exists;
  the cloud never changes it (`CleanerSyncItems`, the rule of the own runs). The rows of
  other devices of the same system are offers (`Offers`: what is available here, not managed and not applied yet; ids this version does not
  know are counted); "Übernehmen…" plans them from this machine's catalog (`PlanOfferAsync`) and goes through the normal confirmation – the
  sync never applies anything. "Ausblenden" hides an offer until that device changes its set (`AppSettings.HiddenTweakOffers`, local).
- **No** health check finding, no `--tweaks` on the command line, no schedule: tweaks are preferences, not defects, and every one needs its
  confirmation.
- **The page** (`TweaksPage`, section "Tweaks" after "Autostart" on both systems, icon `sliders`): only the tweaks of the machine's system (the
  ones it does not have are hidden and counted on the tile "System": "Windows 11 24H2 · Build 26100.4349 · 1 nicht verfügbar", the reasons in
  its tool tip). The intro promises the backup only "wie unter „Reinigung & Sicherung“ eingestellt". Above: a notice for DisableTweaks,
  "Nichts sichern" and the notes of the reading (a version that cannot be read); the tiles System | Geändert ("2 ganz, 1 teilweise, 1 eigener
  Wert") | Empfohlen offen | Verwaltet (hidden at 0; the four in one row from about 1000 px on); the offer card of another device
  ("„ANNA-LAPTOP“ hat 2 Tweaks angewendet, die hier fehlen: „A“, „B“ und 2 weitere" with "Übernehmen …" and "Ausblenden"; never under
  DisableTweaks). The table keeps at least 220 px: in a window too short for that the page scrolls (`FitOrScroll`), in a normal one nothing
  but the table does. The toolbar:
  search "Tweaks durchsuchen", filter Alle | Geändert | Standard | Empfohlen, area, order Nach Bereich | Nach Name | Nach Status (`Query`); by area
  the table is grouped (a heading per area with its icon and "8 Tweaks · 2 geändert"), the other orders are flat. A row: its check box (only
  where it can be applied or set back – never a managed one; under DisableTweaks none, and their column takes no room –
  `DataTable.SetColumnHidden`), the name with the badges right after it (chips with
  their words: "Empfohlen", "Vorsicht", "Wirkung nicht garantiert", "Nicht geprüft"; where the line is too short for both, the badges go under
  the name – a name is never cut to nothing, a badge never loses its word) and the description under it, the hints (quiet marks:
  "nach Explorer-Neustart" / "nach dem Abmelden" …, "Admin" only for a change below HKLM; in a table narrower than 820 px – the smallest
  window – the column "Hinweise" is left out and its marks stand with the badges, `TweaksPage.CompactWidth`), the state as a word with its dot (Standard,
  Geändert, Teilweise, Eigener Wert / Unbekannt, Verwaltet; the reason is the tool tip). Below, left-aligned, positive to negative: Anwenden,
  Empfohlene auswählen, Auswahl aufheben (while something is chosen), Details, Neu einlesen, &lt;gap&gt; Auf Standard zurücksetzen – the
  changing ones hidden under DisableTweaks. Pagination below when there are more than 50 tweaks.
  The confirmation (`TweakConfirmSheet`, a sheet over the page, never wider than it – at most 660 px –, Esc cancels): "3 Tweaks anwenden?",
  "4 Änderungen in der Registry – genau diese:", per tweak each key once ("HKCU\…\Explorer\Advanced", muted, the whole key in the tool tip)
  with its values under it – the value name whole (it tells the values of one key apart; a very long one wraps, it is never cut) and
  "1 → 0" (the scroll bar of a long list stands beside the values) –, then the notes – the backup ("Jeder Wert davor kommt als Schnappschuss
  und in registry.reg in die Sicherung – bis 7.12. …"; "Endgültig" under "Nichts sichern" with the other way that stays possible; over the
  limit or a full drive of the backup "Ohne Sicherung fortfahren" where
  RequireBackup allows it), the prompt for administrator rights only where a change needs it, each effect with the tweaks it is about
  ("„Dateiendungen anzeigen“ zeigt sich nach einem Neustart des Explorers – „Explorer neu starten“ erledigt das, nur auf Klick. Offene
  Explorer-Fenster schließen sich dabei, laufende Kopiervorgänge im Explorer brechen ab."; signing out never by ThixCleaner), "Vorsicht" of a
  careful tweak, what is left out and why. Between the question and the buttons, the list and the notes scroll when the window is short: the
  list of the exact values keeps its height. The run shows its result as a card (the summary, the backup until when, every tweak with when it
  shows – one changed only in part with "alert" and "Nur teilweise geändert" –, what was skipped or failed, and what still has to happen: each
  effect's note with its tweaks and, for a restart, its button "Explorer / Finder / Dock / Menüleiste neu starten" right under it – a click
  each, never automatic; once done, the note says "Neu gestartet – die Änderungen sind jetzt zu sehen."); below it Zur Liste, Im Verlauf
  ansehen, Rückgängig machen (`RevertAsync`). An error of the business layer (BeginRun refusing – another run or revert holding the lock,
  RequireBackup –, DisableTweaks set meanwhile) stands in the message – `RunBusyException` as a note (warning), the rest as an error – and
  nothing changes; the choice stays to try again. The result card's "Rückgängig machen" waits the same way: the note, the result stays.
  The detail (`TweakDetailView`): icon of the area, name, state and badges, "Datenschutz · Wirkt sofort."; tabs Übersicht (the description and
  what to know – "Vorsicht" / "Gut zu wissen", an uncertain effect, a newer macOS – and the facts Zustand (a reason that says the state stands
  alone: "Von der Organisation verwaltet – …", "Eigener Wert bei …"), Bereich, Wirkt, Empfohlen, Risiko, Rechte, Gibt es ab, Richtlinie,
  Rückgängig (only where ThixCleaner may change the tweak), Kennung, each only where it applies; the policy DisableTweaks as a warning, as on
  the list) | Änderungen (every value with its place, now, applied, the standard with every value the system treats as standard – "nicht
  gesetzt oder 1" – and its side; each value whole in its tool tip) | Verlauf (`HistoryOf`: the runs that changed it, a double click or "Im
  Verlauf ansehen" opens one). Buttons in one line: Anwenden, Im Verlauf ansehen (tab Verlauf), Zurück, &lt;gap&gt; Auf Standard zurücksetzen
  – each only where it applies. A tweak's name in a sentence stands in „…“, its own quotes nested as ‚…‘ (`GermanText.Quoted`: „Bildschirmfotos
  im Ordner ‚Bilder‘ sichern“). In Verlauf a run of tweaks is "Tweaks" with the icon `sliders` (its tile "Geändert" too – no broom of a
  clean), its items are named by their tweak with their
  key and value name ("Werbe-ID … / HKCU\…\CurrentVersion\AdvertisingInfo › Enabled"; a macOS setting "Im aktuellen Ordner suchen" in
  "com.apple.finder › FXDefaultSearchScope") and are "Geändert"; its question and explanation name no size and no file "daneben" for runs of
  values only, say that a value written since stays, and when exactly this run's tweaks show their old values ("Seinen alten Wert zeigt
  „Dateiendungen anzeigen“ erst nach einem Neustart des Explorers – neu gestartet wird dabei nichts.").
  Pictures: `main-tweaks`, `main-tweak`, `main-tweak-changes`, `main-tweaks-confirm`, `main-tweaks-done` (drawn from the plan of three tweaks –
  nothing is changed, no run recorded), `main-tweaks-mac`, `main-tweak-mac`, `main-tweaks-confirm-mac`, each on the demo of its system.

## Profiles, exclusions, cookies, schedule

- Profiles (Reinigungsprofile): which cleaners, own folders, exclusions, schedule. The default profile "Standard" is the cleaner defaults.
- Global exclusions and the cookie keep list.
- Schedule: the tray process runs a due profile (also missed ones after start-up, at most once), "Quiet" shows only a notification. A run
  that fails before it starts (a broken data folder) is told once ("Geplante Reinigung nicht gelaufen") and tried again at the next due
  moment, not every minute; the other due profiles still run. While another run or a revert is in progress – in the window, the tray or another
  ThixCleaner process, "--clean" of a task (`BackupService.IsAnyRunActive` before the analysis; `RunBusyException` of the lock when one began
  during it – no failure, nothing told) – a due profile waits for the next minute (one quiet line in the log); nothing is lost: it stays due, and
  "Bei der Anmeldung" stays pending for the profiles that have not run.
  Schedules belong to the profiles: Einstellungen › Zeitplan has none of its own – it holds this device's profile (`DefaultProfileId`), the
  smart cleaning with its threshold and the list of the profiles that run by themselves with a button to "Profile".
- Smart cleaning: at most daily, a quick scan of the default profile; above the threshold a notification "1,2 GB können bereinigt werden".
- Command line: `--clean [profile]` (headless run, exit code 0 / 1 errors / 2 arguments or profile / 3 cancelled / 4 busy – another run or
  revert of ThixCleaner is in progress, nothing was cleaned, `CleanCommand.BusyExitCode`), `--health-check`,
  `--elevated-job <file>`. The command line has its own crash handling (`CleanCommand.InstallCrashHandling`, `ReportCrash`): an unexpected
  error – on any thread – goes to stderr and with its stack into `logs/command-line-yyyyMMdd.log` of the data folder (a run that was
  cleaning ends "mit Fehlern" with the error in its protocol), exit code 1; it never becomes a problem report of the window.
- Deleting backups ("Sicherung löschen" of a run, "Alle Sicherungen löschen", "Sicherungen freigeben" of the overview) stays possible under
  LockConfiguration and RequireBackup: deleting a backup is no configuration and removes nothing of the computer.

## ThixCloud (MatCloud)

General sync of MatCloud, app id `clean`, collections `profiles`, `exclusions`, `cookies`, `runs` (summaries of every device:
date, kind, profile, counts, bytes, device; never a path), `tweaks` (per device the ids of the applied tweaks; never a key, value or path;
offered to other devices of the same system, never applied by the sync – see Tweaks). Last writer wins by `UpdatedAt`; deletes leave tombstones. The settings page
shows the sign-in (browser), the state and what is synced. History shows runs of other devices (filter "Gerät").

## UI (MatDesktop, rules DESK, TRAY, SETUP of MatDesign)

Navigation (MatNav), in this order, Ctrl/Cmd+1…9 for the first nine, +0 for the tenth (Verlauf) – Profile, the eleventh, has no key –, +, for
Einstellungen (MatNav's settings slot):

1. **Übersicht** – Zustandsprüfung: one button "Zustand prüfen", then tiles Datenschutz, Speicherplatz, Geschwindigkeit, Sicherheit with
   what was found, "Alles bereinigen" (the default profile's safe part) and links into the pages; "Letzter Lauf", backups (size,
   "freigeben"). The hero promises only what the plan of "Alles bereinigen" keeps (the backup mode, re-creatable caches; under "Nichts
   sichern" an "Endgültig" line) – with the confirmation switched off it is the only text before the clean; the result says what lies in the
   backup by the run's state ("Alles liegt …" only when all of it does) and its "Rückgängig machen" goes through the helper where needed.
   Geschwindigkeit counts the programs that start with the computer (worth a look when a heavy one starts or a program is gone), Sicherheit
   the outdated programs of the last search on "Software-Updates" ("Nicht geprüft" until there was one).
2. **Reinigung** – the cleaner tree (category › group › cleaner, check boxes, risk and revert badges), profile chooser, "Analysieren",
   result table (toolbar: search, filter category, sort size/name; pagination), "Reinigen" with the confirmation (sizes, backup, Endgültig).
   The revert badge: "Teilweise" and "Endgültig" are words (chips); "Rückgängig möglich" – the usual case – is a quiet mark (an icon) with
   its words in the tool tip and for screen readers, explained by a legend at the top of the tree (with the words on every row the rows did
   not fit). The confirmation is a sheet over the page (`CleanConfirmSheet`: the same look, Esc cancels); the tray's "Jetzt reinigen" uses
   the general `ConfirmDialog`.
3. **Registry** (Windows only) / **App-Reste** (macOS only) – scan, issue table with toolbar, select, "Ausgewählte beheben" (App-Reste:
   "Ausgewählte entfernen"), a confirmation card (count, backup, administrator prompt), the result with "Erneut suchen", "Im Verlauf
   ansehen", "Rückgängig machen" – the order of every result (next step, Im Verlauf ansehen, Rückgängig machen; `ReviewSteps.HistoryButton`,
   `UndoButton`, `WithoutBackupButton`).
4. **Autostart** – list with toolbar (filter Quelle – on Windows Registry, Autostart-Ordner, Geplante Aufgaben, App-Pakete – /Status),
   detail with Aktivieren/Deaktivieren, Im Ordner zeigen, <gap> Löschen. After a
   "Löschen" that went into the backup the actions offer "Im Verlauf ansehen" and "Rückgängig machen" (`StartupService.RevertAsync`).
5. **Tweaks** – the vetted settings of the system: list grouped by area with toolbar, check boxes, Anwenden / Empfohlene auswählen /
   <gap> Auf Standard zurücksetzen, the confirmation sheet with the exact values, the result with the restarts on a click, detail with the tabs
   Übersicht | Änderungen | Verlauf (see Tweaks › The page).
6. **Programme** – list with toolbar, detail (facts; on macOS a tab "Reste"), Deinstallieren, Eintrag entfernen; after a removal that went
   into the backup "Im Verlauf ansehen" and "Rückgängig machen" (`ProgramService.RevertAsync`).
7. **Software-Updates** – list of outdated programs with check boxes, Aktualisieren / Alle aktualisieren.
8. **Speicher** – disk analyzer: drive cards (`SegmentedBar` Belegt / Frei with their words and sizes) and a folder card (path field with
   the system's folder picker beside it, "Analysieren" for a typed path), the scan with progress, then tabs Kategorien (one horizontal bar per
   category in the data palette, "Sonstige" quiet grey and last – `CategoryBars` instead of the column `BarChart`, whose axis shows plain
   counts) | Größte Ordner | Größte Dateien with "Im Ordner zeigen" and "Entfernen"; after a removal "Im Verlauf ansehen" and "Rückgängig
   machen" (Duplikate too).
9. **Duplikate** – duplicate finder: the search form is its own view ("Suche ändern" goes back, "Zum Ergebnis" returns); the groups with a
   "Bleibt" / "Wird entfernt" word per file; the selection helpers ("alle außer der neuesten / ältesten / im ersten Ordner", "Auswahl
   aufheben") are one button "Auswählen" with a menu, so the row of actions fits one line.
10. **Verlauf** – runs (toolbar: search, filter Art/Gerät/Sicherung, sort; pagination); detail with tabs **Übersicht** (facts, "Rückgängig
   machen", "Protokoll exportieren", "Sicherung öffnen", <gap> "Sicherung löschen") | **Elemente** (items with toolbar, check boxes,
   "Ausgewählte wiederherstellen") | **Protokoll** (the log). The filter "Sicherung" offers the backup states of the model; the items are
   filtered by Ergebnis, where "Wiederherstellbar" is one of the choices. "Im Verlauf ansehen" of every page and the notification open
   the run's detail (`MainWindow.ShowRun`). On the demo computer an exported protocol and "Sicherung öffnen" stay in memory (the message
   says so). A recycle bin / Trash item is named by its original file and folder ("Papierkorb · …"); its `$I` file has no check box (it
   goes back with its entry). The tile "Bereinigt" counts what was removed, as the summary does (not the skipped and failed items). A run
   whose items have no size (tweaks, switched startup entries – `Texts.HasNoSizes`) never shows "0 B": its tile is "Geändert" with "5 Werte",
   the backup tile counts what is still in the backup, the list's "Bereinigt" says "–", the subtitle "in der Sicherung bis 7.12.". An item that
   changed a setting (a value of a tweak, a macOS preference, a registry value written anew – `RunSession.IsChange`) is "Geändert", never
   "Entfernt" – in its result, the filter "Ergebnis" of a run of tweaks and the protocol ("Gesichert und geändert: …").
   The words: a **Lauf** is a run of any kind (Verlauf, Übersicht "Letzter Lauf", tray "Letzten Lauf rückgängig machen", "N Läufe lassen sich
   rückgängig machen"); **Reinigung** is a run of kind Clean and the page; a **Sicherung** is the backup of a run. Every backup deadline is
   written one way, "bis 7.12." (`Texts.Until`), table dates as "12.11.2026" (`Ui.FormatDate`); the next expiry of all backups one way on the
   overview, in Verlauf and in the settings: "· die nächste Sicherung läuft am 7.12. ab" (`Texts.NextExpiry`).
11. **Profile** – list page + create/update page (tabs Allgemein | Bereiche | Eigene Ordner | Ausnahmen | Zeitplan) with delete.
12. **Einstellungen** – tabs Allgemein | Reinigung & Sicherung | Ausnahmen | Cookies | Zeitplan | Cloud | Updates | Erweitert. Ausnahmen and
    Cookies are list + create/update with delete (CRUD rule).

Foot of the menu: cloud state, version → About page. No command palette. The window is at least 900 × 640: the eleven sections of the menu
never run into its foot.
UI rules of the Thix apps: toolbar above every list (search, filter, sort – `ListToolbar`); tables with `DataTable`, pagination below;
actions below, left-aligned, one line, positive to negative, delete with a gap; icons where they help; tabs for areas of one item; hide what
does not apply (Windows-only things on macOS and vice versa, the time of a schedule "Bei der Anmeldung"); cards keep their distance; colours
only from MatDesktop's theme; several instances of a control on one page must work.

Tray / menu bar: Zustand prüfen, Jetzt reinigen (default profile), Letzten Lauf rückgängig machen (after the question of Verlauf's "Rückgängig
machen", `ConfirmDialog`; then `RunRevert.AsUserAsync` – a run of any kind, tweaks too –, what needs administrator rights waits in Verlauf),
ThixCleaner öffnen, Beenden. While a run or a revert is in progress – also in another ThixCleaner process – the state line says
"Ein Lauf ist im Gange" and "Jetzt reinigen" / "Letzten Lauf rückgängig machen" are disabled (chosen from a menu opened before, they say why in a
notification). Windows shows the menu of the last refresh, so the tray refreshes itself when a run of its process begins or ends (`DataEvents`)
and when its process gives the lock of runs and reverts back (`BackupService.WorkEnded`: a revert, a pruning or a deletion of backups on another
thread raises its last change while it still holds the lock), and looks every 30 seconds for a run of another process (`TrayIcon.WatchAsync`): the
state never lags behind and never stays "im Gange".
Notification after a scheduled or tray run: "ThixCleaner hat 1,2 GB bereinigt" (+ "Rückgängig" – the undo of the run just told, like the
"Rückgängig machen" of a page's result, without a question; a click opens the run in Verlauf).

## Build structure and ownership

```
src/ThixCleaner.Core    Models, Business (static), Machine (abstractions + real + memory + DemoMachine), Infrastructure, Platform,
                        MatCloud (COPY of the contract)
src/ThixCleaner         Avalonia app: App, MainWindow, Pages, Controls, Tray, Setup, Dialogs, MatDesktop (COPY), Snapshot, SelfTest
tests/ThixCleaner.Tests
```

Extension points that keep parallel work apart: `static partial class Texts` (one file per area; Texts.cs has `Texts.Of(value)` for every
enum of the models and `BackupLine(run)`), `static partial class DemoMachine` (one seed file per area implementing one of the partial
methods `SeedClean`, `SeedRegistry`, `SeedLeftovers`, `SeedStartup`, `SeedPrograms`, `SeedUpdates`, `SeedDisk`, `SeedDuplicates`, `SeedTweaks`
with a `DemoBuilder`, and `SeedHistory(DemoHistory)` for runs), `static partial class CleanerCatalog` (`AddDefinitions`; the catalog is in
CleanerCatalog.Definitions.cs), `RevertService.RegisterHandler` / `RegisterGuard` and `RunRevert.RegisterFollowUp` (a feature's own way back,
what it does not let go back, what follows every revert of its runs), every page has `public static IEnumerable<SnapshotScene> Scenes()` in
its own file (Snapshot.cs only lists the pages), one test file per area.

## Versioning, CI, setup

As ThixDock: `Directory.Build.props` (major 0, minor 1), release `0.1.<run>-<yyyyMMdd>` on main, nightly `nightly-<run>-<yyyyMMdd>` on dev,
local `local-<yyyyMMdd>`. `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixCleanerSetup.exe`, self test),
macOS (test, publish osx-arm64 + osx-x64, `scripts/package-macos.sh` → dmg/zip, signed with the certificate of the secrets
`MAC_SIGN_CERTIFICATE` / `MAC_SIGN_PASSWORD` so the macOS permissions survive updates, else ad hoc), publish (manifest `thixcleaner-update.json`
naming per-build packages `<name>-<build>.<attempt>` (the dmg as well: the store on thixapps.de links the zip's name as .dmg), uploaded last; an older re-run publishes nothing; `scripts/update-channel.sh`; rolling
releases `release-channel` / `nightly-channel`, versioned release `v<version>` on main). Every branch builds; only main and dev publish.
Commits are authored by Matthias Schmoldt only –
no co-author trailers, no other names, no "generated with" lines.
