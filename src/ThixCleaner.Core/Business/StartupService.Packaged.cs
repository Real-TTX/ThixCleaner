using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The startup tasks of packaged apps (MSIX, Microsoft Store – the new Teams, the Xbox app …), which Task Manager lists besides the Run keys: the packages
/// of the person from "Get-AppxPackage" (<see cref="AppPackages"/>), the &lt;StartupTask&gt; of each manifest, the state Windows keeps per user in
/// HKCU\…\AppModel\SystemAppData\&lt;package family&gt;\&lt;task id&gt;, value "State" (0 off, 1 off by the person, 2 on, 3 off by a policy, 4 on by a
/// policy; without a value the manifest's Enabled). Enabling and disabling write only that value (2 / 1 like Task Manager) through
/// <see cref="RunSession.SetRegistryValue"/> – journaled and revertible; what a policy decides is only shown; a task is never deleted (it belongs to its
/// app and goes with it). "UserEnabledStartupOnce" beside it is deliberately left alone (docs/DESIGN.md › Startup of packaged apps): Windows makes it
/// itself (0) for every task, only the Settings app is reported to set it when the person enables a task, nothing shows Task Manager doing so, and
/// its meaning is undocumented (one report has a 0 keeping the new Teams from starting) – a value whose effect is unknown is not written.
/// The listing of the packages is a note when it is no JSON (<see cref="PackagesUnreadableNote"/>), never an empty list without a word.
/// </summary>
public static partial class StartupService
{
    /// <summary>Where Windows keeps the state of the startup tasks of packaged apps (per user).</summary>
    public const string PackagedStateRoot = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    /// <summary>The value of a task's state (DWORD, <see cref="PackagedTaskState"/>).</summary>
    public const string PackagedStateValue = "State";

    /// <summary>The key of a task's state: …\SystemAppData\&lt;package family&gt;\&lt;task id&gt;.</summary>
    public static string PackagedStateKey(string familyName, string taskId) => $@"{PackagedStateRoot}\{familyName}\{taskId}";

    /// <summary>The state of a task: its value "State" when it is one of the five, else what the manifest says.</summary>
    public static PackagedTaskState PackagedStateOf(RegistryValue? value, bool enabledInManifest) =>
        value is { Kind: RegistryKind.DWord, Number: >= 0 and <= 4 } ? (PackagedTaskState)(int)value.Number!.Value
        : enabledInManifest ? PackagedTaskState.Enabled
        : PackagedTaskState.Disabled;

    /// <summary>
    /// The note of the Autostart page when Get-AppxPackage gave no list (no JSON: PowerShell in the Constrained Language Mode) – the startup tasks of the
    /// packaged apps are unknown then, not none.
    /// </summary>
    public static string PackagesUnreadableNote => T("App-Pakete konnten nicht gelesen werden: PowerShell gab keine Liste zurück (etwa im eingeschränkten " +
                                                     "Sprachmodus, den ein Administrator vorgeben kann) – der Autostart der Apps aus dem Microsoft Store fehlt hier.",
                                                     "App packages could not be read: PowerShell returned no list (for example in the constrained language mode " +
                                                     "an administrator can enforce) – the startup of the apps from the Microsoft Store is missing here.");

    private static async Task<List<StartupEntry>> PackagedTasksAsync(List<string> notes, CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("powershell") is null)
        {
            notes.Add(T("Apps aus Paketen (Microsoft Store): PowerShell fehlt auf diesem Computer – ihr Autostart lässt sich nicht lesen.",
                "Apps from packages (Microsoft Store): PowerShell is missing on this computer – their startup cannot be read."));
            return [];
        }

        var result = await Machine.Commands.RunAsync("powershell", AppPackages.ListArguments, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && result.Output.Trim().Length == 0)
        {
            notes.Add(F("Die Apps aus Paketen (Microsoft Store) ließen sich nicht lesen: {0}", "The apps from packages (Microsoft Store) could not be read: {0}", result.Message));
            return [];
        }

        if (!AppPackages.TryParse(result.Output, out var packages))
        {
            // PowerShell answered, but with no list (the Constrained Language Mode an administrator enforces refuses the script): unknown, not empty
            Log.Warning($"The listing of the packaged apps was no JSON: {Shorten(result.Output.Trim().Length > 0 ? result.Output : result.Message)}");
            notes.Add(PackagesUnreadableNote);
            return [];
        }

