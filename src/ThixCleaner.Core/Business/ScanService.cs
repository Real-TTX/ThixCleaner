using System.Runtime.Versioning;
using System.Text;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Analysieren": what the chosen cleaners would take, per cleaner and place – files and bytes below the roots of its rules, the entries of the
/// recycle bin / the Trash with their original place, the rows of the browsers' databases (cookies of kept domains stay), the commands. Read
/// only: nothing is changed. Lazy (one entry at a time), cancellable (a cancelled analysis returns what it has, <see cref="ScanResult.Cancelled"/>)
/// and with progress. The same file counts once even when two cleaners find it (the user caches of macOS hold the caches of the browsers):
/// the most specific root – the deepest folder – takes it, and the clean goes in the same order.
/// </summary>
public static class ScanService
{
    /// <summary>The id of the own folders of a profile (not a cleaner of the catalog).</summary>
    public const string OwnFoldersId = "profile.folders";

    /// <summary>Progress is reported after so many files.</summary>
    private const int ReportEvery = 400;

    /// <summary>What a profile cleans on this machine: its cleaners (or the chosen ones), its own folders and its patterns.</summary>
    public static ScanRequest RequestFor(CleanProfile profile, IReadOnlyCollection<string>? cleanerIds = null)
    {
        var cleaners = cleanerIds is null
            ? ProfileService.CleanersOf(profile)
            : CleanerCatalog.ForThisMachine().Where(cleaner => cleanerIds.Contains(cleaner.Id)).ToList();
        return new ScanRequest
        {
            Cleaners = cleaners,
            IncludeFolders = profile.IncludeFolders,
            ExcludePatterns = profile.ExcludePatterns,
            ProfileName = profile.Name,
        };
    }

    /// <summary>The own folders of a profile as a cleaner of their own (the folders that exist on this machine).</summary>
    public static CleanerDefinition OwnFolders(IReadOnlyList<IncludeFolder> folders) => new()
    {
        Id = OwnFoldersId,
        Category = Category.System,
        Group = T("Eigene Ordner", "Custom folders"),
        Name = T("Eigene Ordner des Profils", "Custom folders of the profile"),
        Description = T("Die Ordner, die das Profil zusätzlich bereinigt – mit seinem Muster und Mindestalter.",
            "The folders the profile also cleans – with its pattern and minimum age."),
        Rules = [.. folders.Where(folder => MachinePath.IsRooted(folder.Path) && Machine.Files.IsFolderOrDenied(folder.Path)).Select(FileRules.FromIncludeFolder)],
    };

    /// <summary>The analysis in the background (the UI waits for it).</summary>
    public static Task<ScanResult> ScanAsync(ScanRequest request, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(request, progress, cancellationToken));

