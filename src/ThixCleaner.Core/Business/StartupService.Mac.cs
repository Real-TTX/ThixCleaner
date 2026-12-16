using System.Runtime.CompilerServices;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The macOS part of <see cref="StartupService"/>: LaunchAgents of the person (disable = the plist into the backup + "launchctl bootout"; enable = back
/// from the backup + "launchctl bootstrap"), /Library/LaunchAgents and /Library/LaunchDaemons (read only) and the login items of System Events
/// (osascript: listed with JavaScript for Automation as JSON, removed with AppleScript; the way back adds them again – the handler of
/// <see cref="RunItemKind.StartupEntry"/>, registered when ThixCleaner.Core loads).
/// </summary>
public static partial class StartupService
{
    public const string LaunchAgentCleanerId = "startup.launchagent";

    public const string LoginItemCleanerId = "startup.loginitem";

    /// <summary>The login items as JSON (name, path, hidden) – JavaScript for Automation, so a name with a comma cannot break the list.</summary>
    internal const string LoginItemsScript =
        "JSON.stringify(Application('System Events').loginItems().map(function (item) { return { name: item.name(), path: item.path(), hidden: item.hidden() }; }))";

    private static string NoBackupForDisable => T(
        "Deaktivieren legt den Eintrag in die Sicherung – unter der Einstellung „Nichts sichern“ geht das nicht. Löschen geht, ist dann aber endgültig.",
        "Disabling puts the entry into the backup – with the setting “Back up nothing”, that is not possible. Deleting is possible, but then permanent.");

    /// <summary>The way back of a login item: it is added again (registered once, when the module loads – a revert from the history needs it too).</summary>
#pragma warning disable CA2255 // the feature's way back must be known before any page of it was opened
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RegisterWayBack() => RevertService.RegisterHandler(RunItemKind.StartupEntry, RevertLoginItem);

    /// <summary>"tell application "System Events" to delete login item "Spotify"".</summary>
    internal static string DeleteLoginItemScript(string name) => $"tell application \"System Events\" to delete login item {AppleText(name)}";

    /// <summary>"tell application "System Events" to make login item at end with properties {path:"/Applications/Spotify.app", hidden:false}".</summary>
    internal static string AddLoginItemScript(string path, bool hidden) =>
        $"tell application \"System Events\" to make login item at end with properties {{path:{AppleText(path)}, hidden:{(hidden ? "true" : "false")}}}";

    private static int UserId => (Machine.IsThisComputer ? ElevationCheck.CurrentUserId() : null) ?? 501;

    /// <summary>
    /// Why osascript could not talk to System Events: a refused Apple event (-1743 errAEEventNotPermitted, -1744 the consent was not given)
    /// names the switch that allows it; anything else is osascript's own message.
    /// </summary>
    internal static string SystemEventsProblem(ProcessResult result)
    {
        var message = result.Message;
        var code = message.Contains("-1743", StringComparison.Ordinal) ? "-1743" : message.Contains("-1744", StringComparison.Ordinal) ? "-1744" : null;
        return code is null
            ? message
            : F("macOS hat ThixCleaner die Steuerung von „System Events“ nicht erlaubt ({0}) – unter Systemeinstellungen › Datenschutz & Sicherheit › " +
                "Automation bei ThixCleaner „System Events“ einschalten.",
                "macOS did not allow ThixCleaner to control “System Events” ({0}) – turn on “System Events” for ThixCleaner under System Settings › " +
                "Privacy & Security › Automation.", code);
    }

    // ---- Reading --------------------------------------------------------------------------------------------------

    private static async Task<List<StartupEntry>> ListMacAsync(List<string> notes, CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        if (Machine.Paths[KnownFolder.LaunchAgents] is { } user)
        {
            entries.AddRange(await LaunchAgentsAsync(user, StartupSource.LaunchAgent, InstallScope.User, notes, cancellationToken).ConfigureAwait(false));
        }

        if (Machine.Paths[KnownFolder.SystemLaunchAgents] is { } system)
        {
            entries.AddRange(await LaunchAgentsAsync(system, StartupSource.LaunchAgent, InstallScope.AllUsers, notes, cancellationToken).ConfigureAwait(false));
        }

        if (Machine.Paths[KnownFolder.SystemLaunchDaemons] is { } daemons)
        {
            entries.AddRange(await LaunchAgentsAsync(daemons, StartupSource.LaunchDaemon, InstallScope.AllUsers, notes, cancellationToken).ConfigureAwait(false));
        }

        entries.AddRange(DisabledInBackup());
        entries.AddRange(await LoginItemsAsync(notes, cancellationToken).ConfigureAwait(false));
        return entries;
    }

    private static async Task<List<StartupEntry>> LaunchAgentsAsync(string folder, StartupSource source, InstallScope scope, List<string> notes, CancellationToken cancellationToken)
    {
        List<FileEntry> files;
        try
        {
            files = Machine.Files.List(folder).Where(file => file.IsFile && MachinePath.GetExtension(file.Name).Equals(".plist", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            notes.Add(F("{0}: zum Lesen sind Administratorrechte nötig.", "{0}: reading needs administrator rights.", folder));
            return [];
        }
        catch (IOException exception)
        {
            notes.Add(F("{0} ließ sich nicht lesen: {1}", "{0} could not be read: {1}", folder, exception.Message));
            return [];
        }

        var entries = new List<StartupEntry>();
        foreach (var file in files)
        {
            entries.Add(await LaunchAgentEntryAsync(file.Path, source, scope, cancellationToken).ConfigureAwait(false));
        }

        return entries;
    }

    private static async Task<StartupEntry> LaunchAgentEntryAsync(string path, StartupSource source, InstallScope scope, CancellationToken cancellationToken)
    {
        var plist = await Plist.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        var fileName = MachinePath.GetFileName(path);
        var label = (plist is null ? null : Plist.String(plist, "Label")) ?? MachinePath.GetNameWithoutExtension(fileName);
        var arguments = plist is null ? [] : Plist.Strings(plist, "ProgramArguments");
        var program = (plist is null ? null : Plist.String(plist, "Program")) ?? arguments.FirstOrDefault();
        var command = arguments.Count > 0 ? CommandLine.Join(arguments) : program ?? "";
        var rooted = program is not null && MachinePath.IsRooted(program) ? MachinePath.Normalize(program) : null;
        var exists = ProgramExists(rooted);
        var disabledInPlist = plist is not null && Plist.Bool(plist, "Disabled") == true;
        // ThixCleaner's own LaunchAgent: "launchctl bootout" would end the running ThixCleaner itself – it is switched in the settings
        var own = scope == InstallScope.User && label.Equals(AutostartService.LaunchAgentLabel, StringComparison.OrdinalIgnoreCase);
        var readOnly = scope == InstallScope.AllUsers || own;
        var name = rooted is not null ? MachinePath.GetNameWithoutExtension(rooted) : label;
        return new StartupEntry
        {
            Id = $"{source}|{path}",
            Name = name,
            Command = command,
            ProgramPath = rooted,
            ProgramExists = exists,
            Publisher = VendorOf(label),
            Source = source,
            Scope = scope,
            Location = MachinePath.GetParent(path) ?? "",
            ValueName = fileName,
            FilePath = path,
            Label = label,
            State = disabledInPlist ? StartupState.Disabled : StartupState.Enabled,
            Impact = Estimate(name, rooted, exists),
            IsReadOnly = readOnly,
            ReadOnlyReason = !readOnly ? ""
                : own ? OwnEntryReason
                : source == StartupSource.LaunchDaemon
                    ? T("LaunchDaemons sind Dienste für den ganzen Mac – ThixCleaner zeigt sie nur an.",
                        "LaunchDaemons are services for the whole Mac – ThixCleaner only shows them.")
                    : T("Startobjekte für alle Benutzer (/Library/LaunchAgents) gehören zu Programmen, die mit Administratorrechten installiert wurden – ThixCleaner zeigt sie nur an.",
                        "Startup items for all users (/Library/LaunchAgents) belong to programs installed with administrator rights – ThixCleaner only shows them."),
            RequiresAdmin = scope == InstallScope.AllUsers,
            CanToggle = !readOnly && !disabledInPlist,
            CanDelete = !readOnly,
        };
    }

    /// <summary>
    /// How many disabled LaunchAgents and login items live only in a backup (of the run <paramref name="runId"/>, or of every run): deleting that
    /// backup removes them for good – "Aktivieren" is gone with it. Always 0 on Windows (a disabled entry stays in StartupApproved).
    /// </summary>
    public static int DisabledInBackupCount(Guid? runId = null) =>
        Machine.IsMacOS ? DisabledInBackup().Count(entry => runId is null || entry.BackupRunId == runId) : 0;

    /// <summary>The LaunchAgents and login items ThixCleaner disabled: they lie in the backup of a run until "Aktivieren" or until the backup expires.</summary>
    private static List<StartupEntry> DisabledInBackup()
    {
        var entries = new List<StartupEntry>();
        foreach (var run in BackupService.LocalRuns().Where(run => run.Kind == RunKind.Startup && run.HasBackup))
        {
            foreach (var item in CleanerStore.LoadItems(run.Id).Where(item => item is { Kind: RunItemKind.StartupEntry, Outcome: RunItemOutcome.Removed, Revertible: true }))
            {
                if (ItemDataOf(item) is { Action: "disable" } data && DisabledEntry(run, item, data) is { } entry)
                {
                    entries.Add(entry);
                }
            }
        }

        return entries;
    }

    private static StartupEntry? DisabledEntry(CleanRun run, RunItem item, StartupItemData data)
    {
        var isLoginItem = data.Entry == "loginItem";
        if (!isLoginItem && data.Entry != "launchAgent")
        {
            return null;
        }

        var program = isLoginItem ? data.Path : CommandLine.Split(data.Command).FirstOrDefault();
        var rooted = program is not null && MachinePath.IsRooted(program) ? MachinePath.Normalize(program) : null;
        var exists = ProgramExists(rooted);
        return new StartupEntry
        {
            Id = isLoginItem ? $"{StartupSource.LoginItem}|{data.Name}" : $"{StartupSource.LaunchAgent}|{data.Path}",
            Name = isLoginItem ? data.Name : rooted is not null ? MachinePath.GetNameWithoutExtension(rooted) : data.Label,
            Command = isLoginItem ? data.Path : data.Command,
            ProgramPath = rooted,
            ProgramExists = exists,
            Publisher = VendorOf(data.Label),
            Source = isLoginItem ? StartupSource.LoginItem : StartupSource.LaunchAgent,
            Scope = InstallScope.User,
            Location = isLoginItem ? "System Events" : MachinePath.GetParent(data.Path) ?? "",
            ValueName = isLoginItem ? data.Name : MachinePath.GetFileName(data.Path),
            FilePath = isLoginItem ? null : data.Path,
            Label = data.Label,
            Hidden = data.Hidden,
            State = StartupState.Disabled,
            DisabledAt = item.CreateDate,
            Impact = Estimate(data.Name, rooted, exists),
            CanToggle = true,
            CanDelete = false,
            BackupRunId = run.Id,
            BackupItemId = item.Id,
            BackupExpiresAt = run.BackupExpiresAt,
        };
    }

    private static async Task<List<StartupEntry>> LoginItemsAsync(List<string> notes, CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("osascript") is null)
        {
            notes.Add(T("Anmeldeobjekte: osascript ist auf diesem Mac nicht vorhanden.", "Login items: osascript is not available on this Mac."));
            return [];
        }

        var result = await Machine.Commands.RunAsync("osascript", ["-l", "JavaScript", "-e", LoginItemsScript], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            notes.Add(F("Anmeldeobjekte ließen sich nicht lesen: {0}", "Login items could not be read: {0}", SystemEventsProblem(result)));
            return [];
        }

        var entries = new List<StartupEntry>();
        foreach (var (name, path, hidden) in ParseLoginItems(result.Output))
        {
            var exists = MachinePath.IsRooted(path) ? Machine.Files.Info(path) is not null : (bool?)null;
            var bundle = MachinePath.IsRooted(path) ? await Plist.ReadAsync(MachinePath.Combine(path, "Contents", "Info.plist"), cancellationToken).ConfigureAwait(false) : null;
            var bundleId = bundle is null ? "" : Plist.String(bundle, "CFBundleIdentifier") ?? "";
            entries.Add(new StartupEntry
            {
                Id = $"{StartupSource.LoginItem}|{name}",
                Name = name,
                Command = path,
                ProgramPath = MachinePath.IsRooted(path) ? path : null,
                ProgramExists = exists,
                Publisher = VendorOf(bundleId),
                Source = StartupSource.LoginItem,
                Scope = InstallScope.User,
                Location = "System Events",
                ValueName = name,
                Label = bundleId,
                Hidden = hidden,
                State = StartupState.Enabled,
                Impact = Estimate(name, MachinePath.IsRooted(path) ? path : null, exists),
                CanToggle = true,
                CanDelete = true,
            });
        }

        return entries;
    }

    /// <summary>The JSON of <see cref="LoginItemsScript"/> (an empty list when the text is none).</summary>
    internal static List<(string Name, string Path, bool Hidden)> ParseLoginItems(string json)
    {
        var items = new List<(string, string, bool)>();
        try
        {
            using var document = JsonDocument.Parse(json.Trim() is { Length: > 0 } text ? text : "[]");
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return items;
            }

            foreach (var element in document.RootElement.EnumerateArray())
            {
                var name = element.TryGetProperty("name", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                var path = element.TryGetProperty("path", out var where) && where.ValueKind == JsonValueKind.String ? where.GetString() ?? "" : "";
                var hidden = element.TryGetProperty("hidden", out var flag) && flag.ValueKind == JsonValueKind.True;
                if (name.Length > 0)
                {
                    items.Add((name, path, hidden));
                }
            }
        }
        catch (JsonException)
        {
        }

        return items;
    }

    private static async Task<StartupEntry?> CurrentMacAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        if (entry.BackupItemId is { } itemId)
        {
            return DisabledInBackup().FirstOrDefault(disabled => disabled.BackupItemId == itemId);
        }

        switch (entry.Source)
        {
            case StartupSource.LaunchAgent:
                var folder = Machine.Paths[KnownFolder.LaunchAgents];
                var file = entry.FilePath;
                return folder is not null && file is not null && !MachinePath.HasRelativeSegments(file) && MachinePath.GetParent(file) is { } parent
                       && MachinePath.AreEqual(parent, folder) && Machine.Files.FileExists(file)
                    ? await LaunchAgentEntryAsync(file, StartupSource.LaunchAgent, InstallScope.User, cancellationToken).ConfigureAwait(false)
                    : null;
            case StartupSource.LoginItem:
                return (await LoginItemsAsync([], cancellationToken).ConfigureAwait(false)).FirstOrDefault(item => item.Id == entry.Id);
            default:
                return null;
        }
    }

    // ---- Changing -------------------------------------------------------------------------------------------------

    private static Task<ChangeResult> DisableLaunchAgentAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        EnsureBackupForDisable();
        var options = LaunchAgentOptions(entry, "disable", T("Deaktiviert – der LaunchAgent liegt in der Sicherung, „Aktivieren“ holt ihn zurück.",
            "Disabled – the LaunchAgent is in the backup, “Enable” brings it back."));
        return RunAsync(entry, T("deaktiviert", "disabled"), null, async session =>
        {
            await LaunchctlAsync(session, "bootout", entry.FilePath!, cancellationToken).ConfigureAwait(false);
            session.RemoveFile(entry.FilePath!, entry.Location, options);
        }, cancellationToken);
    }

    private static Task<ChangeResult> DeleteLaunchAgentAsync(StartupEntry entry, BackupPlan? plan, CancellationToken cancellationToken)
    {
        var options = LaunchAgentOptions(entry, "delete", WithBackup(T("Gelöscht – der LaunchAgent liegt in der Sicherung.", "Deleted – the LaunchAgent is in the backup.")));
        return RunAsync(entry, T("gelöscht", "deleted"), plan, async session =>
        {
            await LaunchctlAsync(session, "bootout", entry.FilePath!, cancellationToken).ConfigureAwait(false);
            session.RemoveFile(entry.FilePath!, entry.Location, options);
        }, cancellationToken);
    }

    private static ItemOptions LaunchAgentOptions(StartupEntry entry, string action, string? message) => new()
    {
        CleanerId = LaunchAgentCleanerId,
        Kind = RunItemKind.StartupEntry,
        Message = message,
        Data = DataOf(new StartupItemData { Entry = "launchAgent", Action = action, Name = entry.Name, Path = entry.FilePath ?? "", Label = entry.Label, Command = entry.Command }),
    };

    /// <summary>
    /// A login item is removed through System Events; the item keeps its path, so the way back adds it again. Disabling needs that (not under "Nichts
    /// sichern"); deleting under "Nichts sichern" is final.
    /// </summary>
    private static Task<ChangeResult> RemoveLoginItemAsync(StartupEntry entry, bool disable, CancellationToken cancellationToken, BackupPlan? plan = null)
    {
        if (disable)
        {
            EnsureBackupForDisable();
        }

        var keep = disable || AccessGuard.EffectiveBackupMode != BackupMode.None;
        var path = entry.ProgramPath ?? entry.Command;
        return RunAsync(entry, disable ? T("deaktiviert", "disabled") : T("gelöscht", "deleted"), plan, async session =>
        {
            var location = F("Anmeldeobjekt „{0}“ ({1})", "Login item “{0}” ({1})", entry.Name, path);
            if (Machine.Commands.Find("osascript") is null)
            {
                session.Skip(location, T("osascript ist auf diesem Mac nicht vorhanden.", "osascript is not available on this Mac."), new ItemOptions { CleanerId = LoginItemCleanerId, Kind = RunItemKind.StartupEntry });
                return;
            }

            var result = await Machine.Commands.RunAsync("osascript", ["-e", DeleteLoginItemScript(entry.ValueName)], cancellationToken: cancellationToken).ConfigureAwait(false);
            var done = result.Succeeded;
            var message = !done ? F("Fehlgeschlagen: {0}", "Failed: {0}", SystemEventsProblem(result))
                : disable ? T("Deaktiviert – das Anmeldeobjekt ist im Journal, „Aktivieren“ legt es wieder an.", "Disabled – the login item is in the journal, “Enable” adds it again.")
                : keep ? T("Gelöscht – „Rückgängig machen“ im Verlauf legt es wieder an.", "Deleted – “Undo” in History adds it again.")
                : T("Ohne Sicherung entfernt (Einstellung „Nichts sichern“).", "Removed without a backup (setting “Back up nothing”).");
            session.Record(new RunItem
            {
                Kind = RunItemKind.StartupEntry,
                CleanerId = LoginItemCleanerId,
                Location = location,
                Outcome = done ? RunItemOutcome.Removed : RunItemOutcome.Failed,
                BackedUp = done && keep,
                Revertible = done && keep,
                Message = message,
                Data = DataOf(new StartupItemData { Entry = "loginItem", Action = disable ? "disable" : "delete", Name = entry.ValueName, Path = path, Label = entry.Label, Hidden = entry.Hidden }),
                SyncState = SyncState.LocalOnly,
            });
        }, cancellationToken);
    }

    /// <summary>"Aktivieren" of a disabled LaunchAgent or login item: its item of the run goes back (the plist from the backup, the login item added again).</summary>
    private static async Task<ChangeResult> EnableFromBackupAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        if (entry is not { BackupRunId: { } runId, BackupItemId: { } itemId })
        {
            throw new BusinessException(F("„{0}“ liegt in keiner Sicherung.", "“{0}” is in no backup.", entry.Name));
        }

        var revert = RevertService.RevertItems(runId, [itemId]);
        var item = revert.Items.FirstOrDefault(candidate => candidate.Id == itemId)
                   ?? throw new BusinessException(F("„{0}“ ließ sich nicht zurückholen.", "“{0}” could not be brought back.", entry.Name));
        if (item.Outcome == RunItemOutcome.Restored && entry.Source == StartupSource.LaunchAgent && Machine.Commands.Find("launchctl") is not null)
        {
            var result = await Machine.Commands.RunAsync("launchctl", ["bootstrap", $"gui/{UserId}", item.Location], cancellationToken: cancellationToken).ConfigureAwait(false);
            item = item with
            {
                Message = result.Succeeded
                    ? T("Aktiviert – der LaunchAgent ist zurück und geladen.", "Enabled – the LaunchAgent is back and loaded.")
                    : F("Aktiviert – der LaunchAgent ist zurück und startet bei der nächsten Anmeldung (launchctl: {0}).",
                        "Enabled – the LaunchAgent is back and starts at the next sign-in (launchctl: {0}).", result.Message),
            };
        }
        else if (item.Outcome == RunItemOutcome.Restored)
        {
            item = item with { Message = T("Aktiviert – das Anmeldeobjekt ist wieder angelegt.", "Enabled – the login item is added again.") };
        }

        return new ChangeResult(revert.Run, [item]);
    }

    /// <summary>"launchctl bootout / bootstrap gui/&lt;uid&gt; &lt;plist&gt;" – into the protocol of the run (a LaunchAgent that was not loaded is no failure).</summary>
    private static async Task LaunchctlAsync(RunSession session, string verb, string plist, CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("launchctl") is null)
        {
            session.Log($"launchctl ist nicht vorhanden – „{MachinePath.GetFileName(plist)}“ läuft bis zur nächsten Anmeldung weiter.");
            return;
        }

        var result = await Machine.Commands.RunAsync("launchctl", [verb, $"gui/{UserId}", plist], cancellationToken: cancellationToken).ConfigureAwait(false);
        session.Log(result.Succeeded
            ? $"launchctl {verb} gui/{UserId} {plist}"
            : $"launchctl {verb} gui/{UserId} {plist} meldete {result.ExitCode}: {result.Message} (war vermutlich nicht geladen)");
    }

    private static void EnsureBackupForDisable()
    {
        if (AccessGuard.EffectiveBackupMode == BackupMode.None)
        {
            throw new BusinessException(NoBackupForDisable);
        }
    }

    /// <summary>The message of a removal that went into the backup – none under "Nichts sichern" (the session then says "Ohne Sicherung").</summary>
    internal static string? WithBackup(string message) => AccessGuard.EffectiveBackupMode == BackupMode.None ? null : message;

    /// <summary>The way back of a login item (<see cref="RevertService"/>): System Events adds it again.</summary>
    private static string? RevertLoginItem(RunItem item)
    {
        if (ItemDataOf(item) is not { Entry: "loginItem" } data)
        {
            return T("Dafür gibt es keine Sicherung.", "There is no backup of it.");
        }

        if (!Machine.IsMacOS)
        {
            return T("Anmeldeobjekte gibt es nur unter macOS.", "Login items exist only on macOS.");
        }

        if (Machine.Commands.Find("osascript") is null)
        {
            return T("osascript ist auf diesem Mac nicht vorhanden.", "osascript is not available on this Mac.");
        }

        var result = Machine.Commands.RunAsync("osascript", ["-e", AddLoginItemScript(data.Path, data.Hidden)]).GetAwaiter().GetResult();
        return result.Succeeded ? null : F("Das Anmeldeobjekt ließ sich nicht wieder anlegen: {0}", "The login item could not be added again: {0}", SystemEventsProblem(result));
    }

    /// <summary>The maker of a bundle id or label ("com.spotify.webhelper" → "Spotify", "com.apple.…" → "Apple"); "" when it is none.</summary>
    internal static string VendorOf(string bundleId)
    {
        var parts = bundleId.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[0].ToLowerInvariant() is not ("com" or "org" or "net" or "io" or "info" or "de" or "us" or "co" or "app" or "dev"))
        {
            return "";
        }

        var vendor = parts[1];
        return vendor.Length == 0 ? "" : char.ToUpperInvariant(vendor[0]) + vendor[1..];
    }

    private static string AppleText(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
