using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Core.Platform;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Autostart" (docs/DESIGN.md › Startup): what starts when the person signs in, and its state.
///
/// Windows: the values of the Run and RunOnce keys of HKCU and HKLM (also the 32-bit view WOW6432Node), the files of the two startup folders, the
/// scheduled tasks that start at log-on ("schtasks /query /fo csv /v", read only) and the startup tasks of packaged apps (StartupService.Packaged.cs).
/// The state is the StartupApproved value exactly like Task Manager keeps it (Run, Run32, StartupFolder; first byte even = enabled, odd = disabled, the
/// time of disabling behind it). Disabling and enabling write that value through <see cref="RunSession.SetRegistryValue"/> (revertible), deleting moves
/// the value or the shortcut into the backup; what is in HKLM or in the startup folder of all users goes through <see cref="ElevationService"/>.
///
/// macOS (StartupService.Mac.cs): the LaunchAgents of the person (disable = the plist into the backup + "launchctl bootout"; enable = back +
/// "launchctl bootstrap"), /Library/LaunchAgents and /Library/LaunchDaemons (read only) and the login items through System Events (osascript; removed
/// and – on the way back – added again by the handler registered with <see cref="RevertService.RegisterHandler"/>).
///
/// Every change is a run of kind Startup in the history; the permission checks are here, whatever the page shows.
/// </summary>
public static partial class StartupService
{
    public const string CleanerId = "startup";

    private const string CurrentVersion = @"Microsoft\Windows\CurrentVersion";
    private const string UserApproved = @"HKCU\Software\" + CurrentVersion + @"\Explorer\StartupApproved";
    private const string MachineApproved = @"HKLM\SOFTWARE\" + CurrentVersion + @"\Explorer\StartupApproved";