    /// <summary>The analysis (read only). A cancelled one returns what it found so far.</summary>
    public static ScanResult Scan(ScanRequest request, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var platform = Machine.Platform;
        var cleaners = request.Cleaners.Where(cleaner => cleaner.IsFor(platform)).Select(cleaner => cleaner.For(platform))
            .DistinctBy(cleaner => cleaner.Id).ToList();
        if (request.IncludeFolders.Count > 0 && OwnFolders(request.IncludeFolders) is { Rules.Count: > 0 } own)
        {
            cleaners.Add(own);
        }

        var context = new ScanContext(RemovalRules.Current(request.ExcludePatterns), CookieKeepService.List(), progress, cancellationToken);
        var spared = SparedRoots(cleaners);
        var units = Units(cleaners, spared);
        var locations = cleaners.Select(_ => new List<ScanLocation>()).ToArray();
        var cancelled = false;
        try
        {
            for (var index = 0; index < units.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var unit = units[index];
                if (unit.Cleaner < 0)
                {
                    // the place of a cleaner that is not chosen, inside a chosen one: its files are nobody's in this analysis
                    Spare(unit.Root!, context);
                    continue;
                }

                var cleaner = cleaners[unit.Cleaner];
                context.Report(cleaner, unit.Root ?? "", index, units.Count);
                locations[unit.Cleaner].AddRange(Scan(cleaner, unit, context));
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        var elevated = Machine.IsElevated;
        progress?.Report(new ScanProgress("", "", context.Files, context.Bytes, units.Count, units.Count));
        return new ScanResult
        {
            Findings = [.. cleaners.Select((cleaner, index) => FindingOf(cleaner, locations[index], elevated))],
            Platform = platform,
            ProfileName = request.ProfileName,
            ExcludePatterns = request.ExcludePatterns,
            ScannedAt = AppClock.Now,
            Cancelled = cancelled,
            Spared = spared,
        };
    }

    /// <summary>
    /// The roots of the catalog's cleaners that are NOT chosen and lie inside the root of a chosen one (Chrome's cache, Homebrew, Spotify in
    /// ~/Library/Caches of "Benutzer-Caches"): a cleaner unticked before the analysis is left alone like one dropped from the result – the clean
    /// keeps the wider rule off them (<see cref="ScanResult.Spared"/>). A root at or above a chosen cleaner's own root is no such place.
    /// </summary>
    private static List<string> SparedRoots(IReadOnlyList<CleanerDefinition> chosen)
    {
        var chosenRoots = chosen.Where(cleaner => cleaner.Action == CleanerAction.Files)
            .SelectMany(cleaner => cleaner.Rules.SelectMany(FileRules.Roots)).Select(MachinePath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (chosenRoots.Count == 0)
        {
            return [];
        }

        var ids = chosen.Select(cleaner => cleaner.Id).ToHashSet(StringComparer.Ordinal);
        var spared = new List<string>();
        foreach (var cleaner in CleanerCatalog.For(Machine.Platform).Where(cleaner => cleaner.Action == CleanerAction.Files && !ids.Contains(cleaner.Id)))
        {
            foreach (var root in cleaner.Rules.SelectMany(FileRules.Roots).Select(MachinePath.Normalize))
            {
                if (chosenRoots.Any(chosenRoot => MachinePath.IsInside(root, chosenRoot)) && !chosenRoots.Any(chosenRoot => MachinePath.IsAtOrInside(chosenRoot, root))
                    && !spared.Contains(root, StringComparer.OrdinalIgnoreCase))
                {
                    spared.Add(root);
                }
            }
        }

        return spared;
    }

    /// <summary>Every file below a spared root is seen (by nobody): the wider rule does not count it.</summary>
    private static void Spare(string root, ScanContext context)
    {
        foreach (var entry in Machine.Files.Enumerate(root, recursive: true, cancellationToken: context.CancellationToken).Where(entry => !entry.IsFolder))
        {
            context.Seen.Add(entry.Path);
        }
    }

    /// <summary>
    /// The findings whose program had to be closed are looked at again (the person closed the browser): their state and – now that the database
    /// can be read – their rows.
    /// </summary>
    public static ScanResult Refresh(ScanResult scan)
    {
        var blocking = scan.Findings.Where(finding => finding.Cleaner.BlockingProcesses.Count > 0).Select(finding => finding.Cleaner).ToList();
        if (blocking.Count == 0)
        {
            return scan;
        }

        var again = Scan(new ScanRequest { Cleaners = blocking, ExcludePatterns = scan.ExcludePatterns, ProfileName = scan.ProfileName });
        return scan with { Findings = [.. scan.Findings.Select(finding => again.Find(finding.Cleaner.Id) ?? finding)] };
    }

    /// <summary>The program of the cleaner that must be closed first and runs now ("msedge"), or null.</summary>
    public static string? BlockingProcessOf(CleanerDefinition cleaner) => cleaner.BlockingProcesses.FirstOrDefault(Machine.Processes.IsRunning);

    /// <summary>The depth of the shallowest root of a finding (the clean goes deepest first, as the analysis counted); int.MaxValue without one.</summary>
    internal static int DepthOf(ScanFinding finding) =>
        finding.Locations.Where(location => location.Kind == ScanLocationKind.Files).Select(location => MachinePath.Segments(location.Path).Count)
            .DefaultIfEmpty(int.MaxValue).Min();

    // ---- The units of an analysis ---------------------------------------------------------------------------------

    /// <summary>One thing to look at: a root of a rule (files, databases), the recycle bin, a command.</summary>
    private sealed record Unit(int Cleaner, FileRule? Rule, string? Root, int Depth);

    /// <summary>
    /// The units of all cleaners: the roots of the file rules deepest first (so a file two cleaners find counts for the more specific one), then the
    /// recycle bin, the databases and the commands. A root in a protected tree (ThixCleaner's own data) is left out.
    /// </summary>
    private static List<Unit> Units(IReadOnlyList<CleanerDefinition> cleaners, IReadOnlyList<string> spared)
    {
        // a spared root is a unit of nobody (-1) at its depth: deeper chosen roots count first, then it hides the rest from the wider ones
        var files = spared.Select(root => new Unit(-1, null, root, MachinePath.Segments(root).Count)).ToList();
        var others = new List<Unit>();
        for (var index = 0; index < cleaners.Count; index++)
        {
            var cleaner = cleaners[index];
            switch (cleaner.Action)
            {
                case CleanerAction.Files:
                    foreach (var rule in cleaner.Rules)
                    {
                        foreach (var root in FileRules.Roots(rule).Where(root => SafetyGuard.CheckChosenFolder(root) is null))
                        {
                            files.Add(new Unit(index, rule, root, MachinePath.Segments(root).Count));
                        }
                    }

                    break;
                case CleanerAction.BrowserCookies or CleanerAction.BrowserHistory:
                    foreach (var rule in cleaner.Rules)
                    {
                        others.AddRange(FileRules.Roots(rule).Select(root => new Unit(index, rule, root, 0)));
                    }

                    break;
                default:
                    others.Add(new Unit(index, null, null, 0));
                    break;
            }
        }

        return [.. files.OrderByDescending(unit => unit.Depth).ThenBy(unit => unit.Cleaner), .. others];
    }

    private static IEnumerable<ScanLocation> Scan(CleanerDefinition cleaner, Unit unit, ScanContext context) => cleaner.Action switch
    {
        CleanerAction.Files => [ScanFiles(unit.Rule!, unit.Root!, context)],
        CleanerAction.BrowserCookies or CleanerAction.BrowserHistory => ScanDatabases(cleaner, unit.Rule!, unit.Root!, context),
        CleanerAction.RecycleBin => Machine.IsWindows ? ScanRecycleBin(context) : ScanTrash(context),
        CleanerAction.FlushDns or CleanerAction.ClearClipboard => [new ScanLocation { Kind = ScanLocationKind.Command }],
        _ => [],
    };

    /// <summary>The files of a rule below one root: count and bytes, each file once, the exclusions honoured.</summary>
    private static ScanLocation ScanFiles(FileRule rule, string root, ScanContext context)
    {
        var unreadable = false;
        int files = 0, excluded = 0;
        long bytes = 0;
        foreach (var entry in FileRules.Matches(rule, root, (_, _) => unreadable = true, context.CancellationToken))
        {
            if (!context.Seen.Add(entry.Path))
            {
                continue;
            }

            if (SafetyGuard.ExclusionOf(entry.Path, context.Rules) is not null)
            {
                excluded++;
                continue;
            }

            files++;
            bytes += entry.Length;
            context.Count(entry.Length);
        }

        return new ScanLocation
        {
            Kind = ScanLocationKind.Files,
            Path = root,
            Root = root,
            Rule = rule,
            Files = files,
            Bytes = bytes,
            Unreadable = unreadable,
            Excluded = excluded,
        };
    }

    /// <summary>The databases of a cookie or history cleaner below one root, with the rows that would go and the ones that stay.</summary>
    private static List<ScanLocation> ScanDatabases(CleanerDefinition cleaner, FileRule rule, string root, ScanContext context)
    {
        var unreadable = false;
        var locations = new List<ScanLocation>();
        foreach (var entry in FileRules.Matches(rule, root, (_, _) => unreadable = true, context.CancellationToken).Where(entry => entry.IsFile))
        {
            if (!context.Seen.Add(entry.Path) || SafetyGuard.ExclusionOf(entry.Path, context.Rules) is not null)
            {
                continue;
            }

            var count = BrowserData.CountOf(cleaner.Action, entry.Path, context.Keeps);
            locations.Add(new ScanLocation
            {
                Kind = ScanLocationKind.Database,
                Path = entry.Path,
                Root = root,
                Rule = rule,
                Entries = count?.Remove ?? 0,
                Kept = count?.Keep ?? 0,
                DatabaseBytes = entry.Length,
                Unreadable = count is null,
            });
        }

        if (unreadable && locations.Count == 0)
        {
            // the folder itself cannot be read (Safari without "Festplattenvollzugriff")
            locations.Add(new ScanLocation { Kind = ScanLocationKind.Database, Path = root, Root = root, Rule = rule, Unreadable = true });
        }

        return locations;
    }

    /// <summary>
    /// The recycle bins of Windows: on every fixed drive the folder of this user ($Recycle.Bin\&lt;SID&gt;; on the demo every readable one), each
    /// deleted file or folder ($R…) with its metadata ($I…: the original path). desktop.ini stays.
    /// </summary>
    private static List<ScanLocation> ScanRecycleBin(ScanContext context)
    {
        var bins = Machine.Files.Drives().Where(drive => !drive.IsRemovable && MachinePath.IsWindowsStyle(drive.Root))
            .Select(drive => MachinePath.Combine(drive.Root, "$Recycle.Bin"))
            .Prepend(Machine.Paths[KnownFolder.RecycleBin])
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Machine.Files.IsFolder);
        var own = OwnSid();
        var locations = new List<ScanLocation>();
        foreach (var bin in bins)
        {
            foreach (var user in SafeList(bin).Where(entry => entry.IsFolder && (own is null || entry.Name.Equals(own, StringComparison.OrdinalIgnoreCase))))
            {
                // the recycle bin of another account cannot be read: it is not ours to empty
                locations.AddRange(RecycleBinEntries(user.Path, context));
            }
        }

        return locations;
    }

    private static List<ScanLocation> RecycleBinEntries(string folder, ScanContext context)
    {
        var entries = SafeList(folder).ToList();
        var names = entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var locations = new List<ScanLocation>();
        foreach (var entry in entries)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                || entry.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && names.Contains("$R" + entry.Name[2..]))
            {
                continue;
            }

            var companion = entry.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && names.Contains("$I" + entry.Name[2..])
                ? MachinePath.Combine(folder, "$I" + entry.Name[2..])
                : "";
            var info = companion.Length > 0 ? companion : entry.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) ? entry.Path : "";
            var original = info.Length > 0 ? OriginalPathOf(info) : "";
            var extra = companion.Length > 0 ? Machine.Files.TryInfo(companion, out _)?.Length ?? 0 : 0;
            locations.Add(EntryLocation(entry, folder, context, extra) with { OriginalPath = original, CompanionPath = companion });
        }

