using System.Text.RegularExpressions;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "App-Reste" (macOS – docs/DESIGN.md › App leftovers): the folders and files named after a bundle id ("com.vendor.App") in ~/Library
/// (Application Support, Caches, Preferences/*.plist, Containers, Saved Application State, HTTPStorages, WebKit, Logs, LaunchAgents) whose app is
/// not installed, grouped by the app with their size; removed into the backup in ONE run (<see cref="RunKind.Leftovers"/>), revertible.
///
/// Careful by rule – never a leftover: anything of Apple (com.apple.*), of ThixCleaner itself, of an installed app (/Applications and
/// ~/Applications with their sub folders, or wherever Spotlight finds it: mdfind kMDItemCFBundleIdentifier), of a helper of one
/// ("com.vendor.App.helper"), of another app of the same vendor ("com.google.Keystone" while Chrome is there) or of an app whose name it carries;
/// and when Spotlight cannot answer, nothing is a leftover. <see cref="ForBundle"/> gives the leftovers of one app, whether it is installed or not
/// (the uninstall of the programs area).
/// </summary>
public static partial class LeftoverService
{
    public const string CleanerId = "leftovers";

    /// <summary>ThixCleaner's own bundle id (never a leftover of itself).</summary>
    public const string OwnBundleId = AccessPolicy.MacPolicyDomain;

    /// <summary>The endings a name has besides the bundle id ("com.x.App.plist", "com.x.App.savedState", "com.x.App.binarycookies").</summary>
    private static readonly string[] NameEndings = [".plist", ".savedState", ".binarycookies"];

