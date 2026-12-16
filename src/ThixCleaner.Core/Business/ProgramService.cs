using System.Globalization;
using System.Text;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Core.Platform;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Programme" (docs/DESIGN.md › Programs).
///
/// Windows: the uninstall entries of HKLM and HKCU (also WOW6432Node) – name, publisher, version, install date, size, the uninstall commands, the
/// folder; system components and updates (SystemComponent, ParentKeyName, ReleaseType) are hidden. "Deinstallieren" starts the vendor's uninstaller
/// through the shell of Windows (PowerShell Start-Process: it asks for administrator rights itself when the uninstaller needs them) and records it as a
/// command – it cannot be undone. "Eintrag entfernen" removes an orphaned entry (its folder and its uninstaller are gone) into the backup.
///
/// macOS: the app bundles in /Applications (one level of sub folders too) and ~/Applications with the facts of their Info.plist and their size.
/// "Deinstallieren" moves the bundle and its leftovers in ~/Library (<see cref="LeftoverService.ForBundle"/>) into the backup – revertible; a bundle in
/// /Applications goes through the elevated helper (it may belong to root).
///
/// Every removal is a run of kind Programs; the policy DisableUninstall refuses all of it.
/// </summary>
public static class ProgramService
{
    public const string UninstallCleanerId = "programs.uninstall";
    public const string EntryCleanerId = "programs.entry";
    public const string AppCleanerId = "programs.app";
    public const string LeftoverCleanerId = "programs.leftovers";

    /// <summary>Exit codes of installers that mean "done, a restart finishes it" (MSI 3010, 1641).</summary>
    private static readonly int[] RestartCodes = [3010, 1641];

