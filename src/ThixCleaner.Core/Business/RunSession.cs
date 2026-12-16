using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// One run in progress (<see cref="BackupService.BeginRun"/>): every removal and change of a feature goes through it – the golden rule of
/// docs/DESIGN.md. Each method asks <see cref="SafetyGuard"/>, decides the backup (mode, re-creatable, the limit), moves the thing into the backup
/// folder (items/&lt;item id&gt;/&lt;name&gt;) or removes it, records an item (journal + database) and writes the protocol (log.txt).
///
/// The methods never throw for what can happen on a computer: a refusal, a file in use, missing rights become a skipped or failed item with the
/// German reason. Only a cancelled token throws <see cref="OperationCanceledException"/> (after the item of what was done so far is recorded) –
/// then <see cref="Complete"/> with <see cref="RunOutcome.Cancelled"/>. One session is used by one thread at a time; <see cref="Items"/> can be
/// read from any thread.
///
/// The elevated helper run uses a session of its own (<see cref="ForJob"/>) into the same backup folder, without the database.
/// </summary>
public sealed class RunSession
{
    /// <summary>The journal is written again after so many new items (and at the end).</summary>
    private const int JournalEvery = 100;

    /// <summary>Progress is reported after so many files.</summary>
    private const int ReportEvery = 200;

    private static readonly JsonSerializerOptions JournalJson = CleanerStore.ReadableJson;

    private readonly object _gate = new();
    private readonly List<RunItem> _items = [];
    private readonly HashSet<Guid> _unsaved = [];
    private readonly HashSet<string> _checkedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _createdFolders = [];
    private readonly RunStart _start;
    private readonly RemovalRules _rules;
    private readonly bool _persist;
    private readonly bool _recreatableWithoutBackup;
    private readonly long _limit;
    private readonly int _retentionDays;
    private long _budget;
    private int _journalCount;
    private bool _completed;

    internal RunSession(CleanRun run, string backupFolder, RunStart start, BackupMode mode, long budget, int retentionDays, RemovalRules rules, bool persist,
        bool? recreatableWithoutBackup = null)
    {
        Run = run;
        BackupFolder = backupFolder;
        _start = start;
        Mode = mode;
        _limit = budget;
        _budget = budget;
        _retentionDays = retentionDays;
        _rules = rules;
        _persist = persist;
        _recreatableWithoutBackup = recreatableWithoutBackup ?? start.Plan?.RecreatableWithoutBackup == true;
    }

    public Guid RunId => Run.Id;

    /// <summary>The run as it is now (complete after <see cref="Complete"/>).</summary>
    public CleanRun Run { get; private set; }

    /// <summary>The full path of the run's backup folder.</summary>
    public string BackupFolder { get; }

    public BackupMode Mode { get; }

    /// <summary>What may still go into the backup of this run (bytes).</summary>
    public long BackupBudgetLeft => Interlocked.Read(ref _budget);

    /// <summary>The run of the elevated helper (no database; ElevationService writes the items next to the job).</summary>
    public bool IsElevatedJob => !_persist;

    public bool IsCompleted => _completed;

    /// <summary>The helper's items as they happen (&lt;job&gt;.partial.json): a helper that dies half way still tells what it did.</summary>
    internal string? PartialFile { get; init; }

    /// <summary>
    /// The drive of the backups when its free space – not the limit of the settings – is what the budget is (the words of what did not fit name it);
    /// null: the limit.
    /// </summary>
    internal string? FullDriveName { get; init; }

    /// <summary>The lock of runs and reverts this run holds until it is complete (<see cref="BackupService.BeginRun"/>; none for the elevated helper).</summary>
    internal IDisposable? Work { get; init; }

    /// <summary>Why something did not fit into the backup any more: "die Grenze der Sicherung war erreicht" / "auf „C:“ war kein Platz mehr".</summary>
    private string FullReason => FullDriveName is null
        ? T("die Grenze der Sicherung war erreicht", "the limit of the backup was reached")
        : F("auf „{0}“ war kein Platz mehr für die Sicherung", "there was no room left for the backup on “{0}”", FullDriveName);

    /// <summary>
    /// Why something of this run went without a backup: the setting "Nichts sichern", or the limit or the drive of the backup that was full (the person
    /// chose "Ohne Sicherung fortfahren") – the words of an item a feature words itself (the tweaks).
    /// </summary>
    internal string WithoutBackupReason => Mode == BackupMode.None && !AccessPolicy.IsBackupRequired ? T("Einstellung „Nichts sichern“", "setting “Back up nothing”") : FullReason;

    /// <summary>
    /// The backup decision for a change a feature records itself (a preference of macOS: its value before lives in the journal): whether it counts
    /// as backed up – then its bytes leave the budget –, or the reason to leave it out (the limit or the drive is full and the person did not choose
    /// "Ohne Sicherung fortfahren", or the policy RequireBackup). Exactly as the registry primitives decide.
    /// </summary>
    internal (bool BackUp, string? Skip) DecideBackup(long bytes)
    {
        var decision = Decide(bytes, recreatable: false);
        return (decision.BackUp, decision.Skip);
    }

    /// <summary>Gives the bytes of a <see cref="DecideBackup"/> back when the change did not happen.</summary>
    internal void RefundBackup(long bytes) => Refund(true, bytes);

    /// <summary>The exclusions this session honours.</summary>
    public RemovalRules Rules => _rules;

    internal bool AllowsWithoutBackup => _start.AllowWithoutBackup;

    internal bool RecreatableGoWithoutBackup => _recreatableWithoutBackup;