    /// <summary>Generic last parts of a bundle id that say nothing about the app ("com.spotify.client" is "Spotify").</summary>
    private static readonly HashSet<string> GenericParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "client", "desktop", "mac", "macos", "osx", "helper", "agent", "main", "application", "xos",
    };

    /// <summary>Every area, in the order of the page.</summary>
    public static IReadOnlyList<LeftoverArea> Areas { get; } = Enum.GetValues<LeftoverArea>();

    /// <summary>The folder of an area on the machine (null when it has none, e.g. on Windows).</summary>
    public static string? FolderOf(LeftoverArea area)
    {
        var library = Machine.Paths[KnownFolder.Library];
        return area switch
        {
            LeftoverArea.ApplicationSupport => Machine.Paths[KnownFolder.ApplicationSupport],
            LeftoverArea.Caches => Machine.Paths[KnownFolder.LibraryCaches],
            LeftoverArea.Preferences => Machine.Paths[KnownFolder.Preferences],
            LeftoverArea.Containers => Machine.Paths[KnownFolder.Containers],
            LeftoverArea.SavedApplicationState => library is null ? null : MachinePath.Combine(library, "Saved Application State"),
            LeftoverArea.HttpStorages => library is null ? null : MachinePath.Combine(library, "HTTPStorages"),
            LeftoverArea.WebKit => library is null ? null : MachinePath.Combine(library, "WebKit"),
            LeftoverArea.Logs => Machine.Paths[KnownFolder.LibraryLogs],
            _ => Machine.Paths[KnownFolder.LaunchAgents],
        };
    }

    /// <summary>"com.vendor.App": at least three parts of letters, digits, "-" and "_", the first one a domain ending ("com", "org", "us" …).</summary>
    public static bool IsBundleId(string name) => BundleIdPattern().IsMatch(name);

    /// <summary>Whether the bundle id is never a leftover: Apple's and ThixCleaner's own.</summary>
    public static bool IsProtected(string bundleId) =>
        bundleId.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase) || bundleId.Equals(OwnBundleId, StringComparison.OrdinalIgnoreCase)
        || bundleId.StartsWith(OwnBundleId + ".", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The leftovers of apps that are not installed, the biggest first (reads only; Spotlight is asked for every bundle id not found in the
    /// Applications folders). Throws a <see cref="BusinessException"/> on Windows.
    /// </summary>
    public static async Task<IReadOnlyList<LeftoverGroup>> ScanAsync(CancellationToken cancellationToken = default)
    {
        EnsureMacOS();
        if (!await SpotlightAnswersAsync(cancellationToken).ConfigureAwait(false))
        {
            // Spotlight is off, still indexing or blind for this volume: "nothing found" would mean nothing – nothing is reported
            Log.Warning("Spotlight does not answer (it finds not even the Finder): app leftovers are not reported");
            return [];
        }

        var installed = FindInstalledApps(cancellationToken);
        var groups = new List<LeftoverGroup>();
        foreach (var (bundleId, found) in Candidates(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsProtected(bundleId) || installed.Covers(bundleId) || await IsFoundBySpotlightAsync(bundleId, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            // measured only now: the containers of Apple's and of installed apps can be big, they are never read
            groups.Add(new LeftoverGroup { BundleId = bundleId, Name = NameOf(bundleId), Items = [.. found.Select(entry => ItemOf(entry, cancellationToken))] });
        }

        return [.. groups.OrderByDescending(group => group.Bytes).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// What the app of <paramref name="bundleId"/> keeps in ~/Library (its folders and files and those of its helpers "bundleId.*"), whether it is
    /// installed or not – for the uninstall of an app. Nothing for Apple's apps and ThixCleaner itself.
    /// </summary>
    public static LeftoverGroup ForBundle(string bundleId)
    {
        EnsureMacOS();
        var id = bundleId.Trim();
        if (!IsBundleId(id) || IsProtected(id))
        {
            return new LeftoverGroup { BundleId = id, Name = NameOf(id) };
        }

        var items = Entries(CancellationToken.None).Where(entry => BelongsTo(entry.Id, id)).Select(entry => ItemOf(entry, CancellationToken.None)).ToList();
        return new LeftoverGroup { BundleId = id, Name = NameOf(id), Items = items };
    }

    /// <summary>
    /// The leftovers the uninstall of the app at <paramref name="bundlePath"/> takes: <see cref="ForBundle"/> without what belongs to another
    /// installed app – an edition whose id begins with this one ("com.google.Chrome.canary" of "com.google.Chrome") with its helpers – and nothing
    /// at all while another copy with the same id is installed (the data is shared).
    /// </summary>
    public static LeftoverGroup ForUninstall(string bundleId, string bundlePath)
    {
        var group = ForBundle(bundleId);
        if (group.Items.Count == 0)
        {
            return group;
        }

        var others = InstalledBundles(CancellationToken.None).Where(bundle => !MachinePath.AreEqual(bundle.Path, bundlePath)).Select(bundle => bundle.Id).ToList();
        if (others.Contains(group.BundleId, StringComparer.OrdinalIgnoreCase))
        {
            return group with { Items = [] };
        }

        var editions = others.Where(other => other.StartsWith(group.BundleId + ".", StringComparison.OrdinalIgnoreCase)).ToList();
        if (editions.Count == 0)
        {
            return group;
        }

        var ids = Entries(CancellationToken.None).GroupBy(entry => entry.Entry.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(found => found.Key, found => found.First().Id, StringComparer.OrdinalIgnoreCase);
        return group with
        {
            Items = [.. group.Items.Where(item => !ids.TryGetValue(item.Path, out var id)
                                                  || id.Equals(group.BundleId, StringComparison.OrdinalIgnoreCase)
                                                  || !editions.Any(edition => BelongsTo(id, edition)))],
        };
    }

    /// <summary>The app bundles in /Applications and ~/Applications (one level of sub folders too) with their bundle ids.</summary>
    private static List<(string Id, string Path)> InstalledBundles(CancellationToken cancellationToken)
    {
        var bundles = new List<(string Id, string Path)>();
        void Collect(string folder, int depth)
        {
            foreach (var entry in ListOrNothing(folder).Where(entry => entry.IsFolder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    if (BundleIdOf(entry.Path) is { } id)
                    {
                        bundles.Add((id, entry.Path));
                    }
                }
                else if (depth > 1)
                {
                    Collect(entry.Path, depth - 1);
                }
            }
        }

        foreach (var folder in new[] { Machine.Paths[KnownFolder.Applications], Machine.Paths[KnownFolder.UserApplications] }.OfType<string>())
        {
            Collect(folder, 2);
        }

        return bundles;
    }

    /// <summary>The pre-check of the confirmation.</summary>
    public static BackupPlan Plan(IEnumerable<LeftoverGroup> groups) =>
        BackupService.Plan(groups.SelectMany(group => group.Items).Select(item => new BackupNeed(item.Bytes, Divisible: item.IsFolder)));

    /// <summary>
    /// Removes the chosen groups (or the chosen items of them) in one run into the backup and returns it (completed). Each item is checked again
    /// (it must lie directly in an area folder and carry the bundle id of its group); a group whose app is installed by now is skipped.
    /// Never Apple's. Throws a <see cref="BusinessException"/> on Windows and without anything chosen.
    /// </summary>
    public static CleanRun Remove(IReadOnlyCollection<LeftoverGroup> groups, BackupPlan? plan = null, bool allowWithoutBackup = false,
        CancellationToken cancellationToken = default)
    {
        EnsureMacOS();
        if (groups.Sum(group => group.Items.Count) == 0)
        {
            throw new BusinessException(T("Bitte zuerst die App-Reste auswählen, die entfernt werden sollen.", "Please select the app leftovers to remove first."));
        }

        var installed = FindInstalledApps(cancellationToken);
        var session = BackupService.BeginRun(new RunStart(RunKind.Leftovers) { Plan = plan, AllowWithoutBackup = allowWithoutBackup });
        session.Log($"App-Reste von {GermanText.Count(groups.Count, "App", "Apps")} ausgewählt.");
        try
        {
            foreach (var group in groups)
            {
                var options = new ItemOptions { CleanerId = CleanerId };
                var refusal = !IsBundleId(group.BundleId) ? T("Das ist keine Bundle-ID einer App.", "This is not the bundle ID of an app.")
                    : IsProtected(group.BundleId) ? T("Daten von Apple und von ThixCleaner werden nie entfernt.", "Data of Apple and of ThixCleaner is never removed.")
                    : installed.Covers(group.BundleId) ? F("„{0}“ ist installiert – übersprungen.", "“{0}” is installed – skipped.", group.Name)
                    : null;
                foreach (var item in group.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var reason = refusal ?? RefusalOf(item, group.BundleId);
                    if (reason is not null)
                    {
                        session.Skip(item.Path, reason, options with { Kind = item.IsFolder ? RunItemKind.Folder : RunItemKind.File });
                    }
                    else if (Machine.Files.TryInfo(item.Path, out _) is { IsFolder: true })
                    {
                        session.RemoveFolder(item.Path, item.Root, options, cancellationToken);
                    }
                    else
                    {
                        session.RemoveFile(item.Path, item.Root, options);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            return session.Complete(RunOutcome.Cancelled);
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        return session.Complete();
    }

    /// <summary>"Rückgängig machen": every folder and file of the run goes back to its place in ~/Library.</summary>
    public static Task<RevertResult> RevertAsync(Guid runId, CancellationToken cancellationToken = default) => RunRevert.AllAsync(runId, cancellationToken);

    /// <summary>The Spotlight query for a bundle id (the id is checked: letters, digits, ".", "-", "_" only).</summary>
    internal static string SpotlightQuery(string bundleId) => $"kMDItemCFBundleIdentifier == '{bundleId}'c";

    /// <summary>A readable name of a bundle id: its last part, or the vendor when the last part is generic ("us.zoom.xos" → "Zoom").</summary>
    public static string NameOf(string bundleId)
    {
        var parts = bundleId.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return bundleId;
        }

        var name = parts[^1];
        if ((GenericParts.Contains(name) || name.Length <= 2) && parts.Length >= 2)
        {
            name = parts[1];
        }

        return name.Length == 0 ? bundleId : char.ToUpperInvariant(name[0]) + name[1..];
    }

    // ---- Finding ----------------------------------------------------------------------------------------------------

    private static void EnsureMacOS()
    {
        if (!Machine.IsMacOS)
        {
            throw new BusinessException(T("App-Reste gibt es nur unter macOS.", "App leftovers exist only on macOS."));
        }
    }

    /// <summary>Every entry of the areas named after a bundle id, with that id (the name without its ending) – listed, not measured yet.</summary>
    private static IEnumerable<Found> Entries(CancellationToken cancellationToken)
    {
        foreach (var area in Areas)
        {
            if (FolderOf(area) is not { } folder)
            {
                continue;
            }

            List<FileEntry> entries;
            try
            {
                entries = [.. Machine.Files.List(folder)];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsLink || IdOf(entry.Name, area) is not { } id)
                {
                    continue;
                }

                yield return new Found(id, entry, area, folder);
            }
        }
    }

    /// <summary>
    /// The entries grouped by app (its bundle id), in the order of the areas: a helper ("com.x.App.helper") joins its app ("com.x.App") when that
    /// has something here too.
    /// </summary>
    private static IEnumerable<(string BundleId, IReadOnlyList<Found> Entries)> Candidates(CancellationToken cancellationToken)
    {
        var entries = Entries(cancellationToken).ToList();
        var ids = entries.Select(entry => entry.Id).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id.Length).ToList();
        var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            owner[id] = ids.FirstOrDefault(shorter => shorter.Length < id.Length && id.StartsWith(shorter + ".", StringComparison.OrdinalIgnoreCase) && owner[shorter] == shorter) ?? id;
        }

        return entries.GroupBy(entry => owner[entry.Id], StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, (IReadOnlyList<Found>)[.. group.OrderBy(entry => entry.Area).ThenBy(entry => entry.Entry.Path, StringComparer.OrdinalIgnoreCase)]));
    }

    /// <summary>A found entry as an item of a group: its size and when the app last wrote it.</summary>
    private static LeftoverItem ItemOf(Found found, CancellationToken cancellationToken)
    {
        var (bytes, written) = Measure(found.Entry, cancellationToken);
        return new LeftoverItem
        {
            Path = found.Entry.Path,
            Root = found.Folder,
            Area = found.Area,
            IsFolder = found.Entry.IsFolder,
            Bytes = bytes,
            LastWritten = written,
        };
    }

    /// <summary>The bundle id a name of an area carries, or null ("com.x.App.plist" in Preferences, "com.x.App.savedState" in Saved Application State).</summary>
    private static string? IdOf(string name, LeftoverArea area)
    {
        var id = name;
        if (area is LeftoverArea.Preferences or LeftoverArea.LaunchAgents)
        {
            if (!id.EndsWith(".plist", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            id = id[..^".plist".Length];
        }
        else if (NameEndings.FirstOrDefault(ending => id.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) is { } ending)
        {
            id = id[..^ending.Length];
        }

        return IsBundleId(id) ? id : null;
    }

    /// <summary>Why an item handed in must not go (it is not where leftovers lie, or not of this app), or null.</summary>
    private static string? RefusalOf(LeftoverItem item, string bundleId)
    {
        var area = FolderOf(item.Area);
        if (area is null || !MachinePath.AreEqual(item.Root, area) || !MachinePath.AreEqual(MachinePath.GetParent(item.Path) ?? "", area))
        {
            return T("Liegt nicht in einem Ordner der App-Reste und wird nicht entfernt.", "Is not in a folder of app leftovers and is not removed.");
        }

        return IdOf(MachinePath.GetFileName(item.Path), item.Area) is { } id && BelongsTo(id, bundleId)
            ? null
            : F("Gehört nicht zu „{0}“ und wird nicht entfernt.", "Does not belong to “{0}” and is not removed.", bundleId);
    }

    private static bool BelongsTo(string id, string bundleId) =>
        id.Equals(bundleId, StringComparison.OrdinalIgnoreCase) || id.StartsWith(bundleId + ".", StringComparison.OrdinalIgnoreCase);

    /// <summary>The size of a file or of everything in a folder, and when the app last wrote any of it (the newest file; a folder's own time says little).</summary>
    private static (long Bytes, DateTimeOffset Written) Measure(FileEntry entry, CancellationToken cancellationToken)
    {
        if (!entry.IsFolder)
        {
            return (entry.Length, entry.LastWriteTime);
        }

        long bytes = 0;
        DateTimeOffset? newest = null;
        try
        {
            foreach (var file in Machine.Files.Enumerate(entry.Path, recursive: true, onError: (_, _) => { }, cancellationToken).Where(file => file.IsFile))
            {
                bytes += file.Length;
                newest = newest is { } known && known >= file.LastWriteTime ? known : file.LastWriteTime;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // what could be read counts
        }

        return (bytes, newest ?? entry.LastWriteTime);
    }

    // ---- Installed apps -----------------------------------------------------------------------------------------------

    /// <summary>The apps in /Applications and ~/Applications (and one level of sub folders: "Utilities", a vendor's folder).</summary>
    private static InstalledApps FindInstalledApps(CancellationToken cancellationToken)
    {
        var apps = new InstalledApps();
        foreach (var folder in new[] { Machine.Paths[KnownFolder.Applications], Machine.Paths[KnownFolder.UserApplications] })
        {
            if (folder is not null)
            {
                AddBundles(apps, folder, depth: 2, cancellationToken);
            }
        }

        // the helpers a vendor installs for its apps (LaunchDaemons, privileged helpers) count as its apps too
        foreach (var folder in new[] { Machine.Paths[KnownFolder.SystemLaunchAgents], Machine.Paths[KnownFolder.SystemLaunchDaemons] })
        {
            foreach (var entry in ListOrNothing(folder))
            {
                if (IdOf(entry.Name, LeftoverArea.LaunchAgents) is { } id)
                {
                    apps.Add(id, null);
                }
            }
        }

        return apps;
    }

    private static void AddBundles(InstalledApps apps, string folder, int depth, CancellationToken cancellationToken)
    {
        foreach (var entry in ListOrNothing(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.IsFolder)
            {
                continue;
            }

            if (entry.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(BundleIdOf(entry.Path), MachinePath.GetNameWithoutExtension(entry.Path));
            }
            else if (depth > 1)
            {
                AddBundles(apps, entry.Path, depth - 1, cancellationToken);
            }
        }
    }

    /// <summary>CFBundleIdentifier of an app's Info.plist (XML; a binary plist through plutil), or null.</summary>
    private static string? BundleIdOf(string bundle)
    {
        var plist = MachinePath.Combine(bundle, "Contents", "Info.plist");
        try
        {
            if (!Machine.Files.FileExists(plist))
            {
                return null;
            }

            var bytes = Machine.Files.ReadAllBytes(plist);
            if (bytes.Length >= 6 && System.Text.Encoding.ASCII.GetString(bytes, 0, 6) == "bplist")
            {
                var result = Machine.Commands.RunAsync("/usr/bin/plutil", ["-extract", "CFBundleIdentifier", "raw", "-o", "-", plist]).GetAwaiter().GetResult();
                return result.Succeeded && result.Output.Trim() is { Length: > 0 } id ? id : null;
            }

            var match = PlistBundleId().Match(System.Text.Encoding.UTF8.GetString(bytes));
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The control question: Spotlight finds the Finder (mdfind answers "nothing" also when indexing is off or still running).</summary>
    internal const string SpotlightControlId = "com.apple.finder";

    private static async Task<bool> SpotlightAnswersAsync(CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("mdfind") is null)
        {
            return false;
        }

        var result = await Machine.Commands.RunAsync("mdfind", [SpotlightQuery(SpotlightControlId)], cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Succeeded && result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 0;
    }

    /// <summary>
    /// Whether Spotlight knows an app with this bundle id somewhere else (another volume, a folder of its own). When Spotlight cannot answer
    /// (missing, an error) the app counts as found: nothing is a leftover that might be in use.
    /// </summary>
    private static async Task<bool> IsFoundBySpotlightAsync(string bundleId, CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("mdfind") is null)
        {
            Log.Warning("mdfind is missing: app leftovers are not reported without Spotlight");
            return true;
        }

        var result = await Machine.Commands.RunAsync("mdfind", [SpotlightQuery(bundleId)], cancellationToken: cancellationToken).ConfigureAwait(false);
        return !result.Succeeded || result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 0;
    }

    private static IEnumerable<FileEntry> ListOrNothing(string? folder)
    {
        if (folder is null)
        {
            return [];
        }

        try
        {
            return [.. Machine.Files.List(folder)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^(com|org|net|io|de|us|uk|co|info|me|app|dev|ch|at|fr|nl|eu|ru|jp|cn|ca|se|it|es|tv|ai|cc|biz|edu|gov)(\.[A-Za-z0-9_-]+){2,}$", RegexOptions.IgnoreCase)]
    private static partial Regex BundleIdPattern();

    [GeneratedRegex(@"<key>\s*CFBundleIdentifier\s*</key>\s*<string>([^<]+)</string>")]
    private static partial Regex PlistBundleId();

    /// <summary>An entry of an area named after a bundle id.</summary>
    private sealed record Found(string Id, FileEntry Entry, LeftoverArea Area, string Folder);
}

/// <summary>The apps found installed: their bundle ids and names. <see cref="Covers"/> is the careful question "could this be theirs?".</summary>
internal sealed class InstalledApps
{
    private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _vendors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string? bundleId, string? name)
    {
        if (bundleId is { Length: > 0 })
        {
            _ids.Add(bundleId);
            if (VendorOf(bundleId) is { } vendor)
            {
                _vendors.Add(vendor);
            }
        }

        if (name is { Length: > 0 })
        {
            _names.Add(Squeeze(name));
        }
    }

    /// <summary>
    /// The bundle id is an installed app, a helper of one ("com.x.App.helper"), an app of the same vendor ("com.google.*") or carries the name of an
    /// installed app as its last part.
    /// </summary>
    public bool Covers(string bundleId)
    {
        if (_ids.Any(id => id.Equals(bundleId, StringComparison.OrdinalIgnoreCase) || bundleId.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)
                           || id.StartsWith(bundleId + ".", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (VendorOf(bundleId) is { } vendor && _vendors.Contains(vendor))
        {
            return true;
        }

        return _names.Contains(Squeeze(bundleId[(bundleId.LastIndexOf('.') + 1)..]));
    }

    /// <summary>"com.google" of "com.google.Chrome".</summary>
    private static string? VendorOf(string bundleId)
    {
        var parts = bundleId.Split('.');
        return parts.Length >= 3 ? $"{parts[0]}.{parts[1]}" : null;
    }

    private static string Squeeze(string name) => new([.. name.Where(char.IsLetterOrDigit)]);
}