        return locations;
    }

    /// <summary>The Trash of macOS and Linux: every entry in ~/.Trash or ~/.local/share/Trash/files (.DS_Store and .localized stay).</summary>
    private static List<ScanLocation> ScanTrash(ScanContext context)
    {
        if (Machine.Paths[KnownFolder.Trash] is not { } trash || !Machine.Files.IsFolderOrDenied(trash))
        {
            return [];
        }

        IReadOnlyList<FileEntry> entries;
        try
        {
            entries = [.. Machine.Files.List(trash)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // macOS lets only apps with "Festplattenvollzugriff" look into the Trash
            return [new ScanLocation { Kind = ScanLocationKind.Entry, Path = trash, Root = trash, Unreadable = true }];
        }

        return
        [
            .. entries.Where(entry => entry.Name is not (".DS_Store" or ".localized"))
                .Select(entry => Machine.IsLinux ? LinuxTrashEntry(entry, trash, context) : EntryLocation(entry, trash, context) with { OriginalPath = "" }),
        ];
    }

    /// <summary>Linux: beside the folder "files" lies "info" with where each entry came from ("Path=" with %20 for a space); both go together.</summary>
    private static ScanLocation LinuxTrashEntry(FileEntry entry, string trash, ScanContext context)
    {
        var root = MachinePath.GetParent(trash)!;
        var companion = MachinePath.Combine(root, "info", entry.Name + ".trashinfo");
        if (Machine.Files.TryInfo(companion, out _) is not { } info)
        {
            return EntryLocation(entry, root, context);
        }

        var original = Machine.Files.ReadAllText(companion).Split('\n').FirstOrDefault(line => line.StartsWith("Path=", StringComparison.Ordinal))?[5..].Trim() ?? "";
        return EntryLocation(entry, root, context, info.Length) with { OriginalPath = Uri.UnescapeDataString(original), CompanionPath = companion };
    }

    /// <summary>An entry of the recycle bin / the Trash (a file or a whole folder); <paramref name="extraBytes"/>: its metadata file.</summary>
    private static ScanLocation EntryLocation(FileEntry entry, string root, ScanContext context, long extraBytes = 0)
    {
        context.Seen.Add(entry.Path);
        var files = entry.IsFolder ? Machine.Files.Enumerate(entry.Path, cancellationToken: context.CancellationToken).Count(child => !child.IsFolder) : 1;
        var location = new ScanLocation { Kind = ScanLocationKind.Entry, Path = entry.Path, Root = root };
        if (SafetyGuard.ExclusionOf(entry.Path, context.Rules) is not null)
        {
            return location with { Excluded = files };
        }

        var bytes = SizeOf(entry) + extraBytes;
        context.Count(bytes);
        return location with { Files = files, Bytes = bytes };
    }

    private static long SizeOf(FileEntry entry) => entry.IsFolder ? Machine.Files.SizeOf(entry.Path) : entry.Length;

    private static IEnumerable<FileEntry> SafeList(string folder)
    {
        try
        {
            return Machine.Files.List(folder).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The original path a $I file of the recycle bin names (version 1: Vista … 8, a fixed field of 260 characters; version 2: Windows 10/11, the
    /// length first). "" when it cannot be read.
    /// </summary>
    public static string OriginalPathOf(string infoFile)
    {
        try
        {
            return OriginalPathOf(Machine.Files.ReadAllBytes(infoFile));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The original path in the bytes of a $I file ("" when they are no $I file).</summary>
    public static string OriginalPathOf(byte[] info)
    {
        if (info.Length < 24)
        {
            return "";
        }

        var version = BitConverter.ToInt64(info, 0);
        if (version == 2 && info.Length >= 28)
        {
            var characters = Math.Clamp(BitConverter.ToInt32(info, 24), 0, (info.Length - 28) / 2);
            return Encoding.Unicode.GetString(info, 28, characters * 2).TrimEnd('\0');
        }

        if (version == 1 && info.Length >= 24 + 2)
        {
            var text = Encoding.Unicode.GetString(info, 24, Math.Min(520, (info.Length - 24) / 2 * 2));
            var end = text.IndexOf('\0', StringComparison.Ordinal);
            return end >= 0 ? text[..end] : text;
        }

        return "";
    }

    /// <summary>The SID of this user on this Windows computer (only its recycle bin is emptied); null on the demo and in tests (every readable one).</summary>
    private static string? OwnSid()
    {
        if (!Machine.IsThisComputer || !OperatingSystem.IsWindows())
        {
            return null;
        }

        return CurrentWindowsSid();
    }

    [SupportedOSPlatform("windows")]
    private static string? CurrentWindowsSid()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return identity.User?.Value;
    }

    // ---- The finding --------------------------------------------------------------------------------------------

    private static ScanFinding FindingOf(CleanerDefinition cleaner, List<ScanLocation> locations, bool elevated)
    {
        var finding = new ScanFinding { Cleaner = cleaner, Locations = [.. locations] };
        var blocking = BlockingProcessOf(cleaner);
        var state = blocking is not null ? FindingState.Blocked
            : cleaner.RequiresAdmin && !elevated ? FindingState.NeedsAdmin
            : !finding.HasContent && finding.HasUnreadable ? FindingState.NoAccess
            : !finding.HasContent ? FindingState.Empty
            : FindingState.Ready;
        return finding with { State = state, BlockingProcess = blocking ?? "" };
    }

    /// <summary>What one analysis carries along: the exclusions, the kept cookies, the files seen, the progress.</summary>
    private sealed class ScanContext(RemovalRules rules, IReadOnlyList<CookieKeep> keeps, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        private string _cleaner = "";
        private string _location = "";
        private int _done;
        private int _total;

        public RemovalRules Rules { get; } = rules;

        public IReadOnlyList<CookieKeep> Keeps { get; } = keeps;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public HashSet<string> Seen { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Files { get; private set; }

        public long Bytes { get; private set; }

        public void Report(CleanerDefinition cleaner, string location, int done, int total)
        {
            (_cleaner, _location, _done, _total) = ($"{cleaner.Group} – {cleaner.Name}", location, done, total);
            progress?.Report(new ScanProgress(_cleaner, _location, Files, Bytes, _done, _total));
        }

        public void Count(long bytes)
        {
            Files++;
            Bytes += bytes;
            if (Files % ReportEvery == 0)
            {
                progress?.Report(new ScanProgress(_cleaner, _location, Files, Bytes, _done, _total));
            }
        }
    }
}