    public IReadOnlyList<RunItem> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items];
            }
        }
    }

    // ---- Files ----------------------------------------------------------------------------------------------------

    /// <summary>Removes a file (or a link, as a link) found below <paramref name="root"/>: into the backup or – by the mode – directly.</summary>
    public RunItem RemoveFile(string path, string root, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.File, path, options);
        if (Check(path, root) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        var entry = InfoOf(path, out var noAccess);
        if (entry is null)
        {
            return Add(Skipped(item, noAccess ? NoAccess : T("Nicht mehr vorhanden.", "No longer there.")));
        }

        if (entry.IsFolder)
        {
            return RemoveFolder(path, root, options);
        }

        var (backUp, note, skip, _) = Decide(entry.Length, options.Recreatable);
        if (skip is not null)
        {
            return Add(Skipped(item with { Bytes = entry.Length, FileCount = 1 }, skip));
        }

        var relative = $"items/{item.Id:N}/{entry.Name}";
        var target = MachinePath.Combine(BackupFolder, relative);
        // macOS: who owned it, before it moves (the revert gives it back to them)
        var owners = backUp && MacOwnership.ShouldRecord(IsElevatedJob, MachinePath.GetParent(path)) ? MacOwnership.Take(item.Id, path, entry.Kind, []) : null;
        try
        {
            if (backUp)
            {
                CreateBackupFolder(MachinePath.GetParent(target)!);
                MacOwnership.Write(target, owners);
                Machine.Files.MoveFile(path, target);
            }
            else
            {
                Machine.Files.DeleteFile(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Refund(backUp, entry.Length);
            if (owners is not null)
            {
                MacOwnership.Forget(target);
            }

            return Add(Skipped(item with { Bytes = entry.Length, FileCount = 1 }, ReasonOf(exception)));
        }

        Report(path, 1, entry.Length);
        return Add(item with
        {
            Outcome = RunItemOutcome.Removed,
            Bytes = entry.Length,
            FileCount = entry.IsFile ? 1 : 0,
            BackedUp = backUp,
            Revertible = backUp,
            BackupPath = backUp ? relative : "",
            Message = options.Message ?? note ?? (entry.IsLink ? T("Verknüpfung entfernt (in der Sicherung).", "Link removed (in the backup).") : T("In der Sicherung.", "In the backup.")),
        });
    }

    /// <summary>
    /// Removes a folder found below <paramref name="root"/> with everything in it, file by file (a file in use stays, the rest goes), links as links.
    /// The backup keeps the folder with its sub folders (items/&lt;id&gt;/&lt;folder name&gt;).
    /// </summary>
    public RunItem RemoveFolder(string path, string root, ItemOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.Folder, path, options);
        if (Check(path, root) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        var entry = InfoOf(path, out var noAccess);
        if (entry is null)
        {
            return Add(Skipped(item, noAccess ? NoAccess : T("Nicht mehr vorhanden.", "No longer there.")));
        }

        if (!entry.IsFolder)
        {
            return RemoveFile(path, root, options);
        }

        var unreadable = 0;
        var candidates = Machine.Files.Enumerate(path, recursive: true, (_, _) => unreadable++, cancellationToken);
        return RemoveTree(item, path, root, candidates, removeTop: true, removeEmptyFolders: true, options, () => unreadable, cancellationToken);
    }

    /// <summary>
    /// Removes what a rule takes below one of its roots (<see cref="FileRules.Roots"/>) as one item of kind Files: the matching files and links,
    /// then the empty folders when the rule says so; the root itself stays.
    /// </summary>
    public RunItem RemoveRuleMatches(FileRule rule, string root, ItemOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(RunItemKind.Files, root, options);
        var refusal = SafetyGuard.CheckChosenFolder(root) ?? RootRefusal(root);
        if (refusal is not null)
        {
            return Add(Skipped(item, refusal));
        }

        var unreadable = 0;
        var candidates = FileRules.Matches(rule, root, (_, _) => unreadable++, cancellationToken);
        var folderCutoff = rule.MinAge is { } age ? AppClock.UtcNow - age : (DateTimeOffset?)null;
        return RemoveTree(item, root, root, candidates, removeTop: false, rule.RemoveEmptyFolders, options, () => unreadable, cancellationToken, folderCutoff);
    }

    /// <summary>Every root of a cleaner's rule: one item each (<see cref="RemoveRuleMatches"/>).</summary>
    public IReadOnlyList<RunItem> RemoveRule(CleanerDefinition cleaner, FileRule rule, CancellationToken cancellationToken = default)
    {
        var options = ItemOptions.For(cleaner.Id, cleaner.Recreatable);
        return [.. FileRules.Roots(rule).ToList().Select(root => RemoveRuleMatches(rule, root, options, cancellationToken))];
    }

    /// <summary>
    /// Keeps a copy of a file before the feature changes it in place (a browser's cookie or history database): item of kind DatabaseRows,
    /// reverted by putting the copy back. The feature then changes the file and tells the item what it removed (<see cref="Update"/>).
    /// </summary>
    public RunItem BackUpBeforeChange(string path, string root, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.DatabaseRows, path, options);
        if (Check(path, root) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        if (InfoOf(path, out var noAccess) is not { Kind: FileEntryKind.File } entry)
        {
            return Add(Skipped(item, noAccess ? NoAccess : T("Nicht mehr vorhanden.", "No longer there.")));
        }

        var (backUp, note, skip, _) = Decide(entry.Length, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        var relative = $"items/{item.Id:N}/{entry.Name}";
        if (backUp)
        {
            try
            {
                var target = MachinePath.Combine(BackupFolder, relative);
                CreateBackupFolder(MachinePath.GetParent(target)!);
                Machine.Files.CopyFile(path, target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Refund(true, entry.Length);
                return Add(Skipped(item, ReasonOf(exception)));
            }
        }

        // the copy lies in the backup (its bytes count there); the database itself stays, so nothing of it counts as removed space
        return Add(item with
        {
            Outcome = RunItemOutcome.Removed,
            Bytes = backUp ? entry.Length : 0,
            BackedUp = backUp,
            Revertible = backUp,
            BackupPath = backUp ? relative : "",
            Message = options.Message ?? note ?? T("Datenbank gesichert.", "Database backed up."),
        });
    }

    // ---- Registry -------------------------------------------------------------------------------------------------

    /// <summary>Deletes a registry value (Windows); its data goes into the item and – when backed up – into registry.reg.</summary>
    public RunItem RemoveRegistryValue(string key, string valueName, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.RegistryValue, ValueLocation(key, valueName), options);
        if (RegistryRefusal(key, valueName, isKey: false) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        RegistryValue? before;
        bool unreadable;
        try
        {
            before = Machine.Registry.GetValue(key, valueName);
            unreadable = RegistrySnapshots.IsUnreadable(Machine.Registry, key, valueName, before);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Add(Skipped(item, ReasonOf(exception)));
        }

        if (before is null)
        {
            return Add(Skipped(item, unreadable ? RegistrySnapshots.UnreadableReason(valueName) : T("Nicht mehr vorhanden.", "No longer there.")));
        }

        var (backUp, note, skip, _) = Decide(before.ByteSize, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        try
        {
            Machine.Registry.DeleteValue(key, valueName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Refund(backUp, before.ByteSize);
            return Add(Skipped(item, ReasonOf(exception)));
        }

        return Add(RegistryDone(item, backUp, before.ByteSize, new RegistryItemData { Key = RegistryPath.Normalize(key), ValueName = valueName, Before = before },
            options.Message ?? note ?? T("Entfernt (in der Sicherung und in registry.reg).", "Removed (in the backup and in registry.reg).")));
    }

    /// <summary>Writes a registry value (a startup entry disabled through StartupApproved …); the value before is kept for the revert.</summary>
    public RunItem SetRegistryValue(string key, RegistryValue value, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.RegistryValue, ValueLocation(key, value.Name), options);
        if (RegistryRefusal(key, value.Name, isKey: false) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        RegistryValue? before;
        try
        {
            before = Machine.Registry.GetValue(key, value.Name);
            if (RegistrySnapshots.IsUnreadable(Machine.Registry, key, value.Name, before))
            {
                // a value that is there but cannot be read is no "none before": overwritten, the way back would delete it and its data were gone
                return Add(Skipped(item, RegistrySnapshots.UnreadableReason(value.Name)));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Add(Skipped(item, ReasonOf(exception)));
        }

        var size = before?.ByteSize ?? value.ByteSize;
        var (backUp, note, skip, _) = Decide(size, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        List<string> created;
        try
        {
            created = before is null ? MissingKeys(key) : [];
            Machine.Registry.SetValue(key, value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Refund(backUp, size);
            return Add(Skipped(item, ReasonOf(exception)));
        }

        var data = new RegistryItemData { Key = RegistryPath.Normalize(key), ValueName = value.Name, Before = before, After = value, CreatedKeys = created };
        return Add(RegistryDone(item, backUp, 0, data, options.Message ?? note ?? T("Geändert (der Wert davor ist in der Sicherung).", "Changed (the value before is in the backup).")));
    }

    /// <summary>Deletes a registry key with its sub keys (Windows); the whole key goes into the item and – when backed up – into registry.reg.</summary>
    public RunItem RemoveRegistryKey(string key, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.RegistryKey, RegistryPathOrRaw(key), options);
        if (RegistryRefusal(key, "", isKey: true) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        RegistryKeySnapshot? snapshot;
        try
        {
            snapshot = RegistrySnapshots.Take(Machine.Registry, key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Add(Skipped(item, ReasonOf(exception)));
        }

        if (snapshot is null)
        {
            return Add(Skipped(item, T("Nicht mehr vorhanden.", "No longer there.")));
        }

        var (backUp, note, skip, _) = Decide(snapshot.ByteSize, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        var data = new RegistryItemData { Key = snapshot.Key, KeyBefore = snapshot };
        try
        {
            Machine.Registry.DeleteKey(key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            // deleting a tree is not atomic: when a protected sub key stopped it half way, what went is in the snapshot and must stay revertible
            if (!IsUnchanged(key, snapshot))
            {
                return Add(RegistryDone(item, backUp, snapshot.ByteSize, data with { Partial = true },
                    F("Teilweise entfernt – ein Unterschlüssel ist geschützt ({0}). Der Schlüssel davor ist in der Sicherung und in registry.reg.",
                        "Partly removed – a subkey is protected ({0}). The key as it was before is in the backup and in registry.reg.", ReasonOf(exception))));
            }

            Refund(backUp, snapshot.ByteSize);
            return Add(Skipped(item, ReasonOf(exception)));
        }

        return Add(RegistryDone(item, backUp, snapshot.ByteSize, data,
            options.Message ?? note ?? F("Entfernt mit {0} (in der Sicherung und in registry.reg).", "Removed with {0} (in the backup and in registry.reg).",
                GermanText.Count(snapshot.ValueCount, T("Wert", "value"), T("Werten", "values")))));
    }

    /// <summary>
    /// The keys a write to <paramref name="key"/> makes because they are missing, from the topmost down (only keys the rules would let go again):
    /// the way back deletes them while they are empty.
    /// </summary>
    private static List<string> MissingKeys(string key)
    {
        var missing = new List<string>();
        for (var current = RegistryPath.Normalize(key); current is not null && !Machine.Registry.KeyExists(current); current = RegistryPath.Parent(current))
        {
            missing.Insert(0, current);
        }

        return [.. missing.Where(created => SafetyGuard.CheckRegistryKey(created) is null)];
    }

    /// <summary>Whether the key is still exactly as its snapshot (after a delete that failed).</summary>
    private static bool IsUnchanged(string key, RegistryKeySnapshot snapshot)
    {
        try
        {
            return RegistrySnapshots.Take(Machine.Registry, key) is { } now && RegistrySnapshots.Count(now) == RegistrySnapshots.Count(snapshot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // what cannot be read cannot be compared: keep the snapshot with the item
            return false;
        }
    }

    // ---- Commands, own items, protocol ----------------------------------------------------------------------------

    /// <summary>Records a command that ran (DNS flushed, a program updated, a vendor's uninstaller): never revertible.</summary>
    public RunItem RecordCommand(string description, ProcessResult result, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        var item = NewItem(options.Kind ?? RunItemKind.Command, description, options);
        return Add(item with
        {
            Outcome = result.Succeeded ? RunItemOutcome.Removed : RunItemOutcome.Failed,
            Message = result.Succeeded ? options.Message ?? T("Ausgeführt.", "Done.") : F("Fehlgeschlagen: {0}", "Failed: {0}", Shorten(result.Message)),
        });
    }

    /// <summary>Runs a program of the machine and records it (<see cref="RecordCommand"/>).</summary>
    public async Task<RunItem> RunCommandAsync(string description, string program, IReadOnlyList<string> arguments, ItemOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (Machine.Commands.Find(program) is null)
        {
            return Add(Skipped(NewItem((options ?? new ItemOptions()).Kind ?? RunItemKind.Command, description, options ?? new ItemOptions()),
                F("{0} ist nicht vorhanden.", "{0} is not available.", program)));
        }

        var result = await Machine.Commands.RunAsync(program, arguments, cancellationToken: cancellationToken).ConfigureAwait(false);
        return RecordCommand(description, result, options);
    }

    /// <summary>Records an item a feature made itself (a startup entry, a program): the run, the ids and the times are set here.</summary>
    public RunItem Record(RunItem item)
    {
        EnsureOpen();
        var now = AppClock.Stamp();
        return Add(item with { RunId = RunId, CreateDate = now, UpdateDate = now });
    }

    /// <summary>Records something that was left alone with the reason ("Microsoft Edge läuft – Cookies übersprungen.").</summary>
    public RunItem Skip(string location, string reason, ItemOptions? options = null)
    {
        options ??= new ItemOptions();
        EnsureOpen();
        return Add(Skipped(NewItem(options.Kind ?? RunItemKind.File, location, options), reason));
    }

    /// <summary>Changes an item of this run (what a feature learned afterwards: the rows it removed, the bytes).</summary>
    public RunItem Update(RunItem item)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(existing => existing.Id == item.Id);
            if (index < 0)
            {
                throw new InvalidOperationException($"The item {item.Id} is not part of this run.");
            }

            var updated = item with { RunId = RunId, UpdateDate = AppClock.Stamp() };
            _items[index] = updated;
            _unsaved.Add(updated.Id);
            return updated;
        }
    }

    /// <summary>Writes a line into the protocol (log.txt of the backup folder), with the time.</summary>
    public void Log(string text)
    {
        try
        {
            Machine.Files.AppendAllText(MachinePath.Combine(BackupFolder, "log.txt"), $"{GermanText.ProtocolStamp(AppClock.Now)}  {text}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The protocol of run {RunId} could not be written: {exception.Message}");
        }
    }

    /// <summary>
    /// Ends the run: the counts, bytes, backup state and expiry, the outcome and the German summary; journal.json, registry.reg, the database; then the
    /// backups are pruned (this one is kept). A second call changes nothing.
    /// </summary>
    public CleanRun Complete(RunOutcome? outcome = null, string? summary = null)
    {
        if (_completed)
        {
            return Run;
        }

        _completed = true;
        var items = Items;
        var finished = AppClock.Stamp();
        Run = Closed(Run, items, finished, outcome, _retentionDays);
        if (summary is not null)
        {
            Run = Run with { Summary = summary };
        }

        Log($"Ende: {Run.Summary}");
        WriteJournal();
        if (_persist)
        {
            try
            {
                Save(SyncState.Pending);
            }
            catch (Microsoft.Data.Sqlite.SqliteException exception)
            {
                // the journal holds the run; the next start closes it from there
                Infrastructure.Log.Error($"The run {RunId} could not be saved", exception);
            }
            finally
            {
                BackupService.Finished(this);
            }
        }

        return Run;
    }

    /// <summary>
    /// The run closed with its items: counts, bytes (a database copy is in the backup but frees nothing), backup state (commands left out), expiry,
    /// outcome and summary. <see cref="BackupService.CloseInterruptedRuns"/> closes an interrupted run the same way.
    /// </summary>
    internal static CleanRun Closed(CleanRun run, IReadOnlyList<RunItem> items, DateTimeOffset finished, RunOutcome? outcome, int retentionDays,
        DateTimeOffset? expiryBase = null)
    {
        var removed = items.Where(item => item.Outcome == RunItemOutcome.Removed).ToList();
        var countable = removed.Where(item => item.Kind != RunItemKind.Command).ToList();
        var skipped = items.Count(item => item.Outcome == RunItemOutcome.Skipped);
        var failed = items.Count(item => item.Outcome == RunItemOutcome.Failed);
        var removedBytes = removed.Where(item => item.Kind != RunItemKind.DatabaseRows).Sum(item => item.Bytes);
        var backedUpBytes = removed.Where(item => item.BackedUp).Sum(item => item.Bytes);
        var anyBackup = removed.Any(item => item.BackedUp);
        var state = countable.Count == 0 ? (anyBackup ? BackupState.Backed : BackupState.None)
            : countable.All(item => item.BackedUp) ? BackupState.Backed
            : countable.Any(item => item.BackedUp) ? BackupState.Partial
            : BackupState.None;
        var closed = run with
        {
            FinishedAt = finished,
            ItemCount = items.Count,
            SkippedCount = skipped,
            FailedCount = failed,
            RemovedBytes = removedBytes,
            BackedUpBytes = backedUpBytes,
            BackupState = state,
            BackupExpiresAt = anyBackup ? (expiryBase ?? finished).AddDays(retentionDays) : null,
            Outcome = outcome ?? (failed > 0 ? RunOutcome.CompletedWithErrors : RunOutcome.Completed),
            UpdateDate = finished,
        };
        return closed with { Summary = SummaryOf(closed, removed.Count) };
    }

    // ---- The elevated helper --------------------------------------------------------------------------------------

    /// <summary>The session of the elevated helper: the job's run, backup folder, mode, budget and exclusions; no database.</summary>
    internal static RunSession ForJob(ElevationJob job)
    {
        var run = new CleanRun { Id = job.RunId, StartedAt = AppClock.Stamp(), Outcome = RunOutcome.Running };
        var start = new RunStart(RunKind.Clean) { AllowWithoutBackup = job.AllowWithoutBackup, ExcludePatterns = job.ExcludePatterns };
        return new RunSession(run, job.BackupFolder, start, job.Mode, job.BackupBudget, retentionDays: 0,
            new RemovalRules(job.Exclusions, job.ExcludePatterns), persist: false, job.RecreatableWithoutBackup)
        {
            PartialFile = ElevationService.PartialFileOf(job),
            FullDriveName = job.BackupDriveName,
        };
    }

    /// <summary>The job for the elevated helper, with this session's backup folder, mode, budget and exclusions.</summary>
    internal ElevationJob NewJob(IEnumerable<JobOperation> operations) => new()
    {
        RunId = RunId,
        BackupFolder = BackupFolder,
        Mode = Mode,
        BackupBudget = BackupBudgetLeft,
        BackupDriveName = FullDriveName,
        AllowWithoutBackup = _start.AllowWithoutBackup,
        RecreatableWithoutBackup = _recreatableWithoutBackup,
        Exclusions = [.. _rules.Exclusions],
        ExcludePatterns = [.. _rules.ExcludePatterns],
        Operations = [.. operations],
        OwnerUserId = Machine.IsMacOS ? Machine.UserId : null,
    };

    /// <summary>Takes the items of the elevated helper into this run (what it backed up leaves the budget).</summary>
    internal void Merge(IEnumerable<RunItem> items)
    {
        foreach (var item in items)
        {
            if (item.BackedUp)
            {
                Interlocked.Add(ref _budget, -item.Bytes);
            }

            Add(item with { RunId = RunId }, log: false); // the helper wrote its lines into the protocol already
        }
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The backup decision for something of <paramref name="bytes"/>: (back it up, the note when not, the reason to skip it). The mode first, then
    /// the limit: re-creatable things go without a backup first; others only when the person chose "Ohne Sicherung fortfahren" (never under
    /// the policy RequireBackup), else they stay.
    /// </summary>
    private Decision Decide(long bytes, bool recreatable)
    {
        // the policy RequireBackup holds whatever a job or a session was started with
        var required = AccessPolicy.IsBackupRequired;
        var mode = required ? BackupMode.All : Mode;
        if (mode == BackupMode.None)
        {
            return new Decision(false, T("Ohne Sicherung entfernt (Einstellung „Nichts sichern“).", "Removed without a backup (setting “Back up nothing”)."), null);
        }

        if (mode == BackupMode.Important && recreatable)
        {
            return new Decision(false, T("Ohne Sicherung entfernt – entsteht von selbst neu.", "Removed without a backup – it is re-created by itself."), null);
        }

        if (recreatable && _recreatableWithoutBackup && !required)
        {
            return new Decision(false, T("Ohne Sicherung entfernt – entsteht von selbst neu (Platz der Sicherung).",
                "Removed without a backup – it is re-created by itself (room of the backup)."), null);
        }

        if (TryReserve(bytes))
        {
            return new Decision(true, null, null);
        }

        if (!required && (recreatable || _start.AllowWithoutBackup))
        {
            return new Decision(false, F("Ohne Sicherung entfernt – {0}.", "Removed without a backup – {0}.", FullReason), null, OverLimit: true);
        }

        return new Decision(false, null, FullDriveName is null
            ? F("Nicht entfernt: die Sicherung hätte die Grenze von {0} überschritten.", "Not removed: the backup would have gone over its limit of {0}.", GermanText.Size(_limit))
            : F("Nicht entfernt: {0}.", "Not removed: {0}.", FullReason));
    }

    /// <summary>The backup decision: back it up, the note when not, the reason to skip it, and whether it was the limit (not the mode).</summary>
    private readonly record struct Decision(bool BackUp, string? Note, string? Skip, bool OverLimit = false);

    private void Refund(bool backedUp, long bytes)
    {
        if (backedUp)
        {
            Interlocked.Add(ref _budget, bytes);
        }
    }

    /// <summary>
    /// The removal of a tree, file by file: collect (safety per entry), decide the backup, record the item BEFORE the first move (a crash in the
    /// middle leaves an item that points to what is in the backup – <see cref="BackupService.CloseInterruptedRuns"/> counts it again), move or
    /// delete, then the empty folders. When the whole tree does not fit into what is left of the backup and the person chose "Ohne Sicherung
    /// fortfahren", the files go into the backup one by one while the budget lasts and only the rest goes without one (a second item says so) –
    /// the same split <see cref="BackupService.Plan"/> showed (unless <see cref="ItemOptions.KeepWhole"/>: an app bundle is never split).
    /// For a rule (<paramref name="removeTop"/> false) only the folders this run emptied go, and only when they are older than
    /// <paramref name="folderCutoff"/>; every folder that goes is in the backup, so a revert makes it again.
    /// </summary>
    private RunItem RemoveTree(RunItem item, string top, string root, IEnumerable<FileEntry> candidates, bool removeTop, bool removeEmptyFolders,
        ItemOptions options, Func<int> unreadable, CancellationToken cancellationToken, DateTimeOffset? folderCutoff = null)
    {
        var matches = new List<FileEntry>();
        var folders = new List<FileEntry>();
        var refused = 0;
        string? firstRefusal = null;
        try
        {
            foreach (var entry in candidates)
            {
                if (entry.IsFolder)
                {
                    folders.Add(entry);
                    continue;
                }

                if (Check(entry.Path, root) is { } refusal)
                {
                    refused++;
                    firstRefusal ??= refusal;
                    continue;
                }

                matches.Add(entry);
            }
        }
        catch (OperationCanceledException)
        {
            Add(Skipped(item, T("Abgebrochen.", "Cancelled.")));
            throw;
        }

        var total = matches.Sum(entry => entry.Length);
        var decision = Decide(total, options.Recreatable);
        if (decision.Skip is not null)
        {
            return Add(Skipped(item with { Bytes = total, FileCount = matches.Count }, decision.Skip));
        }

        // over the limit with "Ohne Sicherung fortfahren": back up what still fits, file by file, only the rest goes without a backup
        var intoBackupSet = new HashSet<FileEntry>();
        if (decision.OverLimit && !options.Recreatable && !options.KeepWhole)
        {
            foreach (var entry in matches.Where(entry => TryReserve(entry.Length)))
            {
                intoBackupSet.Add(entry);
            }
        }

        var split = intoBackupSet.Count > 0;
        var backUp = decision.BackUp || split;
        var name = MachinePath.GetFileName(top);
        var relativeBase = $"items/{item.Id:N}/{name}";
        var backupBase = MachinePath.Combine(BackupFolder, relativeBase);
        var emptied = removeTop ? null : FolderTimes(matches, top);
        var moved = new List<(FileEntry Entry, string Target)>();
        long bytes = 0, directBytes = 0;
        int files = 0, directFiles = 0, inUse = 0, denied = 0, foldersRemoved = 0;
        var cancelled = false;
        RunItem? pending = null;
        RunItem? direct = null;
        if (matches.Count > 0 || removeTop)
        {
            // in the database (and the journal of the helper) before anything moves: a crash in the middle loses nothing
            pending = Add(item with
            {
                Outcome = RunItemOutcome.Removed,
                BackedUp = backUp,
                Revertible = backUp,
                BackupPath = backUp ? relativeBase : "",
                Message = PendingText,
            }, log: false);
        }

        if (split)
        {
            direct = Add(NewItem(item.Kind, top, options) with { Outcome = RunItemOutcome.Removed, Message = PendingText }, log: false);
        }

        // macOS: who owned the top and what inside differs from it, before anything moves (the revert gives it back to them)
        var owners = backUp && MacOwnership.ShouldRecord(IsElevatedJob, removeTop ? MachinePath.GetParent(top) : top)
            ? MacOwnership.Take(item.Id, top, FileEntryKind.Folder, folders.Concat(matches))
            : null;
        if (owners is not null && TryCreateBackupFolder(MachinePath.GetParent(backupBase)!))
        {
            MacOwnership.Write(backupBase, owners);
        }

        var backupMade = false;
        if (backUp && removeTop)
        {
            // the folder itself and its empty folders go into the backup too (a revert makes them again)
            backupMade = TryCreateBackupFolder(backupBase);
            foreach (var folder in folders.Where(folder => Check(folder.Path, root) is null))
            {
                TryCreateBackupFolder(MachinePath.Combine(backupBase, MachinePath.Relative(folder.Path, top)));
            }
        }

        foreach (var entry in matches)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            if (IsElevatedJob && Check(entry.Path, root) is not null)
            {
                // the helper checks again right before it acts (a folder swapped for a link meanwhile)
                refused++;
                continue;
            }

            var intoBackup = decision.BackUp || split && intoBackupSet.Contains(entry);
            try
            {
                if (intoBackup)
                {
                    var target = MachinePath.Combine(backupBase, MachinePath.Relative(entry.Path, top));
                    CreateBackupFolder(MachinePath.GetParent(target)!);
                    Machine.Files.MoveFile(entry.Path, target);
                    bytes += entry.Length;
                    files++;
                    if (options.KeepWhole)
                    {
                        moved.Add((entry, target));
                    }
                }
                else
                {
                    Machine.Files.DeleteFile(entry.Path);
                    if (split)
                    {
                        directBytes += entry.Length;
                        directFiles++;
                    }
                    else
                    {
                        bytes += entry.Length;
                        files++;
                    }
                }

                if ((files + directFiles) % ReportEvery == 0)
                {
                    Report(entry.Path, files + directFiles, bytes + directBytes);
                    SaveProgress(pending, bytes, files, direct, directBytes, directFiles);
                }
            }
            catch (IOException)
            {
                inUse++;
            }
            catch (UnauthorizedAccessException)
            {
                denied++;
            }
        }

        var keptWhole = false;
        if (options.KeepWhole && moved.Count > 0 && (inUse > 0 || denied > 0 || cancelled))
        {
            // never half an app: what moved goes back, the bundle stays whole where it was
            foreach (var (entry, target) in Enumerable.Reverse(moved))
            {
                try
                {
                    Machine.Files.MoveFile(target, entry.Path);
                    bytes -= entry.Length;
                    files--;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Infrastructure.Log.Warning($"{entry.Path} could not go back from the backup: {exception.Message}");
                }
            }

            keptWhole = files == 0;
        }

        // what was reserved and did not go into the backup (in use, denied, cancelled) is free again
        Refund(backUp, (split ? intoBackupSet.Sum(entry => entry.Length) : decision.BackUp ? total : 0) - bytes);

        var topRemoved = false;
        if (keptWhole)
        {
            // nothing of it went: no folder of it goes either
        }
        else if (!cancelled && removeTop)
        {
            topRemoved = RemoveEmptyFolders(folders.Select(folder => folder.Path), top, root, includeTop: true, backUp ? backupBase : null, out foldersRemoved);
        }
        else if (!cancelled && removeEmptyFolders && emptied is not null)
        {
            // a rule: only the folders this run emptied, and only when they are older than the rule's age (a program's fresh working folder stays)
            var old = emptied.Where(pair => folderCutoff is not { } cutoff || pair.Value is { } created && created <= cutoff).Select(pair => pair.Key);
            RemoveEmptyFolders(old, top, root, includeTop: false, backUp ? backupBase : null, out foldersRemoved);
        }

        Report(top, files + directFiles, bytes + directBytes);
        var done = files > 0 || topRemoved || foldersRemoved > 0;
        var notes = new List<string>();
        if (done)
        {
            notes.Add(options.Message ?? (split ? null : decision.Note) ?? (backUp ? T("In der Sicherung.", "In the backup.") : T("Entfernt.", "Removed.")));
        }

        if (!removeTop && foldersRemoved > 0)
        {
            notes.Add(F("{0} entfernt.", "{0} removed.", GermanText.Count(foldersRemoved, T("leerer Ordner", "empty folder"), T("leere Ordner", "empty folders"))));
        }

        if (inUse > 0)
        {
            notes.Add(F("{0} in Verwendung übersprungen.", "{0} skipped (in use).", GermanText.Count(inUse, T("Datei", "file"), T("Dateien", "files"))));
        }

        if (denied > 0 && Machine.IsMacOS && MachinePath.GetExtension(top).Equals(".app", StringComparison.OrdinalIgnoreCase))
        {
            // macOS's App Management protects the contents of an app even from root: the person must allow it, a password does not help
            notes.Add(T("macOS hat das Ändern der App blockiert – ThixCleaner braucht „App-Verwaltung“ (Systemeinstellungen › Datenschutz & Sicherheit › App-Verwaltung).",
                "macOS blocked changing the app – ThixCleaner needs “App Management” (System Settings › Privacy & Security › App Management)."));
        }
        else if (denied > 0 || unreadable() > 0)
        {
            notes.Add(T("Teile brauchen Administratorrechte und wurden übersprungen.", "Some parts need administrator rights and were skipped."));
        }

        if (keptWhole)
        {
            notes.Add(T("Nichts davon entfernt – eine App wird nur ganz entfernt.", "Nothing of it removed – an app is only removed as a whole."));
        }

        if (refused > 0)
        {
            notes.Add(F("{0} geschützt oder ausgenommen ({1})", "{0} protected or excluded ({1})", GermanText.Count(refused, T("Datei", "file"), T("Dateien", "files")), firstRefusal));
        }

        if (direct is not null && directFiles > 0)
        {
            notes.Add(F("{0} ({1}) passten nicht mehr in die Sicherung und gingen ohne sie.", "{0} ({1}) no longer fit into the backup and went without it.",
                GermanText.Count(directFiles, T("Datei", "file"), T("Dateien", "files")), GermanText.Size(directBytes)));
        }

        if (!done && matches.Count == 0 && refused == 0 && notes.Count == 0)
        {
            notes.Add(T("Nichts zu entfernen.", "Nothing to remove."));
        }

        // the backed-up part is revertible as long as something is in the backup: the files, or the folder itself (an empty folder)
        var inBackup = backUp && (files > 0 || foldersRemoved > 0 || topRemoved && backupMade);
        var final = item with
        {
            Outcome = done ? RunItemOutcome.Removed : RunItemOutcome.Skipped,
            Bytes = bytes,
            FileCount = files,
            BackedUp = inBackup,
            Revertible = inBackup,
            BackupPath = inBackup ? relativeBase : "",
            Message = string.Join(" ", notes) + (cancelled ? T(" Abgebrochen.", " Cancelled.") : ""),
        };
        if (backUp && done && !inBackup)
        {
            final = final with { Message = final.Message + T(" Die Sicherung des Ordners ließ sich nicht anlegen – ohne Sicherung.", " The backup of the folder could not be made – without a backup.") };
        }

        if (owners is not null && !inBackup)
        {
            MacOwnership.Forget(backupBase);
        }

        var result = pending is null ? Add(final) : Replace(final);
        if (direct is not null)
        {
            Replace(direct with
            {
                Outcome = directFiles > 0 ? RunItemOutcome.Removed : RunItemOutcome.Skipped,
                Bytes = directBytes,
                FileCount = directFiles,
                Message = directFiles > 0
                    ? F("Ohne Sicherung entfernt – {0} (der Rest dieses Ordners ist in der Sicherung).", "Removed without a backup – {0} (the rest of this folder is in the backup).", FullReason)
                    : T("In Verwendung übersprungen.", "Skipped (in use)."),
            });
        }

        if (cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return result;
    }

    /// <summary>The text of an item recorded before its files move; <see cref="BackupService.CloseInterruptedRuns"/> finds it after a crash.</summary>
    internal const string PendingMessage = "Wird entfernt …";

    private const string PendingMessageEnglish = "Being removed …";

    private static string PendingText => T(PendingMessage, PendingMessageEnglish);

    /// <summary>Whether a stored message is <see cref="PendingMessage"/> – in either language (the run may have been made by the program in the other one).</summary>
    internal static bool IsPending(string message) => message is PendingMessage or PendingMessageEnglish;

    /// <summary>The message of a rule's item that found nothing (German; stored with the item).</summary>
    public const string NothingToRemove = "Nichts zu entfernen.";

    private const string NothingToRemoveEnglish = "Nothing to remove.";

    /// <summary>Whether a message is <see cref="NothingToRemove"/> – in either language (a stored item may come from the program in the other one).</summary>
    public static bool IsNothingToRemove(string message) => message is NothingToRemove or NothingToRemoveEnglish;

    /// <summary>The folders a rule's files lie in (up to the root, which stays) with the time they were made – read before anything moves.</summary>
    private static Dictionary<string, DateTimeOffset?> FolderTimes(IEnumerable<FileEntry> files, string top)
    {
        var folders = new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            for (var folder = MachinePath.GetParent(file.Path); folder is not null && MachinePath.IsInside(folder, top); folder = MachinePath.GetParent(folder))
            {
                if (folders.ContainsKey(folder))
                {
                    break;
                }

                FileEntry? entry;
                try
                {
                    entry = Machine.Files.Info(folder);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    entry = null;
                }

                // a folder is as old as the newer of its creation and the time it was written before this run
                folders[folder] = entry is { Kind: FileEntryKind.Folder } ? FileRules.AgeTime(entry) : null;
            }
        }

        return folders;
    }

    /// <summary>
    /// Removes the empty folders among <paramref name="candidates"/> (deepest first), the top itself only when asked; each one that goes is made in
    /// the backup (<paramref name="backupBase"/>) so a revert makes it again. True when the top went.
    /// </summary>
    private bool RemoveEmptyFolders(IEnumerable<string> candidates, string top, string root, bool includeTop, string? backupBase, out int removed)
    {
        removed = 0;
        foreach (var folder in candidates.OrderByDescending(path => path.Length))
        {
            if (Check(folder, root) is not null || !Machine.Files.DeleteEmptyFolder(folder))
            {
                continue;
            }

            removed++;
            if (backupBase is not null)
            {
                TryCreateBackupFolder(MachinePath.Combine(backupBase, MachinePath.Relative(folder, top)));
            }
        }

        return includeTop && Check(top, root) is null && Machine.Files.DeleteEmptyFolder(top);
    }

    /// <summary>The safety check of this session (the helper never trusts what it learned before: no remembered folders there).</summary>
    private string? Check(string path, string root) => SafetyGuard.Check(path, root, _rules, IsElevatedJob ? null : _checkedFolders);

    /// <summary>Takes <paramref name="bytes"/> from the budget when they still fit.</summary>
    private bool TryReserve(long bytes)
    {
        if (Interlocked.Add(ref _budget, -bytes) >= 0)
        {
            return true;
        }

        Interlocked.Add(ref _budget, bytes);
        return false;
    }

    /// <summary>The bytes and files moved so far into the items recorded before the moves (database at once).</summary>
    private void SaveProgress(RunItem? pending, long bytes, int files, RunItem? direct, long directBytes, int directFiles)
    {
        if (pending is not null)
        {
            Update(pending with { Bytes = bytes, FileCount = files });
        }

        if (direct is not null)
        {
            Update(direct with { Bytes = directBytes, FileCount = directFiles });
        }

        if (_persist)
        {
            SaveItems();
        }
        else
        {
            AppendPartial();
        }
    }

    /// <summary>A folder in the backup (with every missing folder above it): the helper remembers what it made and checks no link is on the way.</summary>
    private void CreateBackupFolder(string path)
    {
        if (!IsElevatedJob)
        {
            Machine.Files.CreateFolder(path);
            return;
        }

        var missing = new Stack<string>();
        for (var folder = path; folder is not null && MachinePath.IsInside(folder, BackupFolder); folder = MachinePath.GetParent(folder))
        {
            var entry = Machine.Files.Info(folder);
            if (entry is { Kind: FileEntryKind.Folder })
            {
                break;
            }

            if (entry is not null)
            {
                // a link (or a file) where the backup needs a folder: the helper never writes through it
                throw new UnauthorizedAccessException($"{folder} is no folder of the backup.");
            }

            missing.Push(folder);
        }

        EnsureNoLinkInBackup(path);
        Machine.Files.CreateFolder(path);
        lock (_gate)
        {
            _createdFolders.AddRange(missing);
        }

        EnsureNoLinkInBackup(path);
    }

    /// <summary>The helper writes only into real folders of the backup: no link between the backup folder and <paramref name="path"/>.</summary>
    private void EnsureNoLinkInBackup(string path)
    {
        for (var folder = MachinePath.GetParent(path); folder is not null && MachinePath.IsAtOrInside(folder, BackupFolder); folder = MachinePath.GetParent(folder))
        {
            if (Machine.Files.Info(folder) is { Kind: not FileEntryKind.Folder })
            {
                throw new UnauthorizedAccessException($"{folder} is no folder of the backup.");
            }
        }
    }

    private bool TryCreateBackupFolder(string path)
    {
        try
        {
            CreateBackupFolder(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The folders the helper made in the backup (macOS gives exactly these back to the user, nothing else).</summary>
    internal IReadOnlyList<string> CreatedFolders
    {
        get
        {
            lock (_gate)
            {
                return [.. _createdFolders];
            }
        }
    }

    private string? RootRefusal(string root)
    {
        FileEntry? entry;
        try
        {
            entry = Machine.Files.Info(root);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return NoAccess;
        }

        if (entry is { Kind: FileEntryKind.Link })
        {
            return F("„{0}“ ist eine Verknüpfung – Verknüpfungen werden nie verfolgt.", "“{0}” is a link – links are never followed.", root);
        }

        return SafetyGuard.ExclusionOf(root, _rules) is { } exclusion ? F("Ausgenommen ({0}).", "Excluded ({0}).", exclusion) : null;
    }

    /// <summary>The reason of a place that cannot even be looked at (missing rights, or macOS's full disk access).</summary>
    internal static string NoAccess => T("Kein Zugriff – Administratorrechte oder (macOS) „Festplattenvollzugriff“ nötig.",
        "No access – administrator rights or (macOS) “Full Disk Access” needed.");

    /// <summary>The entry at the path; a place that may not be looked at is <paramref name="denied"/>.</summary>
    private static FileEntry? InfoOf(string path, out bool denied)
    {
        denied = false;
        try
        {
            return Machine.Files.Info(path);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            denied = true;
            return null;
        }
    }

    private static string? RegistryRefusal(string key, string valueName, bool isKey)
    {
        if (!Machine.IsWindows)
        {
            return T("Die Registry gibt es nur unter Windows.", "The registry exists only on Windows.");
        }

        return isKey ? SafetyGuard.CheckRegistryKey(key) : SafetyGuard.CheckRegistryValue(key, valueName);
    }

    /// <summary>
    /// A registry change that happened: the item with its data. A change at a place of the features made with administrator rights (the helper, or
    /// the app run as administrator) gets its receipt (<see cref="HelperReceipts"/>) – only such a change goes back there as administrator.
    /// </summary>
    private RunItem RegistryDone(RunItem item, bool backUp, long bytes, RegistryItemData data, string message)
    {
        if ((IsElevatedJob || Machine.IsElevated) && ElevationService.IsFeaturePlace(data.Key))
        {
            HelperReceipts.Record(data);
        }

        return item with
        {
            Outcome = RunItemOutcome.Removed,
            Bytes = bytes,
            BackedUp = backUp,
            Revertible = backUp,
            Data = JsonSerializer.Serialize(data, CleanerStore.Json),
            Message = message,
        };
    }

    private static string ValueLocation(string key, string valueName) => $"{RegistryPathOrRaw(key)}\\{(valueName.Length == 0 ? "(Standard)" : valueName)}";

    private static string RegistryPathOrRaw(string key)
    {
        try
        {
            return RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return key;
        }
    }

    private RunItem NewItem(RunItemKind kind, string location, ItemOptions options)
    {
        var now = AppClock.Stamp();
        return new RunItem
        {
            RunId = RunId,
            Kind = kind,
            CleanerId = options.CleanerId,
            Location = location,
            Data = options.Data ?? "",
            CreateDate = now,
            UpdateDate = now,
            SyncState = SyncState.LocalOnly,
        };
    }

    private static RunItem Skipped(RunItem item, string reason) => item with { Outcome = RunItemOutcome.Skipped, Message = reason, BackedUp = false, Revertible = false };

    private static string ReasonOf(Exception exception) => exception switch
    {
        IncompleteSnapshotException => exception.Message,
        UnauthorizedAccessException or System.Security.SecurityException => T("Administratorrechte nötig.", "Administrator rights needed."),
        FileNotFoundException or DirectoryNotFoundException => T("Nicht mehr vorhanden.", "No longer there."),
        _ => F("In Verwendung oder gesperrt – übersprungen ({0}).", "In use or locked – skipped ({0}).", Shorten(exception.Message)),
    };

    private static string Shorten(string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 200 ? line[..200] + " …" : line;
    }

    /// <summary>Records an item: into the protocol and – at once, so a crash loses nothing – into the database; the journal every few items.</summary>
    private RunItem Add(RunItem item, bool log = true)
    {
        bool journal;
        lock (_gate)
        {
            _items.Add(item);
            _unsaved.Add(item.Id);
            journal = _items.Count - _journalCount >= JournalEvery;
        }

        if (log)
        {
            Log(LineOf(item));
        }

        Persist(journal);
        return item;
    }

    /// <summary>The final state of an item recorded before its work (<see cref="RemoveTree"/>): replaced, written into the protocol and the database.</summary>
    private RunItem Replace(RunItem item)
    {
        var updated = Update(item);
        Log(LineOf(updated));
        Persist(journal: false);
        return updated;
    }

    /// <summary>The unsaved items go into the database (the helper: into its partial result), the journal when it is due.</summary>
    private void Persist(bool journal)
    {
        if (!_persist)
        {
            AppendPartial();
            return;
        }

        SaveItems();
        if (journal)
        {
            WriteJournal();
        }
    }

    /// <summary>The helper's items so far, next to its job (read when it ends without a result).</summary>
    private void AppendPartial()
    {
        if (PartialFile is null)
        {
            return;
        }

        try
        {
            Machine.Files.WriteAllText(PartialFile, JsonSerializer.Serialize(Items, JournalJson));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The partial result of the helper could not be written: {exception.Message}");
        }
    }

    private void Report(string location, int files, long bytes) => _start.Progress?.Report(new RunProgress(location, files, bytes));

    private void EnsureOpen()
    {
        if (_completed)
        {
            throw new InvalidOperationException("The run is complete.");
        }
    }

    /// <summary>The items not in the database yet go there.</summary>
    private void SaveItems()
    {
        List<RunItem> unsaved;
        lock (_gate)
        {
            unsaved = _items.Where(item => _unsaved.Contains(item.Id)).ToList();
            _unsaved.Clear();
        }

        if (unsaved.Count == 0)
        {
            return;
        }

        try
        {
            CleanerStore.SaveItems(unsaved);
        }
        catch (Microsoft.Data.Sqlite.SqliteException exception)
        {
            // a full disk or a locked database: the items stay in memory (saved again later) and go into the journal now
            Infrastructure.Log.Warning($"The items of run {RunId} could not be saved: {exception.Message}");
            lock (_gate)
            {
                _unsaved.UnionWith(unsaved.Select(item => item.Id));
            }

            WriteJournal();
        }
    }

    /// <summary>The finished run (it goes to the cloud) with the rest of its items.</summary>
    private void Save(SyncState state)
    {
        List<RunItem> unsaved;
        lock (_gate)
        {
            unsaved = _items.Where(item => _unsaved.Contains(item.Id)).ToList();
            _unsaved.Clear();
        }

        CleanerStore.InTransaction(() =>
        {
            CleanerStore.Save(Run, state);
            CleanerStore.SaveItems(unsaved);
        });
    }

    /// <summary>journal.json (the run and every item) and registry.reg (every registry value and key of the run, as before).</summary>
    internal void WriteJournal()
    {
        var items = Items;
        lock (_gate)
        {
            _journalCount = items.Count;
        }

        try
        {
            var journal = new BackupJournal { Run = Run, Items = [.. items] };
            Machine.Files.WriteAllText(MachinePath.Combine(BackupFolder, "journal.json"), JsonSerializer.Serialize(journal, JournalJson));
            WriteRegistryFile(BackupFolder, items);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The journal of run {RunId} could not be written: {exception.Message}");
        }
    }

    /// <summary>registry.reg of a backup folder from the registry items that are in the backup (nothing is written without any).</summary>
    internal static void WriteRegistryFile(string backupFolder, IEnumerable<RunItem> items)
    {
        var keys = new List<RegistryKeySnapshot>();
        var values = new List<(string Key, RegistryValue Value)>();
        foreach (var item in items.Where(item => item is { BackedUp: true, Revertible: true } && item.Data.Length > 0))
        {
            if (DataOf(item) is not { } data)
            {
                continue;
            }

            if (data.KeyBefore is { } key)
            {
                keys.Add(key);
            }
            else if (data.Before is { } before)
            {
                values.Add((data.Key, before));
            }
        }

        if (keys.Count + values.Count > 0)
        {
            Machine.Files.WriteAllBytes(MachinePath.Combine(backupFolder, "registry.reg"), RegistrySnapshots.RegFileBytes(RegistrySnapshots.ToRegFile(keys, values)));
        }
    }

    /// <summary>The registry data of an item (null when it has none).</summary>
    internal static RegistryItemData? DataOf(RunItem item)
    {
        if (item.Data.Length == 0 || item.Kind is not (RunItemKind.RegistryValue or RunItemKind.RegistryKey or RunItemKind.StartupEntry or RunItemKind.Program))
        {
            return null;
        }

        try
        {
            var data = JsonSerializer.Deserialize<RegistryItemData>(item.Data, CleanerStore.Json);
            return data is { Key.Length: > 0 } && (data.Before is not null || data.After is not null || data.KeyBefore is not null) ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The item changed a setting instead of removing something: a macOS preference, a value of a tweak (written or deleted), a registry value
    /// written with new data – "Geändert" in Verlauf and the protocol, never "Entfernt".
    /// </summary>
    public static bool IsChange(RunItem item) =>
        item.Kind == RunItemKind.Preference || item.CleanerId.StartsWith(TweakDefinition.CleanerPrefix, StringComparison.Ordinal)
                                            || DataOf(item) is { After: not null, KeyBefore: null };

    private static string LineOf(RunItem item)
    {
        var what = item.Outcome switch
        {
            RunItemOutcome.Removed when IsChange(item) => item.BackedUp ? "Gesichert und geändert" : "Geändert",
            RunItemOutcome.Removed => item.BackedUp ? "Gesichert und entfernt" : "Entfernt",
            RunItemOutcome.Skipped => "Übersprungen",
            RunItemOutcome.Failed => "Fehlgeschlagen",
            RunItemOutcome.Restored => "Wiederhergestellt",
            _ => "Nicht wiederhergestellt",
        };
        var size = item.Bytes > 0 ? $" ({GermanText.Size(item.Bytes)}{(item.FileCount > 1 ? ", " + GermanText.Count(item.FileCount, "Datei", "Dateien") : "")})" : "";
        return $"{what}: {item.Location}{size}{(item.Message.Length > 0 ? " – " + item.Message : "")}";
    }

    private static string SummaryOf(CleanRun run, int removedCount)
    {
        if (run.Outcome == RunOutcome.Cancelled && removedCount == 0)
        {
            return T("Abgebrochen – nichts entfernt", "Cancelled – nothing removed");
        }

        var parts = new List<string>
        {
            removedCount == 0 ? T("Nichts entfernt", "Nothing removed")
            : run.RemovedBytes > 0 ? F("{0} bereinigt", "{0} cleaned", GermanText.Size(run.RemovedBytes)) : T("Bereinigt", "Cleaned"),
        };
        if (removedCount > 0)
        {
            parts.Add(GermanText.Count(removedCount, T("Element", "item"), T("Elemente", "items")));
        }

        if (run.SkippedCount > 0)
        {
            parts.Add(F("{0} übersprungen", "{0} skipped", GermanText.Count(run.SkippedCount)));
        }

        if (run.FailedCount > 0)
        {
            parts.Add(F("{0} fehlgeschlagen", "{0} failed", GermanText.Count(run.FailedCount)));
        }

        if (run.Outcome == RunOutcome.Cancelled)
        {
            parts.Add(T("abgebrochen", "cancelled"));
        }

        return string.Join(" · ", parts);
    }
}