        var entries = new List<StartupEntry>();
        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ManifestOf(package) is { } manifest)
            {
                entries.AddRange(manifest.StartupTasks.Where(task => IsPlainName(task.TaskId))
                    .Select(task => ReadPackagedEntry(package, manifest, task, notes)).OfType<StartupEntry>());
            }
        }

        return entries;
    }

    /// <summary>The entry of one task; null with a note when its state cannot be read (one such key never takes the whole list with it).</summary>
    private static StartupEntry? ReadPackagedEntry(AppPackages.Package package, AppPackages.Manifest manifest, AppPackages.StartupTask task, List<string> notes)
    {
        try
        {
            return PackagedEntry(package, manifest, task);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            var app = manifest.DisplayName.Length > 0 && !AppPackages.IsResourceReference(manifest.DisplayName) ? manifest.DisplayName : package.Name;
            notes.Add(F("Der Autostart der App „{0}“ (App-Paket) ließ sich nicht lesen: {1}", "The startup of the app “{0}” (app package) could not be read: {1}", app, exception.Message));
            return null;
        }
    }

    /// <summary>The manifest in the package's folder (null: none, unreadable, or without a startup task).</summary>
    private static AppPackages.Manifest? ManifestOf(AppPackages.Package package)
    {
        if (!IsPlainName(package.FamilyName) || !MachinePath.IsRooted(package.Location))
        {
            return null;
        }

        try
        {
            return AppPackages.ReadManifest(Machine.Files.ReadAllBytes(MachinePath.Combine(package.Location, AppPackages.ManifestName)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static StartupEntry PackagedEntry(AppPackages.Package package, AppPackages.Manifest manifest, AppPackages.StartupTask task)
    {
        var key = PackagedStateKey(package.FamilyName, task.TaskId);
        var state = PackagedStateOf(Machine.Registry.GetValue(key, PackagedStateValue), task.Enabled);
        var name = PackagedText(package, task.DisplayName) ?? PackagedText(package, task.AppDisplayName) ?? PackagedText(package, manifest.DisplayName) ?? package.Name;
        var program = task.Executable.Length > 0 && !MachinePath.HasRelativeSegments(task.Executable) ? MachinePath.Combine(package.Location, task.Executable) : null;
        var exists = ProgramExists(program);
        var byPolicy = state is PackagedTaskState.DisabledByPolicy or PackagedTaskState.EnabledByPolicy;
        return new StartupEntry
        {
            Id = $"{StartupSource.PackagedApp}|{package.FamilyName}|{task.TaskId}",
            Name = name,
            Command = program ?? name,
            ProgramPath = program,
            ProgramExists = exists,
            Publisher = PackagedText(package, manifest.PublisherDisplayName) ?? AppPackages.PublisherName(package.Publisher),
            Source = StartupSource.PackagedApp,
            Scope = InstallScope.User,
            Location = key,
            ValueName = PackagedStateValue,
            PackageFamilyName = package.FamilyName,
            TaskId = task.TaskId,
            TaskState = state,
            State = state is PackagedTaskState.Enabled or PackagedTaskState.EnabledByPolicy ? StartupState.Enabled : StartupState.Disabled,
            Impact = Estimate(name, program, exists),
            IsReadOnly = byPolicy,
            ReadOnlyReason = byPolicy
                ? F("Eine Richtlinie der Organisation legt fest, ob „{0}“ beim Anmelden startet – ThixCleaner ändert das nicht.",
                    "A policy of your organization sets whether “{0}” starts at sign-in – ThixCleaner does not change that.", name)
                : "",
            CanToggle = !byPolicy,
            CanDelete = false,
        };
    }

    /// <summary>
    /// "Aktivieren" / "Deaktivieren" of a packaged app's task: only its value "State" – 2, or 1 ("off by the person", so the app cannot switch it on again
    /// by itself), like Task Manager. The value before (or none) is kept in the run for the way back.
    /// </summary>
    private static Task<ChangeResult> SetPackagedStateAsync(StartupEntry entry, bool enabled, CancellationToken cancellationToken)
    {
        var key = PackagedStateKey(entry.PackageFamilyName, entry.TaskId);
        var value = RegistryValue.DWord(PackagedStateValue, (int)(enabled ? PackagedTaskState.Enabled : PackagedTaskState.DisabledByUser));
        var message = enabled
            ? T("Aktiviert – startet wieder bei der Anmeldung.", "Enabled – starts again at sign-in.")
            : T("Deaktiviert – startet nicht mehr bei der Anmeldung (wie im Task-Manager).", "Disabled – no longer starts at sign-in (as in Task Manager).");
        var options = new ItemOptions { CleanerId = CleanerId, Kind = RunItemKind.StartupEntry, Message = message };
        return RunAsync(entry, enabled ? T("aktiviert", "enabled") : T("deaktiviert", "disabled"), null, session =>
        {
            var item = session.SetRegistryValue(key, value, options);
            if (RunSession.DataOf(item) is { } data)
            {
                // the value's own name ("State") would name every such item in Verlauf the same: it carries the task's name
                session.Update(item with { Data = JsonSerializer.Serialize(data with { Name = entry.Name }, CleanerStore.Json) });
            }

            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>The packaged task as the machine has it now (read again – a page cannot name another key).</summary>
    private static async Task<StartupEntry?> CurrentPackagedAsync(StartupEntry entry, CancellationToken cancellationToken) =>
        (await PackagedTasksAsync([], cancellationToken).ConfigureAwait(false)).FirstOrDefault(candidate => candidate.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why a packaged app's task is not deleted.</summary>
    private static string PackagedNoDeleteReason(StartupEntry entry) =>
        F("„{0}“ ist der Autostart einer App aus einem Paket (Microsoft Store) – er lässt sich nur aktivieren und deaktivieren und geht mit der App, " +
          "wenn sie deinstalliert wird.",
          "“{0}” is the startup of an app from a package (Microsoft Store) – it can only be enabled and disabled and goes with the app " +
          "when it is uninstalled.", entry.Name);

    /// <summary>A text of the manifest as it is meant: a "ms-resource:" name looked up in the package (only on this computer), null when there is none.</summary>
    private static string? PackagedText(AppPackages.Package package, string text)
    {
        if (text.Trim().Length == 0)
        {
            return null;
        }

        if (!AppPackages.IsResourceReference(text))
        {
            return text.Trim();
        }

        return Machine.IsThisComputer && OperatingSystem.IsWindows() ? Platform.Windows.PackageResources.Resolve(package.FullName, package.Name, text) : null;
    }

    /// <summary>The beginning of a program's answer for the log (one line, at most 200 characters).</summary>
    private static string Shorten(string text)
    {
        var line = text.Trim().ReplaceLineEndings(" ");
        return line.Length <= 200 ? line : line[..200] + " …";
    }

    /// <summary>A name that can be one part of a registry key (no separator, no "." / "..").</summary>
    private static bool IsPlainName(string name) => name.Trim().Length > 0 && name.IndexOfAny(['\\', '/']) < 0 && name.Trim('.').Length > 0;
}
