using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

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
/// a folder "backups", every path still passes <see cref="SafetyGuard"/>, a rule's root must be one the helper resolves itself, and a command must
/// be one of <see cref="AllowedCommands"/>.
/// </summary>
public static class ElevationService
{
    public const string JobArgument = "--elevated-job";

    private static readonly JsonSerializerOptions JobJson = CleanerStore.ReadableJson;

    /// <summary>The programs a job may run with administrator rights (file names without extension).</summary>
    public static IReadOnlyList<string> AllowedCommands { get; } = ["ipconfig", "dscacheutil", "killall", "launchctl", "winget"];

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
        var result = await RunJobAsync(job, cancellationToken).ConfigureAwait(false);
        if (result.Completed)
        {
            session.Merge(result.Items);
            session.Log($"Mit Administratorrechten: {GermanText.Count(result.Items.Count, "Element", "Elemente")}.");
            return result;
        }

        var reason = result.Declined ? "Administratorrechte abgelehnt." : $"Mit Administratorrechten fehlgeschlagen: {result.Error}";
        foreach (var operation in job.Operations)
        {
            session.Skip(LocationOf(operation), reason, new ItemOptions { CleanerId = operation.CleanerId, Kind = operation.ItemKind ?? KindOf(operation) });
        }

        return result;
    }

    /// <summary>Writes the job into the backup folder (jobs/), starts the helper elevated and reads its result.</summary>
    internal static async Task<ElevationResult> RunJobAsync(ElevationJob job, CancellationToken cancellationToken)
    {
        var jobFile = MachinePath.Combine(job.BackupFolder, "jobs", $"{job.JobId:N}.json");
        var json = JsonSerializer.Serialize(job, JobJson);
        Machine.Files.WriteAllText(jobFile, json);
        var started = await Machine.Commands.RunElevatedAsync(ProgramPath, [JobArgument, jobFile, HashOf(json)], cancellationToken).ConfigureAwait(false);
        if (started.ExitCode == ICommandRunner.DeclinedExitCode)
        {
            return new ElevationResult { JobId = job.JobId, Declined = true, Error = "Administratorrechte abgelehnt." };
        }

        var result = ReadResult(ResultFileOf(jobFile));
        if (result is { Completed: true })
        {
            return result;
        }

        var error = result?.Error is { Length: > 0 } written ? written
            : started.Message.Length > 0 ? started.Message
            : "Der Hilfsprozess mit Administratorrechten hat kein Ergebnis geschrieben.";
        return new ElevationResult { JobId = job.JobId, Error = error };
    }

    /// <summary>
    /// The entry of the helper ("--elevated-job &lt;job.json&gt; &lt;sha256&gt;", Program.Main): checks and executes the job and writes
    /// &lt;job&gt;.result.json next to it. Exit code 0 when a result was written.
    /// </summary>
    public static int ExecuteJobFile(string jobFile, string expectedHash)
    {
        var resultFile = ResultFileOf(jobFile);
        ElevationResult result;
        try
        {
            var json = Machine.Files.ReadAllText(jobFile);
            if (!string.Equals(HashOf(json), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException("Der Auftrag wurde nach der Abfrage verändert – nichts ausgeführt.");
            }

            var job = JsonSerializer.Deserialize<ElevationJob>(json, CleanerStore.Json) ?? throw new BusinessException("Der Auftrag ist leer.");
            EnsureValid(job, jobFile);
            result = Execute(job);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Error("The elevated job failed", exception);
            result = new ElevationResult { Error = exception.Message };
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

    /// <summary>Executes the operations of a checked job through a session of its own (in the helper; tests in-process).</summary>
    internal static ElevationResult Execute(ElevationJob job)
    {
        var session = RunSession.ForJob(job);
        var restored = new List<RunItem>();
        foreach (var operation in job.Operations)
        {
            try
            {
                Execute(session, operation, restored);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or ArgumentException)
            {
                session.Skip(LocationOf(operation), exception.Message, new ItemOptions { CleanerId = operation.CleanerId, Kind = operation.ItemKind ?? KindOf(operation) });
            }
        }

        GiveBackToOwner(job);
        return new ElevationResult { JobId = job.JobId, Completed = true, Items = [.. session.Items, .. restored] };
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
                session.RemoveFolder(operation.Path, operation.Root, options);
                break;
            case JobOperationKind.RemoveRuleMatches:
                var rule = operation.Rule ?? throw new BusinessException("Dem Auftrag fehlt die Regel.");
                if (rule.Folder is not null || !FileRules.Roots(rule).Any(root => MachinePath.AreEqual(root, operation.Root)))
                {
                    throw new BusinessException($"„{operation.Root}“ ist kein Ordner dieser Regel.");
                }

                session.RemoveRuleMatches(rule, operation.Root, options);
                break;
            case JobOperationKind.RemoveRegistryValue:
                session.RemoveRegistryValue(operation.Key, operation.ValueName, options);
                break;
            case JobOperationKind.RemoveRegistryKey:
                session.RemoveRegistryKey(operation.Key, options);
                break;
            case JobOperationKind.SetRegistryValue:
                session.SetRegistryValue(operation.Key, operation.Value ?? throw new BusinessException("Dem Auftrag fehlt der Wert."), options);
                break;
            case JobOperationKind.RunCommand:
                if (!AllowedCommands.Contains(NameOf(operation.Program), StringComparer.OrdinalIgnoreCase))
                {
                    throw new BusinessException($"„{operation.Program}“ darf nicht mit Administratorrechten laufen.");
                }

                var result = Machine.Commands.RunAsync(operation.Program, operation.Arguments).GetAwaiter().GetResult();
                session.RecordCommand(operation.Description, result, options);
                break;
            case JobOperationKind.Restore:
                foreach (var item in operation.Items)
                {
                    restored.Add(RevertService.RevertItem(item, session.BackupFolder).Item);
                }

                break;
            default:
                throw new BusinessException("Diesen Auftrag gibt es nicht.");
        }
    }

    /// <summary>The job of the helper must name a backup folder of ThixCleaner and lie in it.</summary>
    private static void EnsureValid(ElevationJob job, string jobFile)
    {
        if (job.Format != 1)
        {
            throw new BusinessException("Dieses Auftragsformat ist unbekannt.");
        }

        var folder = job.BackupFolder;
        if (!MachinePath.IsRooted(folder) || MachinePath.HasRelativeSegments(folder)
            || !string.Equals(MachinePath.GetFileName(MachinePath.GetParent(folder) ?? ""), "backups", StringComparison.OrdinalIgnoreCase)
            || !MachinePath.IsInside(jobFile, folder))
        {
            throw new BusinessException("Der Auftrag liegt nicht in einer Sicherung von ThixCleaner.");
        }
    }

    /// <summary>macOS: the folders the helper (root) created in the backup belong to the user again, so the user's ThixCleaner can release them.</summary>
    private static void GiveBackToOwner(ElevationJob job)
    {
        if (!Machine.IsMacOS || job.OwnerUserId is not { } owner || !Machine.Files.FolderExists(MachinePath.Combine(job.BackupFolder, "items")))
        {
            return;
        }

        Machine.Commands.RunAsync("/usr/sbin/chown", ["-R", owner.ToString(System.Globalization.CultureInfo.InvariantCulture), MachinePath.Combine(job.BackupFolder, "items")])
            .GetAwaiter().GetResult();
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
        JobOperationKind.Restore => $"{GermanText.Count(operation.Items.Count, "Element", "Elemente")} wiederherstellen",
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
