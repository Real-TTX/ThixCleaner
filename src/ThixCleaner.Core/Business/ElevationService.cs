using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Core.Platform.Windows;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The elevated helper run (docs/DESIGN.md › Elevation). The app runs as the user; what needs administrator rights (Windows temp, Windows Update
/// downloads, system error reports, HKLM fixes, machine-wide startup entries …) is prepared as a job of primitive operations
/// (<see cref="ElevationJob"/>, built with <see cref="CreateJob"/>) and executed by "ThixCleaner --elevated-job &lt;job.json&gt; &lt;sha256&gt;" started
/// with runas (UAC) on Windows and osascript "with administrator privileges" on macOS. The helper executes the operations through a
/// <see cref="RunSession"/> into the same backup folder and writes its items next to the job; this process merges them into the run
/// (<see cref="RunElevatedAsync"/>). A declined prompt skips every operation with "Administratorrechte abgelehnt".
///
/// The helper trusts nothing it reads: the hash in its arguments must match the job file (no swap after the prompt), the backup folder must lie in
/// a folder "backups", every path still passes <see cref="SafetyGuard"/> (checked again right before each move, nothing remembered), a rule is the
/// catalog's own rule of an administrator cleaner with a root the helper resolves itself, a registry key must be one of the places the features
/// change (<see cref="IsJobRegistryKey"/>), and a command is one of <see cref="AllowedCommands"/> – a fixed program with fixed arguments.
/// The helper writes its items as they happen (&lt;job&gt;.partial.json) and stops between operations when &lt;job&gt;.cancel appears.
/// </summary>
public static class ElevationService
{
    public const string JobArgument = "--elevated-job";

    private static readonly JsonSerializerOptions JobJson = CleanerStore.ReadableJson;

    /// <summary>The commands a job may run with administrator rights: the program (its file name) with exactly these arguments, and where it lies.</summary>
    public static IReadOnlyList<(string Name, string[] Arguments, Func<string> Program)> AllowedCommands { get; } =
    [
        ("ipconfig", ["/flushdns"], () => Machine.Paths[KnownFolder.System] is { } system ? MachinePath.Combine(system, "ipconfig.exe") : "ipconfig"),
        ("dscacheutil", ["-flushcache"], () => "/usr/bin/dscacheutil"),
        ("killall", ["-HUP", "mDNSResponder"], () => "/usr/bin/killall"),
    ];

    /// <summary>The keys below which the helper changes the registry (HKLM, both views): what the registry fix, the startup and the programs change.</summary>
    private static readonly string[] JobRegistryPlaces =
    [
        "Run", "RunOnce", "App Paths", "Uninstall", "SharedDLLs", @"Explorer\StartupApproved",
    ];

    /// <summary>
    /// Which feature changes which of those places (the cleaner id of its items): the startup manager the Run and RunOnce values and their
    /// StartupApproved state, the registry fix each kind its own place, the programs the uninstall entries. A job or an item of another id
    /// (a tweak's, a forged one) changes nothing there.
    /// </summary>
    private static readonly (string CleanerId, string[] Places)[] FeaturePlaces =
    [
        (StartupService.CleanerId, ["Run", "RunOnce", @"Explorer\StartupApproved"]),
        (RegistryScanService.CleanerIdOf(RegistryIssueType.InvalidStartupEntry), ["Run"]),
        (RegistryScanService.CleanerIdOf(RegistryIssueType.InvalidAppPath), ["App Paths"]),
        (RegistryScanService.CleanerIdOf(RegistryIssueType.ObsoleteUninstallEntry), ["Uninstall"]),
        (RegistryScanService.CleanerIdOf(RegistryIssueType.MissingSharedDll), ["SharedDLLs"]),
        (ProgramService.EntryCleanerId, ["Uninstall"]),
    ];

    /// <summary>Tests: the program the elevated run starts (default: this program).</summary>
    internal static string? ProgramPathForTests { get; set; }

    public static string ProgramPath => ProgramPathForTests ?? Environment.ProcessPath ?? "ThixCleaner";

    /// <summary>This process has administrator rights (then nothing needs the helper).</summary>
    public static bool IsElevated => Machine.IsElevated;

    /// <summary>A job for the session's run (its backup folder, mode, what is left of the backup budget, its exclusions) with the operations.</summary>
    public static ElevationJob CreateJob(RunSession session, IEnumerable<JobOperation> operations) => session.NewJob(operations);

    /// <summary>
    /// Runs the job elevated (the system asks the person) and takes its items into the session. Declined or failed: every operation becomes a skipped
    /// item with the reason. Returns what the helper reported.
    /// </summary>
    public static async Task<ElevationResult> RunElevatedAsync(RunSession session, ElevationJob job, CancellationToken cancellationToken = default)
    {
        // a cancel asks the helper to stop between operations; what it did until then is merged first, then the cancel goes on
        var result = await RunJobAsync(job, cancellationToken).ConfigureAwait(false);
        if (result.Completed)
        {
            session.Merge(result.Items);
            session.Log($"Mit Administratorrechten: {GermanText.Count(result.Items.Count, "Element", "Elemente")}.");
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        // the helper ended without a result: what it recorded as it went is in the run (counted from the backup), only the rest counts as failed
        session.Merge(BackupService.RecountPending(session.BackupFolder, result.Items));
        var reason = result.Declined ? T("Administratorrechte abgelehnt.", "Administrator rights declined.")
            : F("Mit Administratorrechten fehlgeschlagen: {0}", "Failed with administrator rights: {0}", result.Error);
        foreach (var operation in job.Operations.Where(operation => !result.Items.Any(item => Covers(item, operation))))
        {
            session.Skip(LocationOf(operation), reason, new ItemOptions { CleanerId = operation.CleanerId, Kind = operation.ItemKind ?? KindOf(operation) });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// Writes the job into the backup folder (jobs/), starts the helper elevated and reads its result – when it ended without one, the items it wrote as
    /// it went (&lt;job&gt;.partial.json). A cancel writes &lt;job&gt;.cancel and waits for the helper to stop.
    /// </summary>
    internal static async Task<ElevationResult> RunJobAsync(ElevationJob job, CancellationToken cancellationToken)
    {
        var jobFile = JobFileOf(job);
        var json = JsonSerializer.Serialize(job, JobJson);
        Machine.Files.WriteAllText(jobFile, json);
        ProcessResult started;
        using (cancellationToken.Register(() => TryWrite(CancelFileOf(jobFile), "cancel")))
        {
            started = await Machine.Commands.RunElevatedAsync(ProgramPath, [JobArgument, jobFile, HashOf(json)], cancellationToken).ConfigureAwait(false);
        }

        if (started.ExitCode == ICommandRunner.DeclinedExitCode)
        {
            return new ElevationResult { JobId = job.JobId, Declined = true, Error = T("Administratorrechte abgelehnt.", "Administrator rights declined.") };
        }

        var result = ReadResult(ResultFileOf(jobFile));
        if (result is { Completed: true })
        {
            return result;
        }

        var error = result?.Error is { Length: > 0 } written ? written
            : started.Message.Length > 0 ? started.Message
            : T("Der Hilfsprozess mit Administratorrechten hat kein Ergebnis geschrieben.", "The helper with administrator rights wrote no result.");
        return new ElevationResult { JobId = job.JobId, Error = error, Items = result?.Items is { Count: > 0 } items ? items : ReadPartial(jobFile) };
    }

    /// <summary>The items a helper wrote as it went (&lt;job&gt;.partial.json) – the record of a helper that ended without its result.</summary>
    internal static List<RunItem> ReadPartial(string jobFile)
    {
        var partial = PartialFileOf(jobFile);
        try
        {
            return Machine.Files.FileExists(partial) ? JsonSerializer.Deserialize<List<RunItem>>(Machine.Files.ReadAllText(partial), CleanerStore.Json) ?? [] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"The partial result of the elevated job could not be read: {exception.Message}");
            return [];
        }
    }

    internal static string JobFileOf(ElevationJob job) => MachinePath.Combine(job.BackupFolder, "jobs", $"{job.JobId:N}.json");

    internal static string PartialFileOf(ElevationJob job) => PartialFileOf(JobFileOf(job));

    private static string PartialFileOf(string jobFile) => jobFile[..^".json".Length] + ".partial.json";

    private static string CancelFileOf(string jobFile) => jobFile[..^".json".Length] + ".cancel";

    /// <summary>Whether an item of the helper is what an operation did (so a half-done job does not count it as failed too).</summary>
    private static bool Covers(RunItem item, JobOperation operation) =>
        item.CleanerId == operation.CleanerId && string.Equals(item.Location, LocationOf(operation), StringComparison.OrdinalIgnoreCase);

    private static void TryWrite(string path, string text)
    {
        try
        {
            Machine.Files.WriteAllText(path, text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"{path} could not be written: {exception.Message}");
        }
    }

    /// <summary>
    /// The entry of the helper ("--elevated-job &lt;job.json&gt; &lt;sha256&gt;", Program.Main): checks and executes the job and writes
    /// &lt;job&gt;.result.json next to it. Exit code 0 when a result was written.
    /// </summary>
    public static int ExecuteJobFile(string jobFile, string expectedHash)
    {
        // the helper never follows a junction a user made: the redirection guard of the system (Windows 11) and its own checks of every path
        RedirectionGuard.Enable();
        if (Machine.IsThisComputer)
        {
            PhysicalFileSystem.VerifyEveryPath = true;
            if (OperatingSystem.IsMacOS())
            {
                // root writes its log into the data folder of the user: through the checked descriptors as well
                Log.Append = (path, text) => Machine.Files.AppendAllText(path, text);
            }
        }

        if (!MachinePath.IsRooted(jobFile) || MachinePath.HasRelativeSegments(jobFile) || !jobFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            Log.Error($"The elevated job {jobFile} is no job file.");
            return 1;
        }

        var resultFile = ResultFileOf(jobFile);
        ElevationResult result;
        try
        {
            var json = Machine.Files.ReadAllText(jobFile);
            if (!string.Equals(HashOf(json), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(T("Der Auftrag wurde nach der Abfrage verändert – nichts ausgeführt.", "The job was changed after the prompt – nothing was done."));
            }

            var job = JsonSerializer.Deserialize<ElevationJob>(json, CleanerStore.Json) ?? throw new BusinessException(T("Der Auftrag ist leer.", "The job is empty."));
            EnsureValid(job, jobFile);
            result = Execute(job, CancelFileOf(jobFile));
        }
        catch (Exception exception)
        {
            // whatever happened, the helper leaves a result (with what it wrote as it went)
            Log.Error("The elevated job failed", exception);
            result = new ElevationResult { Error = exception.Message, Items = ReadPartial(jobFile) };
        }

        try
        {
            Machine.Files.WriteAllText(resultFile, JsonSerializer.Serialize(result, JobJson));
            return result.Completed ? 0 : 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("The result of the elevated job could not be written", exception);
            return 2;
        }
    }

    /// <summary>
    /// Executes the operations of a checked job through a session of its own (in the helper; tests in-process). It stops between operations when
    /// <paramref name="cancelFile"/> appears; on macOS exactly the folders it made go back to the user, whatever happens.
    /// </summary>
    internal static ElevationResult Execute(ElevationJob job, string? cancelFile = null)
    {
        var session = RunSession.ForJob(job);
        var restored = new List<RunItem>();
        try
        {
            foreach (var operation in job.Operations)
            {
                if (cancelFile is not null && Machine.Files.FileExists(cancelFile))
                {
                    session.Skip(LocationOf(operation), T("Abgebrochen.", "Cancelled."), new ItemOptions { CleanerId = operation.CleanerId, Kind = operation.ItemKind ?? KindOf(operation) });
                    continue;
                }

                try
                {
                    Execute(session, operation, restored);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or ArgumentException)
                {
                    session.Skip(LocationOf(operation), exception.Message, new ItemOptions { CleanerId = operation.CleanerId, Kind = operation.ItemKind ?? KindOf(operation) });
                }
            }
        }
        finally
        {
            GiveBackToOwner(job, session.CreatedFolders);
        }

        return new ElevationResult { JobId = job.JobId, Completed = true, Items = [.. session.Items, .. restored] };
    }

    /// <summary>
    /// The places the helper changes the registry in: HKLM below CurrentVersion's Run, RunOnce, App Paths, Uninstall, SharedDLLs and
    /// Explorer\StartupApproved (both views) – what the registry fix, the startup manager and the programs change –, and exactly the HKLM places of
    /// the tweak catalog (<see cref="TweakCatalog.IsElevatedPlace"/>). Nothing else, whatever a job says.
    /// </summary>
    public static bool IsJobRegistryKey(string key)
    {
        string normalized;
        try
        {
            normalized = RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return IsFeatureRegistryKey(normalized) || TweakCatalog.IsElevatedPlace(normalized);
    }

    /// <summary>The places of the registry fix, the startup manager and the programs (the tweaks' places are the catalog's own).</summary>
    private static bool IsFeatureRegistryKey(string normalized) => PlacesOf(JobRegistryPlaces).Any(place => RegistryPath.IsAtOrInside(normalized, place));

    /// <summary>Whether the key lies at a place of the registry fix, the startup manager or the programs (HKLM, both views).</summary>
    internal static bool IsFeaturePlace(string key)
    {
        try
        {
            return IsFeatureRegistryKey(RegistryPath.Normalize(key));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Whether the feature of the cleaner id changes the registry at this key (<see cref="FeaturePlaces"/>).</summary>
    private static bool IsPlaceOfFeature(string cleanerId, string normalized) =>
        FeaturePlaces.Any(feature => feature.CleanerId.Equals(cleanerId, StringComparison.Ordinal)
                                     && PlacesOf(feature.Places).Any(place => RegistryPath.IsAtOrInside(normalized, place)));

    private static IEnumerable<string> PlacesOf(IEnumerable<string> places) =>
        new[] { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion" }
            .SelectMany(version => places.Select(place => version + "\\" + place));

    /// <summary>
    /// A registry operation of a job: at a place of a feature only with the cleaner id of that feature, at a place that is the helper's only because
    /// of a tweak exactly what the catalog's tweak does (<see cref="TweakCatalog.AllowsElevated"/>: the key, the value name, the data).
    /// </summary>
    private static void EnsureOperationOfItsFeature(JobOperation operation)
    {
        var key = RegistryPath.Normalize(operation.Key);
        if (IsFeatureRegistryKey(key) ? !IsPlaceOfFeature(operation.CleanerId, key) : !TweakCatalog.AllowsElevated(operation))
        {
            throw new BusinessException(F("„{0}“ ändert der Hilfsprozess so nicht.", "The helper does not change “{0}” this way.", operation.Key));
        }
    }

    /// <summary>
    /// Whether a process with administrator rights (the helper, or a ThixCleaner that runs elevated) may put this registry item back below HKLM: at a
    /// place of a feature only an item of that feature whose change an elevated ThixCleaner made and recorded (<see cref="HelperReceipts"/> – a job or
    /// a journal a process of the user forged has no receipt, so no value or key of its own goes there as administrator), at a place that is the
    /// helper's only because of a tweak exactly what the catalog's tweak changed (<see cref="TweakCatalog.AllowsElevatedRestore"/>). Nothing else.
    /// </summary>
    internal static bool AllowsRestore(string cleanerId, RegistryItemData data)
    {
        try
        {
            var key = RegistryPath.Normalize(data.Key);
            return IsFeatureRegistryKey(key)
                ? IsPlaceOfFeature(cleanerId, key) && HelperReceipts.Holds(data)
                : TweakCatalog.AllowsElevatedRestore(cleanerId, data);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void Execute(RunSession session, JobOperation operation, List<RunItem> restored)
    {
        var options = new ItemOptions { CleanerId = operation.CleanerId, Recreatable = operation.Recreatable, Kind = operation.ItemKind };
        switch (operation.Kind)
        {
            case JobOperationKind.RemoveFile:
                session.RemoveFile(operation.Path, operation.Root, options);
                break;
            case JobOperationKind.RemoveFolder:
                session.RemoveFolder(operation.Path, operation.Root, options with { KeepWhole = operation.ItemKind == RunItemKind.Program });
                break;
            case JobOperationKind.RemoveRuleMatches:
                // the rule is the catalog's own rule of an administrator cleaner, never what the job says
                var cleaner = CleanerCatalog.ById(operation.CleanerId);
                var rule = cleaner is { RequiresAdmin: true }
                    ? cleaner.Rules.FirstOrDefault(candidate => candidate.Folder is null && FileRules.Roots(candidate).Any(root => MachinePath.AreEqual(root, operation.Root)))
                    : null;
                if (rule is null)
                {
                    throw new BusinessException(F("„{0}“ ist kein Ordner einer Regel, die Administratorrechte braucht.", "“{0}” is not a folder of a rule that needs administrator rights.", operation.Root));
                }

                session.RemoveRuleMatches(rule, operation.Root, options with { Recreatable = cleaner!.Recreatable });
                break;
            case JobOperationKind.RemoveRegistryValue:
                EnsureJobRegistryKey(operation.Key);
                EnsureOperationOfItsFeature(operation);
                session.RemoveRegistryValue(operation.Key, operation.ValueName, options);
                break;
            case JobOperationKind.RemoveRegistryKey:
                EnsureJobRegistryKey(operation.Key);
                EnsureOperationOfItsFeature(operation);
                session.RemoveRegistryKey(operation.Key, options);
                break;
            case JobOperationKind.SetRegistryValue:
                // the helper only switches startup entries (StartupApproved, like Task Manager) and writes exactly the data of a catalog tweak
                if (!RegistryPath.Normalize(operation.Key).Contains(@"\Explorer\StartupApproved\", StringComparison.OrdinalIgnoreCase)
                    && !TweakCatalog.AllowsElevated(operation))
                {
                    throw new BusinessException(F("„{0}“ ändert der Hilfsprozess nicht.", "The helper does not change “{0}”.", operation.Key));
                }

                EnsureJobRegistryKey(operation.Key);
                EnsureOperationOfItsFeature(operation);
                session.SetRegistryValue(operation.Key, operation.Value ?? throw new BusinessException(T("Dem Auftrag fehlt der Wert.", "The job lacks the value.")), options);
                break;
            case JobOperationKind.RunCommand:
                var allowed = AllowedCommands.FirstOrDefault(command => command.Name.Equals(NameOf(operation.Program), StringComparison.OrdinalIgnoreCase)
                                                                        && command.Arguments.SequenceEqual(operation.Arguments, StringComparer.Ordinal));
                if (allowed.Name is null)
                {
                    throw new BusinessException(F("„{0}“ darf nicht mit Administratorrechten laufen.", "“{0}” may not run with administrator rights.", operation.Program));
                }

                var result = Machine.Commands.RunAsync(allowed.Program(), allowed.Arguments).GetAwaiter().GetResult();
                session.RecordCommand(operation.Description, result, options);
                break;
            case JobOperationKind.Restore:
                foreach (var item in operation.Items)
                {
                    restored.Add(RevertService.RevertItem(item, session.BackupFolder, elevated: true).Item);
                }

                break;
            default:
                throw new BusinessException(T("Diesen Auftrag gibt es nicht.", "This job does not exist."));
        }
    }

    private static void EnsureJobRegistryKey(string key)
    {
        if (!IsJobRegistryKey(key))
        {
            throw new BusinessException(F("„{0}“ ändert der Hilfsprozess nicht.", "The helper does not change “{0}”.", key));
        }
    }

    /// <summary>The job of the helper must name a backup folder of ThixCleaner and lie in it.</summary>
    private static void EnsureValid(ElevationJob job, string jobFile)
    {
        if (job.Format != 1)
        {
            throw new BusinessException(T("Dieses Auftragsformat ist unbekannt.", "This job format is unknown."));
        }

        var folder = job.BackupFolder;
        if (!MachinePath.IsRooted(folder) || MachinePath.HasRelativeSegments(folder)
            || !string.Equals(MachinePath.GetFileName(MachinePath.GetParent(folder) ?? ""), "backups", StringComparison.OrdinalIgnoreCase)
            || !MachinePath.IsInside(jobFile, folder))
        {
            throw new BusinessException(T("Der Auftrag liegt nicht in einer Sicherung von ThixCleaner.", "The job does not lie in a backup of ThixCleaner."));
        }
    }

    /// <summary>
    /// macOS: the folders the helper (root) made in the backup belong to the user again, so the user's ThixCleaner can release them – exactly those,
    /// one by one, never recursively, each opened from the root without following a link and checked before fchown of what was opened
    /// (<see cref="IFileSystem.ChangeFolderOwner"/>): what root moved there keeps its owner (and its setuid bit), and a hard link a process of the
    /// user planted in the backup is never handed over. The deepest first: a folder handed to the user never lies on the way of one still to come.
    /// Who owned what was moved is in the record next to each item (<see cref="MacOwnership"/>); the revert gives it back.
    /// </summary>
    private static void GiveBackToOwner(ElevationJob job, IReadOnlyList<string> createdFolders)
    {
        if (!Machine.IsMacOS || job.OwnerUserId is not { } owner)
        {
            return;
        }

        foreach (var folder in createdFolders.OrderByDescending(folder => MachinePath.Segments(folder).Count))
        {
            // a folder that is gone again (its item went back) has nobody to belong to
            if (Machine.Files.TryInfo(folder, out _) is { Kind: FileEntryKind.Folder })
            {
                MacOwnership.GiveOwner(folder, owner);
            }
        }
    }

    private static ElevationResult? ReadResult(string resultFile)
    {
        try
        {
            return Machine.Files.FileExists(resultFile) ? JsonSerializer.Deserialize<ElevationResult>(Machine.Files.ReadAllText(resultFile), CleanerStore.Json) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"The result of the elevated job could not be read: {exception.Message}");
            return null;
        }
    }

    private static string ResultFileOf(string jobFile) => jobFile[..^".json".Length] + ".result.json";

    private static string HashOf(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    private static string NameOf(string program)
    {
        var name = MachinePath.GetFileName(program.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static string LocationOf(JobOperation operation) => operation.Kind switch
    {
        JobOperationKind.RemoveRuleMatches => operation.Root,
        JobOperationKind.RemoveRegistryValue or JobOperationKind.SetRegistryValue => $"{operation.Key}\\{operation.ValueName}",
        JobOperationKind.RemoveRegistryKey => operation.Key,
        JobOperationKind.RunCommand => operation.Description,
        JobOperationKind.Restore => F("{0} wiederherstellen", "Restore {0}", GermanText.Count(operation.Items.Count, T("Element", "item"), T("Elemente", "items"))),
        _ => operation.Path,
    };

    private static RunItemKind KindOf(JobOperation operation) => operation.Kind switch
    {
        JobOperationKind.RemoveFolder => RunItemKind.Folder,
        JobOperationKind.RemoveRuleMatches => RunItemKind.Files,
        JobOperationKind.RemoveRegistryValue or JobOperationKind.SetRegistryValue => RunItemKind.RegistryValue,
        JobOperationKind.RemoveRegistryKey => RunItemKind.RegistryKey,
        JobOperationKind.RunCommand => RunItemKind.Command,
        _ => RunItemKind.File,
    };
}
