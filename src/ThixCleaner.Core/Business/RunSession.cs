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
        if (SafetyGuard.Check(path, root, _rules, _checkedFolders) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        var entry = Machine.Files.Info(path);
        if (entry is null)
        {
            return Add(Skipped(item, "Nicht mehr vorhanden."));
        }

        if (entry.IsFolder)
        {
            return RemoveFolder(path, root, options);
        }

        var (backUp, note, skip) = Decide(entry.Length, options.Recreatable);
        if (skip is not null)
        {
            return Add(Skipped(item with { Bytes = entry.Length, FileCount = 1 }, skip));
        }

        var relative = $"items/{item.Id:N}/{entry.Name}";
        try
        {
            if (backUp)
            {
                var target = MachinePath.Combine(BackupFolder, relative);
                Machine.Files.CreateFolder(MachinePath.GetParent(target)!);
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
            Message = options.Message ?? note ?? (entry.IsLink ? "Verknüpfung entfernt (in der Sicherung)." : "In der Sicherung."),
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
        if (SafetyGuard.Check(path, root, _rules, _checkedFolders) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        var entry = Machine.Files.Info(path);
        if (entry is null)
        {
            return Add(Skipped(item, "Nicht mehr vorhanden."));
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
        return RemoveTree(item, root, root, candidates, removeTop: false, rule.RemoveEmptyFolders, options, () => unreadable, cancellationToken);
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
        if (SafetyGuard.Check(path, root, _rules, _checkedFolders) is { } refusal)
        {
            return Add(Skipped(item, refusal));
        }

        if (Machine.Files.Info(path) is not { Kind: FileEntryKind.File } entry)
        {
            return Add(Skipped(item, "Nicht mehr vorhanden."));
        }

        var (backUp, note, skip) = Decide(entry.Length, recreatable: false);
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
                Machine.Files.CreateFolder(MachinePath.GetParent(target)!);
                Machine.Files.CopyFile(path, target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Refund(true, entry.Length);
                return Add(Skipped(item, ReasonOf(exception)));
            }
        }

        return Add(item with
        {
            Outcome = RunItemOutcome.Removed,
            BackedUp = backUp,
            Revertible = backUp,
            BackupPath = backUp ? relative : "",
            Message = options.Message ?? note ?? "Datenbank gesichert.",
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

        var before = Machine.Registry.GetValue(key, valueName);
        if (before is null)
        {
            return Add(Skipped(item, "Nicht mehr vorhanden."));
        }

        var (backUp, note, skip) = Decide(before.ByteSize, recreatable: false);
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
            options.Message ?? note ?? "Entfernt (in der Sicherung und in registry.reg)."));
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

        var before = Machine.Registry.GetValue(key, value.Name);
        var size = before?.ByteSize ?? value.ByteSize;
        var (backUp, note, skip) = Decide(size, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        try
        {
            Machine.Registry.SetValue(key, value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Refund(backUp, size);
            return Add(Skipped(item, ReasonOf(exception)));
        }

        var data = new RegistryItemData { Key = RegistryPath.Normalize(key), ValueName = value.Name, Before = before, After = value };
        return Add(RegistryDone(item, backUp, 0, data, options.Message ?? note ?? "Geändert (der Wert davor ist in der Sicherung)."));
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

        var snapshot = RegistrySnapshots.Take(Machine.Registry, key);
        if (snapshot is null)
        {
            return Add(Skipped(item, "Nicht mehr vorhanden."));
        }

        var (backUp, note, skip) = Decide(snapshot.ByteSize, recreatable: false);
        if (skip is not null)
        {
            return Add(Skipped(item, skip));
        }

        try
        {
            Machine.Registry.DeleteKey(key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Refund(backUp, snapshot.ByteSize);
            return Add(Skipped(item, ReasonOf(exception)));
        }

        return Add(RegistryDone(item, backUp, snapshot.ByteSize, new RegistryItemData { Key = snapshot.Key, KeyBefore = snapshot },
            options.Message ?? note ?? $"Entfernt mit {GermanText.Count(snapshot.ValueCount, "Wert", "Werten")} (in der Sicherung und in registry.reg)."));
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
            Message = result.Succeeded ? options.Message ?? "Ausgeführt." : $"Fehlgeschlagen: {Shorten(result.Message)}",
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
                $"{program} ist nicht vorhanden."));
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
            Machine.Files.AppendAllText(MachinePath.Combine(BackupFolder, "log.txt"), $"{GermanText.Stamp(AppClock.Now)}  {text}{Environment.NewLine}");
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
        var removed = items.Where(item => item.Outcome == RunItemOutcome.Removed).ToList();
        var countable = removed.Where(item => item.Kind != RunItemKind.Command).ToList();
        var skipped = items.Count(item => item.Outcome == RunItemOutcome.Skipped);
        var failed = items.Count(item => item.Outcome == RunItemOutcome.Failed);
        var removedBytes = removed.Sum(item => item.Bytes);
        var backedUpBytes = removed.Where(item => item.BackedUp).Sum(item => item.Bytes);
        var anyBackup = removed.Any(item => item.BackedUp);
        var state = countable.Count == 0 ? (anyBackup ? BackupState.Backed : BackupState.None)
            : countable.All(item => item.BackedUp) ? BackupState.Backed
            : countable.Any(item => item.BackedUp) ? BackupState.Partial
            : BackupState.None;
        var finished = AppClock.Stamp();
        Run = Run with
        {
            FinishedAt = finished,
            ItemCount = items.Count,
            SkippedCount = skipped,
            FailedCount = failed,
            RemovedBytes = removedBytes,
            BackedUpBytes = backedUpBytes,
            BackupState = state,
            BackupExpiresAt = anyBackup ? finished.AddDays(_retentionDays) : null,
            Outcome = outcome ?? (failed > 0 ? RunOutcome.CompletedWithErrors : RunOutcome.Completed),
            UpdateDate = finished,
        };
        Run = Run with { Summary = summary ?? SummaryOf(Run, removed.Count) };
        Log($"Ende: {Run.Summary}");
        WriteJournal();
        if (_persist)
        {
            Save(SyncState.Pending);
            BackupService.Finished(this);
        }

        return Run;
    }

    // ---- The elevated helper --------------------------------------------------------------------------------------

    /// <summary>The session of the elevated helper: the job's run, backup folder, mode, budget and exclusions; no database.</summary>
    internal static RunSession ForJob(ElevationJob job)
    {
        var run = new CleanRun { Id = job.RunId, StartedAt = AppClock.Stamp(), Outcome = RunOutcome.Running };
        var start = new RunStart(RunKind.Clean) { AllowWithoutBackup = job.AllowWithoutBackup, ExcludePatterns = job.ExcludePatterns };
        return new RunSession(run, job.BackupFolder, start, job.Mode, job.BackupBudget, retentionDays: 0,
            new RemovalRules(job.Exclusions, job.ExcludePatterns), persist: false, job.RecreatableWithoutBackup);
    }

    /// <summary>The job for the elevated helper, with this session's backup folder, mode, budget and exclusions.</summary>
    internal ElevationJob NewJob(IEnumerable<JobOperation> operations) => new()
    {
        RunId = RunId,
        BackupFolder = BackupFolder,
        Mode = Mode,
        BackupBudget = BackupBudgetLeft,
        AllowWithoutBackup = _start.AllowWithoutBackup,
        RecreatableWithoutBackup = _recreatableWithoutBackup,
        Exclusions = [.. _rules.Exclusions],
        ExcludePatterns = [.. _rules.ExcludePatterns],
        Operations = [.. operations],
        OwnerUserId = Machine.IsMacOS && Machine.IsThisComputer ? ElevationCheck.CurrentUserId() : null,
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
    private (bool BackUp, string? Note, string? Skip) Decide(long bytes, bool recreatable)
    {
        if (Mode == BackupMode.None)
        {
            return (false, "Ohne Sicherung entfernt (Einstellung „Nichts sichern“).", null);
        }

        if (Mode == BackupMode.Important && recreatable)
        {
            return (false, "Ohne Sicherung entfernt – entsteht von selbst neu.", null);
        }

        if (recreatable && _recreatableWithoutBackup && !AccessPolicy.IsBackupRequired)
        {
            return (false, "Ohne Sicherung entfernt – entsteht von selbst neu (Platz der Sicherung).", null);
        }

        if (Interlocked.Add(ref _budget, -bytes) >= 0)
        {
            return (true, null, null);
        }

        Interlocked.Add(ref _budget, bytes);
        if (!AccessPolicy.IsBackupRequired && (recreatable || _start.AllowWithoutBackup))
        {
            return (false, "Ohne Sicherung entfernt – die Grenze der Sicherung war erreicht.", null);
        }

        return (false, null, $"Nicht entfernt: die Sicherung hätte die Grenze von {GermanText.Size(_limit)} überschritten.");
    }

    private void Refund(bool backedUp, long bytes)
    {
        if (backedUp)
        {
            Interlocked.Add(ref _budget, bytes);
        }
    }

    /// <summary>The removal of a tree, file by file: collect (safety per entry), decide the backup for all of it, move or delete, empty folders.</summary>
    private RunItem RemoveTree(RunItem item, string top, string root, IEnumerable<FileEntry> candidates, bool removeTop, bool removeEmptyFolders,
        ItemOptions options, Func<int> unreadable, CancellationToken cancellationToken)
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

                if (SafetyGuard.Check(entry.Path, root, _rules, _checkedFolders) is { } refusal)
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
            Add(Skipped(item, "Abgebrochen."));
            throw;
        }

        var total = matches.Sum(entry => entry.Length);
        var (backUp, note, skip) = Decide(total, options.Recreatable);
        if (skip is not null)
        {
            return Add(Skipped(item with { Bytes = total, FileCount = matches.Count }, skip));
        }

        var name = MachinePath.GetFileName(top);
        var relativeBase = $"items/{item.Id:N}/{name}";
        var backupBase = MachinePath.Combine(BackupFolder, relativeBase);
        long bytes = 0;
        int files = 0, inUse = 0, denied = 0;
        var cancelled = false;
        if (backUp && removeTop)
        {
            // the empty folders of a removed folder go into the backup too (a revert makes them again)
            foreach (var folder in folders.Where(folder => SafetyGuard.Check(folder.Path, root, _rules, _checkedFolders) is null))
            {
                TryCreateFolder(MachinePath.Combine(backupBase, MachinePath.Relative(folder.Path, top)));
            }
        }

        foreach (var entry in matches)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            try
            {
                if (backUp)
                {
                    var target = MachinePath.Combine(backupBase, MachinePath.Relative(entry.Path, top));
                    Machine.Files.CreateFolder(MachinePath.GetParent(target)!);
                    Machine.Files.MoveFile(entry.Path, target);
                }
                else
                {
                    Machine.Files.DeleteFile(entry.Path);
                }

                bytes += entry.Length;
                files++;
                if (files % ReportEvery == 0)
                {
                    Report(entry.Path, files, bytes);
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

        Refund(backUp, total - bytes);
        var topRemoved = false;
        if (!cancelled && (removeEmptyFolders || removeTop))
        {
            topRemoved = RemoveEmptyFolders(top, root, removeTop, folders);
        }

        Report(top, files, bytes);
        var done = files > 0 || topRemoved;
        var notes = new List<string>();
        if (done)
        {
            notes.Add(options.Message ?? note ?? "In der Sicherung.");
        }

        if (inUse > 0)
        {
            notes.Add($"{GermanText.Count(inUse, "Datei", "Dateien")} in Verwendung übersprungen.");
        }

        if (denied > 0 || unreadable() > 0)
        {
            notes.Add("Teile brauchen Administratorrechte und wurden übersprungen.");
        }

        if (refused > 0)
        {
            notes.Add($"{GermanText.Count(refused, "Datei", "Dateien")} geschützt oder ausgenommen ({firstRefusal})");
        }

        if (!done && matches.Count == 0 && refused == 0 && notes.Count == 0)
        {
            notes.Add("Nichts zu entfernen.");
        }

        var result = Add(item with
        {
            Outcome = done ? RunItemOutcome.Removed : RunItemOutcome.Skipped,
            Bytes = bytes,
            FileCount = files,
            BackedUp = backUp && done,
            Revertible = backUp && done,
            BackupPath = backUp && done ? relativeBase : "",
            Message = string.Join(" ", notes) + (cancelled ? " Abgebrochen." : ""),
        });
        if (cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return result;
    }

    /// <summary>Removes the empty folders below <paramref name="top"/> (deepest first), the top itself only when asked; true when the top went.</summary>
    private bool RemoveEmptyFolders(string top, string root, bool includeTop, List<FileEntry> knownFolders)
    {
        // a removed folder listed its folders already; the matches of a rule are files only: list the folders now
        var folders = knownFolders.Count > 0
            ? knownFolders.Select(folder => folder.Path).ToList()
            : Machine.Files.Enumerate(top, recursive: true).Where(entry => entry.IsFolder).Select(entry => entry.Path).ToList();
        foreach (var folder in folders.OrderByDescending(path => path.Length))
        {
            if (SafetyGuard.Check(folder, root, _rules, _checkedFolders) is null)
            {
                Machine.Files.DeleteEmptyFolder(folder);
            }
        }

        return includeTop && SafetyGuard.Check(top, root, _rules, _checkedFolders) is null && Machine.Files.DeleteEmptyFolder(top);
    }

    private static void TryCreateFolder(string path)
    {
        try
        {
            Machine.Files.CreateFolder(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string? RootRefusal(string root)
    {
        if (Machine.Files.Info(root) is { Kind: FileEntryKind.Link })
        {
            return $"„{root}“ ist eine Verknüpfung – Verknüpfungen werden nie verfolgt.";
        }

        return SafetyGuard.ExclusionOf(root, _rules) is { } exclusion ? $"Ausgenommen ({exclusion})." : null;
    }

    private static string? RegistryRefusal(string key, string valueName, bool isKey)
    {
        if (!Machine.IsWindows)
        {
            return "Die Registry gibt es nur unter Windows.";
        }

        return isKey ? SafetyGuard.CheckRegistryKey(key) : SafetyGuard.CheckRegistryValue(key, valueName);
    }

    private static RunItem RegistryDone(RunItem item, bool backUp, long bytes, RegistryItemData data, string message) => item with
    {
        Outcome = RunItemOutcome.Removed,
        Bytes = bytes,
        BackedUp = backUp,
        Revertible = backUp,
        Data = JsonSerializer.Serialize(data, CleanerStore.Json),
        Message = message,
    };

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
        UnauthorizedAccessException or System.Security.SecurityException => "Administratorrechte nötig.",
        FileNotFoundException or DirectoryNotFoundException => "Nicht mehr vorhanden.",
        _ => $"In Verwendung oder gesperrt – übersprungen ({Shorten(exception.Message)}).",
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

        if (_persist)
        {
            SaveItems();
            if (journal)
            {
                WriteJournal();
            }
        }

        return item;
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

        if (unsaved.Count > 0)
        {
            CleanerStore.SaveItems(unsaved);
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
            Machine.Files.WriteAllText(MachinePath.Combine(backupFolder, "registry.reg"), RegistrySnapshots.ToRegFile(keys, values));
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

    private static string LineOf(RunItem item)
    {
        var what = item.Outcome switch
        {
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
            return "Abgebrochen – nichts entfernt";
        }

        var parts = new List<string>
        {
            removedCount == 0 ? "Nichts entfernt" : run.RemovedBytes > 0 ? $"{GermanText.Size(run.RemovedBytes)} bereinigt" : "Bereinigt",
        };
        if (removedCount > 0)
        {
            parts.Add(GermanText.Count(removedCount, "Element", "Elemente"));
        }

        if (run.SkippedCount > 0)
        {
            parts.Add($"{GermanText.Count(run.SkippedCount)} übersprungen");
        }

        if (run.FailedCount > 0)
        {
            parts.Add($"{GermanText.Count(run.FailedCount)} fehlgeschlagen");
        }

        if (run.Outcome == RunOutcome.Cancelled)
        {
            parts.Add("abgebrochen");
        }

        return string.Join(" · ", parts);
    }
}