    /// <summary>The Run and RunOnce keys with the StartupApproved key of each (RunOnce has none: Windows removes it after the one start).</summary>
    private static readonly RunPlace[] RunPlaces =
    [
        new(@"HKCU\Software\" + CurrentVersion + @"\Run", StartupSource.Run, InstallScope.User, false, UserApproved + @"\Run"),
        new(@"HKCU\Software\" + CurrentVersion + @"\RunOnce", StartupSource.RunOnce, InstallScope.User, false, null),
        new(@"HKLM\SOFTWARE\" + CurrentVersion + @"\Run", StartupSource.Run, InstallScope.AllUsers, false, MachineApproved + @"\Run"),
        new(@"HKLM\SOFTWARE\WOW6432Node\" + CurrentVersion + @"\Run", StartupSource.Run, InstallScope.AllUsers, true, MachineApproved + @"\Run32"),
        new(@"HKLM\SOFTWARE\" + CurrentVersion + @"\RunOnce", StartupSource.RunOnce, InstallScope.AllUsers, false, null),
        new(@"HKLM\SOFTWARE\WOW6432Node\" + CurrentVersion + @"\RunOnce", StartupSource.RunOnce, InstallScope.AllUsers, true, null),
    ];

    /// <summary>Names that start heavy programs (an estimate, like Task Manager's "hoch").</summary>
    private static readonly string[] HeavyNames =
    [
        "teams", "discord", "steam", "onedrive", "dropbox", "spotify", "skype", "zoom", "slack", "creative cloud", "acrobat.exe", "epicgames", "epic games",
        "battle.net", "eadesktop", "ea desktop", "origin", "itunes", "icloud", "googledrive", "google drive", "docker", "geforce", "whatsapp", "telegram",
        "lghub", "razer", "icue", "ubisoft", "wallpaper",
    ];

    /// <summary>Names of small helpers of the system and of drivers (an estimate: "gering").</summary>
    private static readonly string[] LightNames = ["securityhealth", "rtkaud", "realtek", "igfx", "synaptics", "ctfmon", "thixcleaner", "thixdock", "keystone"];

    private sealed record RunPlace(string Key, StartupSource Source, InstallScope Scope, bool Is32Bit, string? ApprovedKey);

    private sealed record FolderPlace(KnownFolder Folder, InstallScope Scope, string ApprovedKey);

    private static FolderPlace[] FolderPlaces =>
    [
        new(KnownFolder.Startup, InstallScope.User, UserApproved + @"\StartupFolder"),
        new(KnownFolder.CommonStartup, InstallScope.AllUsers, MachineApproved + @"\StartupFolder"),
    ];

    // ---- Reading --------------------------------------------------------------------------------------------------

    /// <summary>Every startup entry of the machine (by name) and what could not be read.</summary>
    public static async Task<StartupList> ListAsync(CancellationToken cancellationToken = default)
    {
        var notes = new List<string>();
        var entries = Machine.IsWindows
            ? await ListWindowsAsync(notes, cancellationToken).ConfigureAwait(false)
            : await ListMacAsync(notes, cancellationToken).ConfigureAwait(false);
        return new StartupList([.. entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)], notes);
    }

    /// <summary>The numbers of the health check ("Geschwindigkeit"): blocks while schtasks / osascript run – never call it on the UI thread.</summary>
    public static StartupSummary Summary() => SummaryAsync().GetAwaiter().GetResult();

    public static async Task<StartupSummary> SummaryAsync(CancellationToken cancellationToken = default) =>
        Summary((await ListAsync(cancellationToken).ConfigureAwait(false)).Entries);

    /// <summary>The numbers of a list: entries, enabled ones, those whose program is missing, enabled ones of high impact.</summary>
    public static StartupSummary Summary(IReadOnlyCollection<StartupEntry> entries) => new(
        entries.Count,
        entries.Count(entry => entry.IsEnabled),
        entries.Count(entry => entry.IsProgramMissing),
        entries.Count(entry => entry is { IsEnabled: true, Impact: StartupImpact.High }));

    /// <summary>Whether a StartupApproved value means "enabled" (no value: enabled; first byte even, e.g. 02 or 06: enabled; odd, e.g. 03: disabled).</summary>
    public static bool IsEnabledValue(RegistryValue? approved) =>
        approved?.Bytes is not { Length: > 0 } bytes || (bytes[0] & 1) == 0;

    /// <summary>The StartupApproved value Task Manager writes: 02 00 00 00 + eight zero bytes, or 03 00 00 00 + the moment of disabling (FILETIME).</summary>
    public static RegistryValue ApprovedValue(string name, bool enabled, DateTimeOffset when)
    {
        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled)
        {
            BitConverter.GetBytes(when.ToFileTime()).CopyTo(bytes, 4);
        }

        return RegistryValue.Binary(name, bytes);
    }

    // ---- Changing -------------------------------------------------------------------------------------------------

    /// <summary>"Deaktivieren": Windows writes the StartupApproved value (revertible); macOS moves the LaunchAgent into the backup or removes the login item.</summary>
    public static async Task<ChangeResult> DisableAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        var current = await CurrentAsync(entry, cancellationToken).ConfigureAwait(false);
        if (!current.CanToggle)
        {
            throw new BusinessException(current.IsReadOnly
                ? current.ReadOnlyReason
                : F("„{0}“ lässt sich nicht deaktivieren, nur löschen.", "“{0}” cannot be disabled, only deleted.", current.Name));
        }

        if (!current.IsEnabled)
        {
            throw new BusinessException(F("„{0}“ ist schon deaktiviert.", "“{0}” is already disabled.", current.Name));
        }

        return current.Source switch
        {
            StartupSource.LaunchAgent => await DisableLaunchAgentAsync(current, cancellationToken).ConfigureAwait(false),
            StartupSource.LoginItem => await RemoveLoginItemAsync(current, disable: true, cancellationToken).ConfigureAwait(false),
            StartupSource.PackagedApp => await SetPackagedStateAsync(current, enabled: false, cancellationToken).ConfigureAwait(false),
            _ => await SetApprovedAsync(current, enabled: false, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>"Aktivieren": Windows writes the StartupApproved value back to enabled; macOS puts the LaunchAgent or the login item back from the backup.</summary>
    public static async Task<ChangeResult> EnableAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        var current = await CurrentAsync(entry, cancellationToken).ConfigureAwait(false);
        if (!current.CanToggle)
        {
            throw new BusinessException(current.IsReadOnly ? current.ReadOnlyReason : F("„{0}“ lässt sich nicht aktivieren.", "“{0}” cannot be enabled.", current.Name));
        }

        if (current.IsEnabled)
        {
            throw new BusinessException(F("„{0}“ ist schon aktiviert.", "“{0}” is already enabled.", current.Name));
        }

        return current.Source switch
        {
            StartupSource.LaunchAgent or StartupSource.LoginItem => await EnableFromBackupAsync(current, cancellationToken).ConfigureAwait(false),
            StartupSource.PackagedApp => await SetPackagedStateAsync(current, enabled: true, cancellationToken).ConfigureAwait(false),
            _ => await SetApprovedAsync(current, enabled: true, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// "Löschen": the Run value or the shortcut (with its StartupApproved value), the LaunchAgent's plist into the backup; a login item is removed and
    /// kept in the journal to be added again. Under "Nichts sichern" it is final (<see cref="PlanDelete"/> tells the confirmation).
    /// </summary>
    public static async Task<ChangeResult> DeleteAsync(StartupEntry entry, BackupPlan? plan = null, CancellationToken cancellationToken = default)
    {
        var current = await CurrentAsync(entry, cancellationToken).ConfigureAwait(false);
        if (!current.CanDelete)
        {
            throw new BusinessException(NoDeleteReason(current));
        }

        return current.Source switch
        {
            StartupSource.LaunchAgent => await DeleteLaunchAgentAsync(current, plan, cancellationToken).ConfigureAwait(false),
            StartupSource.LoginItem => await RemoveLoginItemAsync(current, disable: false, cancellationToken, plan).ConfigureAwait(false),
            StartupSource.StartupFolder => await DeleteShortcutAsync(current, plan, cancellationToken).ConfigureAwait(false),
            _ => await DeleteRunValueAsync(current, plan, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>Why an entry cannot be deleted: only shown, a packaged app's own task, or already in the backup (a disabled entry of macOS).</summary>
    private static string NoDeleteReason(StartupEntry entry)
    {
        if (entry.IsReadOnly)
        {
            return entry.ReadOnlyReason;
        }

        return entry.Source == StartupSource.PackagedApp
            ? PackagedNoDeleteReason(entry)
            : F("„{0}“ liegt schon in der Sicherung – „Aktivieren“ holt es zurück, sonst verschwindet es mit der Sicherung.",
                "“{0}” is already in the backup – “Enable” brings it back, otherwise it disappears with the backup.", entry.Name);
    }

    /// <summary>
    /// "Rückgängig machen" of a change of the page: every item of the run goes back – what needs administrator rights (HKLM, the startup folder of all
    /// users) through the elevated helper, a login item through System Events.
    /// </summary>
    public static Task<RevertResult> RevertAsync(Guid runId, CancellationToken cancellationToken = default) => RunRevert.AllAsync(runId, cancellationToken);

    /// <summary>The pre-check of "Löschen" for the confirmation (Endgültig under "Nichts sichern").</summary>
    public static BackupPlan PlanDelete(StartupEntry entry)
    {
        var bytes = entry.FilePath is { } file && Machine.Files.TryInfo(file, out _) is { } info ? Math.Max(1, info.Length) : 256;
        return BackupService.Plan([new BackupNeed(bytes)]);
    }

    /// <summary>
    /// "Im Ordner zeigen": the shortcut or plist (a disabled one: its copy in the backup), else the program. Returns the path; it is shown in Explorer /
    /// Finder only on this computer (the demo has no real folder).
    /// </summary>
    public static string Reveal(StartupEntry entry)
    {
        var path = RevealPathOf(entry) ?? throw new BusinessException(F("Zu „{0}“ gibt es keine Datei mehr, die sich zeigen ließe.", "For “{0}” there is no file left that could be shown.", entry.Name));
        if (Machine.IsThisComputer)
        {
            FileSystemActions.Reveal(path);
        }

        return path;
    }

    /// <summary>What "Im Ordner zeigen" shows (null: nothing exists – or a packaged app, whose folder in WindowsApps Explorer does not open for the person).</summary>
    public static string? RevealPathOf(StartupEntry entry)
    {
        if (entry.Source == StartupSource.PackagedApp)
        {
            return null;
        }

        if (entry is { BackupRunId: { } runId, BackupItemId: { } itemId })
        {
            var item = CleanerStore.FindItem(itemId);
            return item is { BackupPath.Length: > 0 } && HistoryService.BackupFolderOf(runId) is { } folder
                ? MachinePath.Combine(folder, item.BackupPath)
                : null;
        }

        if (entry.FilePath is { } file && Machine.Files.TryInfo(file, out _) is not null)
        {
            return file;
        }

        return entry.ProgramPath is { } program && Machine.Files.TryInfo(program, out _) is not null ? program : null;
    }

    // ---- Windows: reading -----------------------------------------------------------------------------------------

    private static async Task<List<StartupEntry>> ListWindowsAsync(List<string> notes, CancellationToken cancellationToken)
    {
        var publishers = ProgramService.PublisherFolders();
        var entries = new List<StartupEntry>();
        foreach (var place in RunPlaces)
        {
            IReadOnlyList<RegistryValue> values;
            try
            {
                values = Machine.Registry.Values(place.Key);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                notes.Add(F("Der Autostart-Schlüssel {0} ließ sich nicht lesen: {1}", "The startup key {0} could not be read: {1}", place.Key, exception.Message));
                continue;
            }

            foreach (var value in values)
            {
                if (RunEntry(place, value, publishers) is { } entry)
                {
                    entries.Add(entry);
                }
            }
        }

        foreach (var place in FolderPlaces)
        {
            if (Machine.Paths[place.Folder] is not { } folder)
            {
                continue;
            }

            try
            {
                entries.AddRange(Machine.Files.List(folder).Where(file => file.IsFile && !IsDesktopIni(file.Name))
                    .Select(file => FolderEntry(place, file.Path, publishers)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                notes.Add(place.Scope == InstallScope.User
                    ? F("Der Autostart-Ordner des Benutzers ließ sich nicht lesen: {0}", "The startup folder of the user could not be read: {0}", exception.Message)
                    : F("Der Autostart-Ordner aller Benutzer ließ sich nicht lesen: {0}", "The startup folder of all users could not be read: {0}", exception.Message));
            }
        }

        // schtasks and Get-AppxPackage take a second each: both at once (each with its own notes – the lists are not shared between threads)
        var taskNotes = new List<string>();
        var packageNotes = new List<string>();
        var tasks = ScheduledTasksAsync(taskNotes, publishers, cancellationToken);
        var packaged = PackagedTasksAsync(packageNotes, cancellationToken);
        await Task.WhenAll(tasks, packaged).ConfigureAwait(false);
        entries.AddRange(await tasks.ConfigureAwait(false));
        entries.AddRange(await packaged.ConfigureAwait(false));
        notes.AddRange(taskNotes);
        notes.AddRange(packageNotes);
        return entries;
    }

    private static StartupEntry? RunEntry(RunPlace place, RegistryValue value, IReadOnlyList<(string Folder, string Publisher)> publishers)
    {
        var command = value.Kind is RegistryKind.String or RegistryKind.ExpandString ? value.Text ?? "" : value.DisplayData;
        if (command.Trim().Length == 0)
        {
            return null;
        }

        var name = value.Name.Length == 0 ? T("(Standard)", "(Default)") : value.Name;
        var program = WindowsCommand.ProgramPath(command);
        var exists = ProgramExists(program);
        var approved = place.ApprovedKey is { } key ? Machine.Registry.GetValue(key, value.Name) : null;
        // ThixCleaner's own autostart: switched in the settings (Task Manager's "off" would keep it from coming back from there)
        var own = place.Scope == InstallScope.User && place.Source == StartupSource.Run && value.Name.Equals(AutostartService.ValueName, StringComparison.OrdinalIgnoreCase);
        return new StartupEntry
        {
            IsReadOnly = own,
            ReadOnlyReason = own ? OwnEntryReason : "",
            Id = $"{place.Source}|{place.Key}|{value.Name}",
            Name = name,
            Command = command,
            ProgramPath = program,
            ProgramExists = exists,
            Publisher = PublisherOf(program, publishers),
            Source = place.Source,
            Scope = place.Scope,
            Is32Bit = place.Is32Bit,
            Location = place.Key,
            ValueName = value.Name,
            ApprovedKey = place.ApprovedKey,
            State = IsEnabledValue(approved) ? StartupState.Enabled : StartupState.Disabled,
            DisabledAt = DisabledAtOf(approved),
            Impact = Estimate(name, program, exists),
            RequiresAdmin = place.Scope == InstallScope.AllUsers,
            CanToggle = place.ApprovedKey is not null && !own,
            CanDelete = !own,
        };
    }

    /// <summary>Why ThixCleaner's own autostart is only shown here (the schedule and "Bei der Anmeldung" need it).</summary>
    internal static string OwnEntryReason => T(
        "Der Autostart von ThixCleaner – ein- und ausschalten unter Einstellungen › Allgemein (Zeitpläne und „Bei der Anmeldung“ brauchen ihn).",
        "The startup of ThixCleaner – turn it on and off under Settings › General (schedules and “At sign-in” need it).");

    private static StartupEntry FolderEntry(FolderPlace place, string file, IReadOnlyList<(string Folder, string Publisher)> publishers)
    {
        var fileName = MachinePath.GetFileName(file);
        var isShortcut = MachinePath.GetExtension(fileName).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
        var target = isShortcut ? ReadShortcut(file) : null;
        var program = isShortcut ? target?.Path is { Length: > 0 } path ? MachinePath.Normalize(WindowsCommand.Expand(path)) : null : file;
        var command = target is null ? isShortcut ? "" : file : $"\"{target.Path}\"{(target.Arguments.Length > 0 ? " " + target.Arguments : "")}";
        var exists = ProgramExists(program);
        var name = isShortcut ? MachinePath.GetNameWithoutExtension(fileName) : fileName;
        var approved = Machine.Registry.GetValue(place.ApprovedKey, fileName);
        var folder = MachinePath.GetParent(file)!;
        return new StartupEntry
        {
            Id = $"{StartupSource.StartupFolder}|{folder}|{fileName}",
            Name = name,
            Command = command,
            ProgramPath = program,
            ProgramExists = exists,
            Publisher = PublisherOf(program, publishers),
            Source = StartupSource.StartupFolder,
            Scope = place.Scope,
            Location = folder,
            ValueName = fileName,
            FilePath = file,
            ApprovedKey = place.ApprovedKey,
            State = IsEnabledValue(approved) ? StartupState.Enabled : StartupState.Disabled,
            DisabledAt = DisabledAtOf(approved),
            Impact = Estimate(name, program, exists),
            RequiresAdmin = place.Scope == InstallScope.AllUsers,
            CanToggle = true,
            CanDelete = true,
        };
    }

    private static async Task<List<StartupEntry>> ScheduledTasksAsync(List<string> notes, IReadOnlyList<(string Folder, string Publisher)> publishers,
        CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("schtasks") is null)
        {
            notes.Add(T("Geplante Aufgaben: schtasks ist auf diesem Computer nicht vorhanden.", "Scheduled tasks: schtasks is not available on this computer."));
            return [];
        }

        var result = await Machine.Commands.RunAsync("schtasks", ["/query", "/fo", "csv", "/v"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && result.Output.Trim().Length == 0)
        {
            notes.Add(F("Geplante Aufgaben ließen sich nicht lesen: {0}", "Scheduled tasks could not be read: {0}", result.Message));
            return [];
        }

        var user = MachinePath.GetFileName(Machine.Paths[KnownFolder.UserProfile] ?? "");
        return ScheduledTaskOutput.Parse(result.Output)
            .Where(task => task.StartsAtLogOn && !task.Path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase))
            .Select(task =>
            {
                var program = WindowsCommand.ProgramPath(task.Command);
                var exists = ProgramExists(program);
                var runAs = task.RunAs.Split('\\').Last();
                var publisher = task.Author.Length > 0 && !task.Author.Contains('\\') && !task.Author.StartsWith('$') ? task.Author : PublisherOf(program, publishers);
                return new StartupEntry
                {
                    Id = $"{StartupSource.ScheduledTask}|{task.Path}",
                    Name = task.Name,
                    Command = task.Command,
                    ProgramPath = program,
                    ProgramExists = exists,
                    Publisher = publisher,
                    Source = StartupSource.ScheduledTask,
                    Scope = user.Length > 0 && runAs.Equals(user, StringComparison.OrdinalIgnoreCase) ? InstallScope.User : InstallScope.AllUsers,
                    Location = task.Path[..(task.Path.LastIndexOf('\\') + 1)],
                    ValueName = task.Name,
                    State = task.IsEnabled ? StartupState.Enabled : StartupState.Disabled,
                    Impact = Estimate(task.Name, program, exists),
                    Trigger = task.ScheduleType,
                    IsReadOnly = true,
                    ReadOnlyReason = T("Geplante Aufgaben zeigt ThixCleaner nur an – ändern lassen sie sich in der Aufgabenplanung von Windows.",
                        "ThixCleaner only shows scheduled tasks – you can change them in the Task Scheduler of Windows."),
                };
            })
            .ToList();
    }

    // ---- Windows: changing ----------------------------------------------------------------------------------------

    private static Task<ChangeResult> SetApprovedAsync(StartupEntry entry, bool enabled, CancellationToken cancellationToken)
    {
        var key = entry.ApprovedKey!;
        var value = ApprovedValue(entry.ValueName, enabled, AppClock.UtcNow);
        var message = enabled
            ? T("Aktiviert – startet wieder bei der Anmeldung.", "Enabled – starts again at sign-in.")
            : T("Deaktiviert – startet nicht mehr bei der Anmeldung (wie im Task-Manager).", "Disabled – no longer starts at sign-in (as in Task Manager).");
        var options = new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.StartupEntry, Message = message };
        var verb = enabled ? T("aktiviert", "enabled") : T("deaktiviert", "disabled");
        return RunAsync(entry, verb, null, session => ChangeAsync(session, NeedsAdmin(key), message,
            [(JobOperation.SetRegistryValue(key, value, options), () => session.SetRegistryValue(key, value, options))], cancellationToken), cancellationToken);
    }

    private static Task<ChangeResult> DeleteRunValueAsync(StartupEntry entry, BackupPlan? plan, CancellationToken cancellationToken)
    {
        var message = WithBackup(T("Gelöscht – der Eintrag liegt in der Sicherung und in registry.reg.", "Deleted – the entry is in the backup and in registry.reg."));
        var options = new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.StartupEntry, Message = message };
        return RunAsync(entry, T("gelöscht", "deleted"), plan, session =>
        {
            var steps = new List<(JobOperation, Func<RunItem>)>
            {
                (JobOperation.RemoveRegistryValue(entry.Location, entry.ValueName, options), () => session.RemoveRegistryValue(entry.Location, entry.ValueName, options)),
            };
            AddApprovedRemoval(entry, steps, session);
            return ChangeAsync(session, NeedsAdmin(entry.Location), message, steps, cancellationToken);
        }, cancellationToken);
    }

    private static Task<ChangeResult> DeleteShortcutAsync(StartupEntry entry, BackupPlan? plan, CancellationToken cancellationToken)
    {
        var message = WithBackup(T("Gelöscht – die Verknüpfung liegt in der Sicherung.", "Deleted – the shortcut is in the backup."));
        var options = new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.StartupEntry, Message = message };
        var file = entry.FilePath!;
        var root = entry.Location;
        return RunAsync(entry, T("gelöscht", "deleted"), plan, session =>
        {
            var steps = new List<(JobOperation, Func<RunItem>)> { (JobOperation.RemoveFile(file, root, options), () => session.RemoveFile(file, root, options)) };
            AddApprovedRemoval(entry, steps, session);
            return ChangeAsync(session, entry.Scope == InstallScope.AllUsers, message, steps, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>The StartupApproved value of a deleted entry goes with it (nothing is left behind for the registry cleaner).</summary>
    private static void AddApprovedRemoval(StartupEntry entry, List<(JobOperation, Func<RunItem>)> steps, RunSession session)
    {
        if (entry.ApprovedKey is not { } key || Machine.Registry.GetValue(key, entry.ValueName) is null)
        {
            return;
        }

        var options = new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.RegistryValue, Message = T("Der Zustand (StartupApproved) ging mit.", "The state (StartupApproved) went with it.") };
        steps.Add((JobOperation.RemoveRegistryValue(key, entry.ValueName, options), () => session.RemoveRegistryValue(key, entry.ValueName, options)));
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// One run of kind Startup around a change: the summary names the entry and what happened (never a path); a cancellation completes the run as
    /// cancelled.
    /// </summary>
    private static async Task<ChangeResult> RunAsync(StartupEntry entry, string verb, BackupPlan? plan, Func<RunSession, Task> change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = BackupService.BeginRun(new RunStart(RunKind.Startup) { Plan = plan });
        try
        {
            await change(session).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            session.Complete(RunOutcome.Cancelled, F("Autostart: „{0}“ – abgebrochen", "Startup: “{0}” – cancelled", entry.Name));
            throw;
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            session.Skip(entry.Name, exception.Message, new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.StartupEntry });
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        // what happened is recorded: the run is completed even when the token was cancelled meanwhile
        var items = session.Items;
        var done = items.Count > 0 && items.All(item => item.Outcome == RunItemOutcome.Removed);
        var run = session.Complete(summary: done
            ? F("Autostart: „{0}“ {1}", "Startup: “{0}” {1}", entry.Name, verb)
            : F("Autostart: „{0}“ nicht {1}", "Startup: “{0}” not {1}", entry.Name, verb));
        return new ChangeResult(run, items);
    }

    /// <summary>
    /// The steps of a change: as the user one by one, or – when they need administrator rights this process has not – as one job of the elevated
    /// helper (one prompt); its items get the message of the feature.
    /// </summary>
    internal static async Task ChangeAsync(RunSession session, bool asAdmin, string? message, IReadOnlyList<(JobOperation Operation, Func<RunItem> Direct)> steps,
        CancellationToken cancellationToken)
    {
        if (!asAdmin || Machine.IsElevated)
        {
            foreach (var (_, direct) in steps)
            {
                direct();
            }

            return;
        }

        var known = session.Items.Select(item => item.Id).ToHashSet();
        var job = ElevationService.CreateJob(session, steps.Select(step => step.Operation));
        await ElevationService.RunElevatedAsync(session, job, cancellationToken).ConfigureAwait(false);
        var first = true;
        foreach (var item in session.Items.Where(item => !known.Contains(item.Id) && item.Outcome == RunItemOutcome.Removed))
        {
            session.Update(item with { Message = first && message is not null ? message : item.Message });
            first = false;
        }
    }

    private static bool NeedsAdmin(string key) => RegistryPath.Hive(key) == "HKLM" && !Machine.IsElevated;

    /// <summary>
    /// The entry as the machine has it now (the page's copy may be old): it must still exist in one of the places of this service – a page cannot make the
    /// service touch anything else.
    /// </summary>
    private static async Task<StartupEntry> CurrentAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        if (entry.IsReadOnly)
        {
            throw new BusinessException(entry.ReadOnlyReason.Length > 0 ? entry.ReadOnlyReason : F("„{0}“ wird nur angezeigt.", "“{0}” is only shown.", entry.Name));
        }

        var current = !Machine.IsWindows ? await CurrentMacAsync(entry, cancellationToken).ConfigureAwait(false)
            : entry.Source == StartupSource.PackagedApp ? await CurrentPackagedAsync(entry, cancellationToken).ConfigureAwait(false)
            : CurrentWindows(entry);
        return current ?? throw new BusinessException(F("„{0}“ gibt es nicht mehr – die Liste wird neu eingelesen.", "“{0}” no longer exists – the list is read again.", entry.Name));
    }

    private static StartupEntry? CurrentWindows(StartupEntry entry)
    {
        var publishers = ProgramService.PublisherFolders();
        switch (entry.Source)
        {
            case StartupSource.Run or StartupSource.RunOnce:
                var place = RunPlaces.FirstOrDefault(place => place.Source == entry.Source && RegistryPath.AreEqual(place.Key, entry.Location));
                return place is not null && Machine.Registry.GetValue(place.Key, entry.ValueName) is { } value ? RunEntry(place, value, publishers) : null;
            case StartupSource.StartupFolder:
                var folder = FolderPlaces.FirstOrDefault(place => Machine.Paths[place.Folder] is { } path && MachinePath.AreEqual(path, entry.Location));
                var file = folder is null ? null : MachinePath.Combine(entry.Location, entry.ValueName);
                return folder is not null && file is not null && !MachinePath.HasRelativeSegments(entry.ValueName) && MachinePath.GetParent(file) is { } parent
                       && MachinePath.AreEqual(parent, entry.Location) && Machine.Files.FileExists(file)
                    ? FolderEntry(folder, file, publishers)
                    : null;
            default:
                return null;
        }
    }

    private static ShortcutFile.Target? ReadShortcut(string file)
    {
        try
        {
            return ShortcutFile.Read(Machine.Files.ReadAllBytes(file));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool? ProgramExists(string? program)
    {
        if (program is null)
        {
            return null;
        }

        // a program in a place that may not be looked at (another account's profile) is unknown, never "missing"
        var entry = Machine.Files.TryInfo(program, out var denied);
        return denied ? null : entry is not null;
    }

    private static DateTimeOffset? DisabledAtOf(RegistryValue? approved)
    {
        if (approved?.Bytes is not { Length: >= 12 } bytes || (bytes[0] & 1) == 0)
        {
            return null;
        }

        var fileTime = BitConverter.ToInt64(bytes, 4);
        try
        {
            return fileTime > 0 ? DateTimeOffset.FromFileTime(fileTime) : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static bool IsDesktopIni(string name) => name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An estimate of the impact on the sign-in: nothing when the program is missing; known heavy programs high, small helpers low; else by the size
    /// of the program (50 MB and more high, 5 MB and more medium).
    /// </summary>
    internal static StartupImpact Estimate(string name, string? program, bool? exists)
    {
        if (exists == false)
        {
            return StartupImpact.None;
        }

        var text = $"{name} {program}".ToLowerInvariant();
        if (LightNames.Any(text.Contains))
        {
            return StartupImpact.Low;
        }

        if (HeavyNames.Any(text.Contains))
        {
            return StartupImpact.High;
        }

        var size = program is null ? 0
            : Machine.Files.TryInfo(program, out _) is { } info ? info.IsFolder ? Machine.Files.SizeOf(program) : info.Length
            : 0;
        return size >= 50 * 1024 * 1024 ? StartupImpact.High : size >= 5 * 1024 * 1024 ? StartupImpact.Medium : StartupImpact.Low;
    }

    /// <summary>
    /// Who made the program: the publisher of the installed program whose folder holds it, "Microsoft Corporation" for the system, else – on this
    /// computer – the company in the program's version information.
    /// </summary>
    private static string PublisherOf(string? program, IReadOnlyList<(string Folder, string Publisher)> publishers)
    {
        if (program is null)
        {
            return "";
        }

        var owner = publishers.Where(pair => MachinePath.IsInside(program, pair.Folder)).OrderByDescending(pair => pair.Folder.Length).FirstOrDefault();
        if (owner.Publisher is { Length: > 0 } publisher)
        {
            return publisher;
        }

        if ((Machine.Paths[KnownFolder.Windows] is { } windows && MachinePath.IsInside(program, windows))
            || MachinePath.Segments(program).Any(segment => segment.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)))
        {
            return "Microsoft Corporation";
        }

        if (Machine.IsThisComputer && OperatingSystem.IsWindows())
        {
            try
            {
                return System.Diagnostics.FileVersionInfo.GetVersionInfo(program).CompanyName?.Trim() ?? "";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return "";
            }
        }

        return "";
    }

    private static string DataOf(StartupItemData data) => JsonSerializer.Serialize(data, CleanerStore.Json);

    internal static StartupItemData? ItemDataOf(RunItem item)
    {
        if (item.Data.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StartupItemData>(item.Data, CleanerStore.Json) is { Entry.Length: > 0 } data ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