    private static readonly (string Key, InstallScope Scope, bool Is32Bit)[] UninstallKeys =
    [
        (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", InstallScope.AllUsers, false),
        (@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", InstallScope.AllUsers, true),
        (@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall", InstallScope.User, false),
        (@"HKCU\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", InstallScope.User, true),
    ];

    /// <summary>The apps of Apple that come from the App Store and can be removed (every other com.apple.* belongs to macOS).</summary>
    private static readonly string[] RemovableAppleApps =
    [
        "com.apple.dt.Xcode", "com.apple.iWork.Pages", "com.apple.iWork.Numbers", "com.apple.iWork.Keynote", "com.apple.garageband10", "com.apple.iMovieApp",
        "com.apple.FinalCut", "com.apple.logic10", "com.apple.motionapp", "com.apple.Compressor", "com.apple.mainstage3", "com.apple.TestFlight",
        "com.apple.configurator.ui",
    ];

    // ---- Reading --------------------------------------------------------------------------------------------------

    /// <summary>The installed programs of the machine, by name.</summary>
    public static async Task<IReadOnlyList<InstalledProgram>> ListAsync(CancellationToken cancellationToken = default)
    {
        var programs = Machine.IsWindows
            ? WindowsPrograms()
            : await Task.Run(() => MacProgramsAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return [.. programs.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The folders of the installed programs with their publisher (the startup entries take their publisher from here).</summary>
    internal static IReadOnlyList<(string Folder, string Publisher)> PublisherFolders()
    {
        if (!Machine.IsWindows)
        {
            return [];
        }

        return [.. WindowsPrograms()
            .Where(program => program.Publisher.Length > 0 && program.InstallLocation.Length > 0 && MachinePath.IsWindowsStyle(program.InstallLocation))
            .Select(program => (MachinePath.Normalize(program.InstallLocation), program.Publisher))];
    }

    /// <summary>
    /// The leftovers of a macOS app in ~/Library: what <see cref="LeftoverService.ForBundle"/> finds for its bundle id (named after it or one of its
    /// helpers "bundleId.*"; never one of Apple's, never ThixCleaner's).
    /// </summary>
    public static IReadOnlyList<ProgramLeftover> LeftoversOf(InstalledProgram program)
    {
        if (!Machine.IsMacOS || program.BundleId.Length == 0)
        {
            return [];
        }

        return [.. LeftoverService.ForUninstall(program.BundleId, program.BundlePath).Items.Select(item => new ProgramLeftover(item.Path, item.Root, item.IsFolder, item.Bytes))];
    }

    // ---- Removing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The pre-check for the confirmation: on macOS the bundle and its leftovers go into the backup (over the limit the person decides); on Windows the
    /// vendor's uninstaller cannot be backed up – "Endgültig".
    /// </summary>
    public static BackupPlan PlanUninstall(InstalledProgram program)
    {
        if (Machine.IsWindows)
        {
            return BackupService.Plan([new BackupNeed(Math.Max(1, program.SizeBytes ?? 1), CanBackUp: false)]);
        }

        var bundle = program.SizeBytes ?? Machine.Files.SizeOf(program.BundlePath);
        return BackupService.Plan([new BackupNeed(Math.Max(1, bundle)), .. LeftoversOf(program).Select(leftover => new BackupNeed(Math.Max(1, leftover.Bytes), Divisible: leftover.IsFolder))]);
    }

    /// <summary>The pre-check of "Eintrag entfernen" (a registry key: revertible unless "Nichts sichern").</summary>
    public static BackupPlan PlanRemoveEntry(InstalledProgram program) => BackupService.Plan([new BackupNeed(1024)]);

    /// <summary>
    /// "Rückgängig machen" of "Eintrag entfernen" or of a macOS "Deinstallieren": every item of the run goes back – what needs administrator rights
    /// (an entry of HKLM, an app of /Applications) through the elevated helper. A Windows uninstall has nothing to put back.
    /// </summary>
    public static Task<RevertResult> RevertAsync(Guid runId, CancellationToken cancellationToken = default) => RunRevert.AllAsync(runId, cancellationToken);

    /// <summary>
    /// "Deinstallieren". Windows: the vendor's uninstaller runs (final). macOS: the bundle and its leftovers into the backup (revertible); with the plan
    /// of <see cref="PlanUninstall"/> and the person's "Ohne Sicherung fortfahren" when it is over the limit.
    /// </summary>
    public static async Task<ChangeResult> UninstallAsync(InstalledProgram program, BackupPlan? plan = null, bool allowWithoutBackup = false,
        CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureUninstallAllowed();
        var current = await CurrentAsync(program, cancellationToken).ConfigureAwait(false);
        if (current.IsProtected)
        {
            throw new BusinessException(current.ProtectedReason);
        }

        if (!current.CanUninstall)
        {
            throw new BusinessException(F("Für „{0}“ gibt es kein Deinstallationsprogramm mehr – „Eintrag entfernen“ räumt den verwaisten Eintrag weg.",
                "There is no uninstaller for “{0}” anymore – “Remove entry” clears away the orphaned entry.", current.Name));
        }

        return Machine.IsWindows
            ? await UninstallWindowsAsync(current, cancellationToken).ConfigureAwait(false)
            : await UninstallMacAsync(current, plan, allowWithoutBackup, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>"Eintrag entfernen" (Windows): the uninstall entry of a program that is gone, into the backup (and registry.reg).</summary>
    public static async Task<ChangeResult> RemoveEntryAsync(InstalledProgram program, BackupPlan? plan = null, CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureUninstallAllowed();
        if (!Machine.IsWindows)
        {
            throw new BusinessException(T("Einträge zum Deinstallieren gibt es nur unter Windows.", "Uninstall entries exist only on Windows."));
        }

        var current = await CurrentAsync(program, cancellationToken).ConfigureAwait(false);
        if (!current.CanRemoveEntry)
        {
            throw new BusinessException(current.IsProtected
                ? current.ProtectedReason
                : F("„{0}“ ist noch installiert – bitte „Deinstallieren“, dann geht der Eintrag mit.",
                    "“{0}” is still installed – please “Uninstall”, then the entry goes with it.", current.Name));
        }

        var message = StartupService.WithBackup(T("Eintrag entfernt – er liegt in der Sicherung und in registry.reg.", "Entry removed – it is in the backup and in registry.reg."));
        var options = new ItemOptions { CleanerId = EntryCleanerId, Kind = RunItemKind.Program, Message = message };
        var session = BackupService.BeginRun(new RunStart(RunKind.Programs) { Plan = plan });
        try
        {
            await StartupService.ChangeAsync(session, RegistryPath.Hive(current.RegistryKey) == "HKLM", message,
                [(JobOperation.RemoveRegistryKey(current.RegistryKey, options), () => session.RemoveRegistryKey(current.RegistryKey, options))], cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            session.Complete(RunOutcome.Cancelled, F("Programme: Eintrag „{0}“ – abgebrochen", "Programs: entry “{0}” – cancelled", current.Name));
            throw;
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        var done = session.Items.Any(item => item.Outcome == RunItemOutcome.Removed);
        var run = session.Complete(summary: done
            ? F("Programme: Eintrag „{0}“ entfernt", "Programs: entry “{0}” removed", current.Name)
            : F("Programme: Eintrag „{0}“ nicht entfernt", "Programs: entry “{0}” not removed", current.Name));
        return new ChangeResult(run, session.Items);
    }

    /// <summary>"Im Ordner zeigen": the folder of the program (Windows: its folder or its uninstaller; macOS: the bundle) – in Explorer / Finder only on this computer.</summary>
    public static string Reveal(InstalledProgram program)
    {
        var path = RevealPathOf(program) ?? throw new BusinessException(F("Zu „{0}“ gibt es keinen Ordner mehr.", "For “{0}” there is no folder anymore.", program.Name));
        if (Machine.IsThisComputer)
        {
            FileSystemActions.Reveal(path);
        }

        return path;
    }

    /// <summary>What "Im Ordner zeigen" shows (null: nothing exists).</summary>
    public static string? RevealPathOf(InstalledProgram program)
    {
        if (program.BundlePath.Length > 0)
        {
            return Machine.Files.FolderExists(program.BundlePath) ? program.BundlePath : null;
        }

        if (program.InstallLocation.Length > 0 && ExpandedPath(program.InstallLocation) is { } location && Machine.Files.FolderExists(location))
        {
            return location;
        }

        var (uninstaller, _) = WindowsCommand.Split(WindowsCommand.Expand(program.UninstallCommand));
        return MachinePath.IsWindowsStyle(uninstaller) && Machine.Files.FileExists(uninstaller) ? uninstaller : null;
    }

    // ---- Windows --------------------------------------------------------------------------------------------------

    private static List<InstalledProgram> WindowsPrograms()
    {
        var programs = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // the drives are asked once for all entries (a drive that is not ready makes its programs "unknown", never "orphaned")
        using var drives = ProgramPaths.RememberDrives();
        foreach (var (key, scope, is32Bit) in UninstallKeys)
        {
            foreach (var name in SafeSubKeyNames(key))
            {
                InstalledProgram? program;
                try
                {
                    program = WindowsProgram(key, scope, is32Bit, name);
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
                {
                    // one entry a security or management agent closed to this user never hides the other programs
                    Log.Warning($"The uninstall entry {key}\\{name} could not be read: {exception.Message}");
                    continue;
                }

                if (program is not null && seen.Add($"{program.Name}|{program.Version}|{program.Scope}"))
                {
                    programs.Add(program);
                }
            }
        }

        return programs;
    }

    private static IReadOnlyList<string> SafeSubKeyNames(string key)
    {
        try
        {
            return Machine.Registry.SubKeyNames(key);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Warning($"The uninstall entries of {key} could not be read: {exception.Message}");
            return [];
        }
    }

    /// <summary>A path's state for "orphaned": present, certainly missing (ProgramPaths' careful rule), or unknown (a drive that is not ready, locked …).</summary>
    private static bool? Exists(TargetState state) => state switch
    {
        TargetState.Present => true,
        TargetState.Missing => false,
        _ => null,
    };

    private static InstalledProgram? WindowsProgram(string root, InstallScope scope, bool is32Bit, string keyName)
    {
        var key = RegistryPath.Combine(root, keyName);
        var values = Machine.Registry.Values(key).GroupBy(value => value.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        string Text(string name) => values.TryGetValue(name, out var value) ? (value.Text ?? value.Number?.ToString(CultureInfo.InvariantCulture) ?? "").Trim() : "";
        long? Number(string name) => values.TryGetValue(name, out var value)
            ? value.Number ?? (long.TryParse(value.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null)
            : null;

        var name = Text("DisplayName");
        if (name.Length == 0 || Number("SystemComponent") == 1 || Text("ParentKeyName").Length > 0
            || Text("ReleaseType") is "Update" or "Hotfix" or "Security Update" or "Service Pack")
        {
            return null;
        }

        var uninstall = Text("UninstallString");
        var quiet = Text("QuietUninstallString");
        var command = uninstall.Length > 0 ? uninstall : quiet;
        var (uninstaller, _) = WindowsCommand.Split(WindowsCommand.Expand(command));
        // "missing" is certain or nothing (ProgramPaths): a program on a drive that is not ready or locked is not orphaned
        bool? uninstallerExists = command.Length == 0 ? false
            : WindowsCommand.IsSystemProgram(uninstaller) || !MachinePath.IsWindowsStyle(uninstaller) ? null
            : Exists(ProgramPaths.StateOfCommand(command, out _));
        var location = Text("InstallLocation").Trim('"');
        var expandedLocation = ExpandedPath(location);
        bool? locationExists = expandedLocation is null ? null : Exists(ProgramPaths.StateOf(expandedLocation));
        var orphaned = uninstallerExists == false && locationExists != true;
        var self = keyName.Equals("ThixCleaner", StringComparison.OrdinalIgnoreCase) || name.Equals("ThixCleaner", StringComparison.OrdinalIgnoreCase);
        var noRemove = Number("NoRemove") == 1;
        var protectedReason = self
            ? T("ThixCleaner deinstallierst du über die Einstellungen von Windows (Apps › Installierte Apps).",
                "You uninstall ThixCleaner in the Settings of Windows (Apps › Installed apps).")
            : noRemove ? T("Der Hersteller lässt dieses Programm hier nicht deinstallieren (NoRemove).", "The vendor does not let this program be uninstalled here (NoRemove).") : "";
        return new InstalledProgram
        {
            Id = key,
            Name = name,
            Publisher = Text("Publisher"),
            Version = Text("DisplayVersion"),
            InstallDate = DateOf(Text("InstallDate")),
            SizeBytes = Number("EstimatedSize") is > 0 and var kilobytes ? kilobytes * 1024 : null,
            Scope = scope,
            RegistryKey = key,
            Is32Bit = is32Bit,
            UninstallCommand = uninstall,
            QuietUninstallCommand = quiet,
            InstallLocation = location,
            InstallLocationExists = locationExists,
            UninstallerExists = uninstallerExists,
            IsOrphaned = orphaned,
            IsProtected = protectedReason.Length > 0,
            ProtectedReason = protectedReason,
            CanUninstall = protectedReason.Length == 0 && command.Length > 0 && uninstallerExists != false,
            CanRemoveEntry = orphaned && !self,
        };
    }

    /// <summary>
    /// The vendor's uninstaller, started like Windows' own "Apps" page does: through the shell (PowerShell Start-Process), so it shows its window and asks
    /// for administrator rights itself when it needs them; the run waits for it (and what it starts). Recorded as a command – final.
    /// </summary>
    private static async Task<ChangeResult> UninstallWindowsAsync(InstalledProgram program, CancellationToken cancellationToken)
    {
        var command = program.UninstallCommand.Length > 0 ? program.UninstallCommand : program.QuietUninstallCommand;
        var (uninstaller, arguments) = WindowsCommand.Split(WindowsCommand.Expand(command));
        var options = new ItemOptions { CleanerId = UninstallCleanerId, Kind = RunItemKind.Program };
        var description = F("„{0}“ deinstallieren (Deinstallationsprogramm des Herstellers: {1})", "Uninstall “{0}” (the vendor’s uninstaller: {1})",
            program.Name, MachinePath.GetFileName(uninstaller));
        var session = BackupService.BeginRun(new RunStart(RunKind.Programs));
        if (Machine.Commands.Find("powershell") is null)
        {
            session.Skip(description, T("PowerShell fehlt – das Deinstallationsprogramm lässt sich nicht starten.", "PowerShell is missing – the uninstaller cannot be started."), options);
        }
        else
        {
            ProcessResult result;
            try
            {
                result = await Machine.Commands.RunAsync("powershell", ["-NoProfile", "-NonInteractive", "-EncodedCommand", EncodedCommand(StartScript(uninstaller, arguments))],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                session.Complete(RunOutcome.Cancelled, F("Programme: „{0}“ – abgebrochen", "Programs: “{0}” – cancelled", program.Name));
                throw;
            }
            catch (Exception exception)
            {
                BackupService.Abort(session, exception);
                throw;
            }

            if (result.ExitCode == ICommandRunner.DeclinedExitCode)
            {
                session.Skip(description, T("Administratorrechte abgelehnt – nichts deinstalliert.", "Administrator rights declined – nothing uninstalled."), options);
            }
            else
            {
                var restart = RestartCodes.Contains(result.ExitCode);
                var still = Machine.Registry.KeyExists(program.RegistryKey);
                var message = T("Das Deinstallationsprogramm des Herstellers ist gelaufen – endgültig, das lässt sich nicht rückgängig machen.",
                                  "The vendor’s uninstaller has run – permanent, this cannot be undone.")
                              + (restart ? T(" Ein Neustart schließt es ab.", " A restart completes it.") : "")
                              + (still && !restart
                                  ? T(" Der Eintrag ist noch da – vielleicht wurde das Deinstallieren abgebrochen.", " The entry is still there – maybe the uninstall was cancelled.")
                                  : "");
                session.RecordCommand(description, restart ? result with { ExitCode = 0 } : result, options with { Message = message });
            }
        }

        var done = session.Items.Any(item => item.Outcome == RunItemOutcome.Removed);
        var run = session.Complete(summary: done
            ? F("Programme: „{0}“ deinstalliert", "Programs: “{0}” uninstalled", program.Name)
            : F("Programme: „{0}“ nicht deinstalliert", "Programs: “{0}” not uninstalled", program.Name));
        return new ChangeResult(run, session.Items);
    }

    /// <summary>The script that starts the uninstaller through the shell and passes its exit code on (1223: the prompt for administrator rights was declined).</summary>
    internal static string StartScript(string program, string arguments)
    {
        var argumentList = arguments.Length > 0 ? $" -ArgumentList {PowerShellText(arguments)}" : "";
        return string.Join('\n',
            "$ErrorActionPreference = 'Stop'",
            "try {",
            $"  $process = Start-Process -FilePath {PowerShellText(program)}{argumentList} -Wait -PassThru",
            "  exit $process.ExitCode",
            "} catch {",
            "  $inner = $_.Exception; while ($inner.InnerException) { $inner = $inner.InnerException }",
            "  if ($inner -is [System.ComponentModel.Win32Exception] -and $inner.NativeErrorCode -eq 1223) { exit 1223 }",
            "  [Console]::Error.WriteLine($_.Exception.Message); exit 1",
            "}");
    }

    /// <summary>The script for "powershell -EncodedCommand" (Base64 of UTF-16): no quoting of the command line can break it.</summary>
    internal static string EncodedCommand(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    private static string PowerShellText(string text) => "'" + text.Replace("'", "''") + "'";

    private static string? ExpandedPath(string location)
    {
        if (location.Length == 0)
        {
            return null;
        }

        var expanded = WindowsCommand.Expand(location).Trim('"');
        return MachinePath.IsWindowsStyle(expanded) && !MachinePath.HasRelativeSegments(expanded) ? MachinePath.Normalize(expanded) : null;
    }

    /// <summary>"20261105" (the usual form), also "2026-11-05" and "11/5/2026".</summary>
    private static DateTimeOffset? DateOf(string text)
    {
        string[] formats = ["yyyyMMdd", "yyyy-MM-dd", "M/d/yyyy", "d.M.yyyy"];
        return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)
            ? new DateTimeOffset(date)
            : null;
    }

    // ---- macOS ----------------------------------------------------------------------------------------------------

    private static async Task<List<InstalledProgram>> MacProgramsAsync(CancellationToken cancellationToken)
    {
        var programs = new List<InstalledProgram>();
        foreach (var (folder, scope) in new[] { (KnownFolder.Applications, InstallScope.AllUsers), (KnownFolder.UserApplications, InstallScope.User) })
        {
            if (Machine.Paths[folder] is not { } root || !Machine.Files.FolderExists(root))
            {
                continue;
            }

            foreach (var bundle in BundlesIn(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                programs.Add(await BundleAsync(bundle, scope, cancellationToken).ConfigureAwait(false));
            }
        }

        return programs;
    }

    /// <summary>The .app folders of a folder and of its sub folders that are no bundle ("/Applications/Utilities", a vendor's folder).</summary>
    private static List<string> BundlesIn(string root)
    {
        var bundles = new List<string>();
        foreach (var entry in SafeList(root).Where(entry => entry.IsFolder))
        {
            if (IsBundle(entry.Path))
            {
                bundles.Add(entry.Path);
                continue;
            }

            bundles.AddRange(SafeList(entry.Path).Where(child => child.IsFolder && IsBundle(child.Path)).Select(child => child.Path));
        }

        return bundles;
    }

    private static async Task<InstalledProgram> BundleAsync(string bundle, InstallScope scope, CancellationToken cancellationToken)
    {
        var plist = await Plist.ReadAsync(MachinePath.Combine(bundle, "Contents", "Info.plist"), cancellationToken).ConfigureAwait(false);
        string? Value(string key) => plist is null ? null : Plist.String(plist, key) is { Length: > 0 } text ? text : null;
        var bundleId = Value("CFBundleIdentifier") ?? "";
        var name = Value("CFBundleDisplayName") ?? Value("CFBundleName") ?? MachinePath.GetNameWithoutExtension(bundle);
        var entry = Machine.Files.Info(bundle);
        var created = entry is { CreationTime: var creation } && creation > DateTimeOffset.MinValue.AddYears(1) ? creation : entry?.LastWriteTime;
        var protectedReason = bundleId.Equals(AccessPolicy.MacPolicyDomain, StringComparison.OrdinalIgnoreCase)
            ? T("ThixCleaner entfernst du, indem du die App in den Papierkorb legst.", "You remove ThixCleaner by moving the app to the Trash.")
            : bundleId.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase) && !RemovableAppleApps.Contains(bundleId, StringComparer.OrdinalIgnoreCase)
                ? T("Gehört zu macOS und lässt sich nicht entfernen.", "Belongs to macOS and cannot be removed.")
                : "";
        return new InstalledProgram
        {
            Id = bundle,
            Name = name,
            Publisher = StartupService.VendorOf(bundleId),
            Version = Value("CFBundleShortVersionString") ?? Value("CFBundleVersion") ?? "",
            InstallDate = created,
            SizeBytes = Machine.Files.SizeOf(bundle, cancellationToken),
            Scope = scope,
            BundleId = bundleId,
            BundlePath = bundle,
            Executable = Value("CFBundleExecutable") ?? name,
            IsProtected = protectedReason.Length > 0,
            ProtectedReason = protectedReason,
            CanUninstall = protectedReason.Length == 0,
        };
    }

    private static async Task<ChangeResult> UninstallMacAsync(InstalledProgram program, BackupPlan? plan, bool allowWithoutBackup, CancellationToken cancellationToken)
    {
        if (program.Executable.Length > 0 && Machine.Processes.IsRunning(program.Executable))
        {
            throw new BusinessException(F("„{0}“ läuft noch – bitte zuerst beenden.", "“{0}” is still running – please quit it first.", program.Name));
        }

        var root = MachinePath.GetParent(program.BundlePath)!;
        var data = JsonSerializer.Serialize(new { program.Name, program.BundleId, program.Version }, CleanerStore.Json);
        var message = StartupService.WithBackup(T("Deinstalliert – die App liegt in der Sicherung, „Rückgängig machen“ im Verlauf holt sie zurück.",
            "Uninstalled – the app is in the backup, “Undo” in History brings it back."));
        var options = new ItemOptions { CleanerId = AppCleanerId, Kind = RunItemKind.Program, Message = message, Data = data, KeepWhole = true };
        var asAdmin = Machine.Paths[KnownFolder.Applications] is { } applications && MachinePath.IsInside(program.BundlePath, applications);
        var session = BackupService.BeginRun(new RunStart(RunKind.Programs) { Plan = plan, AllowWithoutBackup = allowWithoutBackup });
        var removed = false;
        var withLeftovers = 0;
        try
        {
            await StartupService.ChangeAsync(session, asAdmin, message,
                [(JobOperation.RemoveFolder(program.BundlePath, root, options), () => session.RemoveFolder(program.BundlePath, root, options, cancellationToken))],
                cancellationToken).ConfigureAwait(false);

            // the leftovers go only with the app: a bundle that stayed (declined, over the limit, in use) keeps its data
            removed = !Machine.Files.FolderExists(program.BundlePath);
            // asked again now: the removal never trusts the list from before the confirmation
            foreach (var leftover in removed ? LeftoversOf(program) : [])
            {
                var leftoverOptions = new ItemOptions { CleanerId = LeftoverCleanerId, Message = StartupService.WithBackup(F("Rest von „{0}“ – in der Sicherung.", "Leftover of “{0}” – in the backup.", program.Name)) };
                var item = leftover.IsFolder
                    ? session.RemoveFolder(leftover.Path, leftover.Root, leftoverOptions, cancellationToken)
                    : session.RemoveFile(leftover.Path, leftover.Root, leftoverOptions);
                withLeftovers += item.Outcome == RunItemOutcome.Removed ? 1 : 0;
            }
        }
        catch (OperationCanceledException)
        {
            session.Complete(RunOutcome.Cancelled, F("Programme: „{0}“ – abgebrochen", "Programs: “{0}” – cancelled", program.Name));
            throw;
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        var summary = !removed ? F("Programme: „{0}“ nicht deinstalliert", "Programs: “{0}” not uninstalled", program.Name)
            : withLeftovers > 0 ? F("Programme: „{0}“ deinstalliert (mit {1})", "Programs: “{0}” uninstalled (with {1})",
                program.Name, GermanText.Count(withLeftovers, T("Rest", "leftover"), T("Resten", "leftovers")))
            : F("Programme: „{0}“ deinstalliert", "Programs: “{0}” uninstalled", program.Name);
        var run = session.Complete(summary: summary);
        return new ChangeResult(run, session.Items);
    }

    // ---- Both -----------------------------------------------------------------------------------------------------

    /// <summary>The program as the machine has it now – it must still be in one of the places of this service (a page cannot make it touch anything else).</summary>
    private static async Task<InstalledProgram> CurrentAsync(InstalledProgram program, CancellationToken cancellationToken)
    {
        InstalledProgram? current = null;
        if (Machine.IsWindows)
        {
            var parent = RegistryPath.Parent(program.Id);
            var place = UninstallKeys.FirstOrDefault(place => parent is not null && RegistryPath.AreEqual(place.Key, parent));
            if (place.Key is not null && Machine.Registry.KeyExists(program.Id))
            {
                current = WindowsProgram(place.Key, place.Scope, place.Is32Bit, RegistryPath.Name(program.Id));
            }
        }
        else if (IsInApplications(program.Id) && Machine.Files.FolderExists(program.Id))
        {
            current = await BundleAsync(program.Id, MachinePath.IsInside(program.Id, Machine.Paths[KnownFolder.Applications] ?? "/Applications") ? InstallScope.AllUsers : InstallScope.User,
                cancellationToken).ConfigureAwait(false);
        }

        return current ?? throw new BusinessException(F("„{0}“ gibt es nicht mehr – die Liste wird neu eingelesen.", "“{0}” no longer exists – the list is read again.", program.Name));
    }

    /// <summary>An .app bundle directly in /Applications or ~/Applications, or one folder below.</summary>
    private static bool IsInApplications(string bundle)
    {
        if (!IsBundle(bundle) || MachinePath.HasRelativeSegments(bundle) || MachinePath.GetParent(bundle) is not { } parent)
        {
            return false;
        }

        foreach (var folder in new[] { KnownFolder.Applications, KnownFolder.UserApplications })
        {
            if (Machine.Paths[folder] is { } root
                && (MachinePath.AreEqual(parent, root) || (MachinePath.GetParent(parent) is { } grandParent && MachinePath.AreEqual(grandParent, root) && !IsBundle(parent))))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBundle(string path) => MachinePath.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<FileEntry> SafeList(string folder)
    {
        try
        {
            return [.. Machine.Files.List(folder)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
