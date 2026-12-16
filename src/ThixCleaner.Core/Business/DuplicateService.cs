using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Duplikate" (docs/DESIGN.md › Duplicates): files that are the same by the chosen criteria in the chosen folders. <see cref="Search"/> lists
/// the folders (links never followed, hidden and system files skipped when asked, what cannot be read counted), groups the files by name, size
/// and date, and – for the content – hashes with SHA-256 only the files whose size matched another one (streamed; a first block decides before
/// the whole file is read). The selection helpers choose "alle außer der neuesten / ältesten / dem ersten Ordner"; a selection that takes every
/// file of a group is refused here, whatever the UI did. <see cref="Remove"/> takes the chosen files out in one run (kind Duplicates) into the
/// backup – revertible – and keeps a file when no other copy of it is left.
/// </summary>
public static class DuplicateService
{
    /// <summary>The cleaner id of the items of a removal (the history shows "Duplikate").</summary>
    public const string CleanerId = "duplicates";

    /// <summary>The first block whose hash decides before a whole file is read.</summary>
    private const int FirstBlock = 64 * 1024;

    /// <summary>Progress is reported after so many entries.</summary>
    private const int ReportEvery = 400;

    /// <summary>The folders a search starts with: Pictures, Documents, Downloads (those this machine has).</summary>
    public static IReadOnlyList<string> DefaultFolders() =>
        [.. new[] { KnownFolder.Pictures, KnownFolder.Documents, KnownFolder.Downloads }.Select(folder => Machine.Paths[folder]).OfType<string>()];

    /// <summary>
    /// Checks a search: at least one folder, each one a full path that may be searched (SafetyGuard.CheckChosenFolder), exists and lies in no other;
    /// at least name, size or content; a minimum size of zero or more. Throws <see cref="BusinessException"/> with the field ("folders",
    /// "criteria", "minimumSize").
    /// </summary>
    public static IReadOnlyList<string> Validate(DuplicateSearch search)
    {
        var folders = search.Folders.Select(folder => folder.Trim()).Where(folder => folder.Length > 0).ToList();
        if (folders.Count == 0)
        {
            throw new BusinessException(T("Bitte mindestens einen Ordner angeben.", "Please enter at least one folder."), "folders");
        }

        var normalized = new List<string>();
        var reals = new List<string>();
        static bool Overlap(string first, string second) => MachinePath.IsAtOrInside(first, second) || MachinePath.IsInside(second, first);
        foreach (var folder in folders)
        {
            if (SafetyGuard.CheckChosenRoot(folder) is { } refusal)
            {
                throw new BusinessException(F("„{0}“: {1}", "“{0}”: {1}", folder, refusal), "folders");
            }

            var path = MachinePath.Normalize(folder);
            switch (Machine.Files.Info(path))
            {
                case null:
                    throw new BusinessException(F("Den Ordner „{0}“ gibt es nicht.", "The folder “{0}” does not exist.", folder), "folders");
                case { Kind: FileEntryKind.Link }:
                    throw new BusinessException(F("„{0}“ ist eine Verknüpfung – Verknüpfungen werden nie verfolgt.", "“{0}” is a link – links are never followed.", folder), "folders");
                case { Kind: FileEntryKind.File }:
                    throw new BusinessException(F("„{0}“ ist eine Datei, kein Ordner.", "“{0}” is a file, not a folder.", folder), "folders");
            }

            // two spellings of one place (a link, a subst drive, a share of this computer) are one folder: compared where they really are
            var real = Machine.Files.FinalPath(path) ?? path;
            if (normalized.Select((other, index) => (other, Real: reals[index]))
                    .FirstOrDefault(other => Overlap(path, other.other) || Overlap(real, other.Real)) is { other: { } overlap } found)
            {
                throw new BusinessException(MachinePath.AreEqual(overlap, path) || MachinePath.AreEqual(found.Real, real)
                    ? F("„{0}“ steht zweimal in der Liste (auch über eine Verknüpfung ist es derselbe Ordner).",
                        "“{0}” is in the list twice (through a link it is still the same folder).", folder)
                    : F("„{0}“ und „{1}“ liegen ineinander – ein Ordner genügt.", "“{0}” and “{1}” lie inside each other – one folder is enough.", folder, overlap), "folders");
            }

            normalized.Add(path);
            reals.Add(real);
        }

        var criteria = search.Criteria;
        if ((criteria & (DuplicateCriteria.Name | DuplicateCriteria.Size | DuplicateCriteria.Content)) == 0)
        {
            throw new BusinessException(T("Bitte Name, Größe oder Inhalt wählen – das Datum allein macht keine Duplikate.",
                "Please choose name, size or content – the date alone makes no duplicates."), "criteria");
        }

        if (search.MinimumBytes < 0)
        {
            throw new BusinessException(T("Die Mindestgröße kann nicht kleiner als 0 sein.", "The minimum size cannot be less than 0."), "minimumSize");
        }

        return normalized;
    }

    /// <summary>
    /// Searches the folders: groups of at least two files that are the same by the criteria, most wasted space first, the newest file of a group
    /// first. Throws <see cref="BusinessException"/> for an invalid search and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static DuplicateResult Search(DuplicateSearch search, CancellationToken cancellationToken = default)
    {
        var folders = Validate(search);
        var started = Stopwatch.StartNew();
        var listing = List(search, folders, cancellationToken);
        var criteria = search.Criteria;
        var candidates = listing.Files
            .GroupBy(file => KeyOf(file, criteria), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToList();

        var groups = new List<DuplicateGroup>();
        var hashed = 0;
        var unreadable = listing.Unreadable;
        if (criteria.HasFlag(DuplicateCriteria.Content))
        {
            var toCompare = candidates.Sum(group => group.Count());
            long bytes = 0;
            foreach (var group in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (same, done, failed, read) = ByContent([.. group], search, hashed, toCompare, bytes, cancellationToken);
                hashed += done;
                unreadable += failed;
                bytes += read;
                groups.AddRange(same.Select(files => new DuplicateGroup($"{group.Key}|{files.Hash}", Ordered(files.Files)) { Hash = files.Hash }));
            }
        }
        else
        {
            groups.AddRange(candidates.Select(group => new DuplicateGroup(group.Key, Ordered(group))));
        }

        return new DuplicateResult
        {
            Search = search with { Folders = folders, Progress = null },
            Groups = [.. groups.OrderByDescending(group => group.WastedBytes).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)],
            ScannedFiles = listing.Files.Count,
            ScannedBytes = listing.Files.Sum(file => file.Bytes),
            HashedFiles = hashed,
            UnreadableCount = unreadable,
            LinkCount = listing.Links,
            SearchedAt = AppClock.Stamp(),
            Duration = started.Elapsed,
        };
    }

    /// <summary>
    /// A selection helper: in every group all files except the one to keep – the newest, the oldest, or those in the first folder of the search
    /// (a group without a file there, or with every file there, gets nothing chosen). Never every file of a group.
    /// </summary>
    public static IReadOnlySet<string> SelectAllBut(DuplicateResult result, DuplicateKeep keep)
    {
        var selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in result.Groups)
        {
            IEnumerable<DuplicateFile> chosen = keep switch
            {
                DuplicateKeep.Newest => group.Files.Except([NewestOf(group)]),
                DuplicateKeep.Oldest => group.Files.Except([OldestOf(group)]),
                _ => group.Files.Any(file => file.FolderIndex == 0) ? group.Files.Where(file => file.FolderIndex != 0) : [],
            };
            selection.UnionWith(chosen.Select(file => file.Path));
        }

        return selection;
    }

    /// <summary>
    /// Ticks or unticks one file: the new selection. Refuses (BusinessException) a tick that would choose every file of its group – one copy always
    /// stays.
    /// </summary>
    public static IReadOnlySet<string> Toggle(DuplicateResult result, IReadOnlySet<string> selection, string path, bool selected)
    {
        var next = new HashSet<string>(selection, StringComparer.OrdinalIgnoreCase);
        if (!selected)
        {
            next.Remove(path);
            return next;
        }

        var group = result.GroupOf(path) ?? throw new BusinessException(F("„{0}“ gehört zu keiner Gruppe dieser Suche.", "“{0}” belongs to no group of this search.", MachinePath.GetFileName(path)));
        next.Add(path);
        EnsureOneStays(group, next);
        return next;
    }

    /// <summary>Throws <see cref="BusinessException"/> when the selection takes every file of a group (one copy always stays).</summary>
    public static void CheckSelection(DuplicateResult result, IReadOnlyCollection<string> paths)
    {
        var selection = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var group in result.Groups)
        {
            EnsureOneStays(group, selection);
        }
    }

    /// <summary>What the chosen files free (bytes).</summary>
    public static long SelectedBytes(DuplicateResult result, IReadOnlyCollection<string> paths)
    {
        var selection = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        return result.Groups.SelectMany(group => group.Files).Where(file => selection.Contains(file.Path)).Sum(file => file.Bytes);
    }

    /// <summary>The pre-check of the confirmation (BackupService.Plan) for the chosen files.</summary>
    public static BackupPlan PlanRemoval(DuplicateResult result, IReadOnlyCollection<string> paths)
    {
        var chosen = Chosen(result, paths);
        return BackupService.Plan(chosen.Select(file => new BackupNeed(file.File.Bytes)));
    }

    /// <summary>
    /// "Ausgewählte entfernen": the chosen files in one run (kind Duplicates), each one into the backup by the backup mode (revertible), with the
    /// folder of the search it was found in as the allowed area of SafetyGuard. A file that changed since the search, or whose every other copy is
    /// gone now, stays (skipped with the reason). Throws <see cref="BusinessException"/> when nothing is chosen, a file is not part of the search
    /// or a whole group is chosen.
    /// </summary>
    public static FileRemovalResult Remove(DuplicateRemovalRequest request, CancellationToken cancellationToken = default)
    {
        var chosen = Chosen(request.Result, request.Paths);
        if (chosen.Count == 0)
        {
            throw new BusinessException(T("Bitte zuerst die Kopien auswählen, die weg sollen.", "Please select the copies to remove first."));
        }

        CheckSelection(request.Result, request.Paths);
        if (request.AllowWithoutBackup)
        {
            AccessGuard.EnsureRemovalWithoutBackupAllowed();
        }

        var selection = new HashSet<string>(chosen.Select(file => file.File.Path), StringComparer.OrdinalIgnoreCase);
        var session = BackupService.BeginRun(new RunStart(RunKind.Duplicates)
        {
            Plan = request.Plan,
            AllowWithoutBackup = request.AllowWithoutBackup,
            Progress = request.Progress,
        });
        session.Log($"Duplikate: {GermanText.Count(chosen.Count, "Datei", "Dateien")} aus {GermanText.Count(chosen.Select(file => file.Group).Distinct().Count(), "Gruppe", "Gruppen")} ausgewählt.");
        var options = new ItemOptions { CleanerId = CleanerId };
        try
        {
            foreach (var (file, group) in chosen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (MacPackages.RefusalOf(file.Path) is { } package)
                {
                    // a file of a Photos library or an app is never "a copy" to remove (an older result): the package stays whole
                    session.Skip(file.Path, package, options);
                    continue;
                }

                if (ChangedSinceSearch(file) is { } change)
                {
                    session.Skip(file.Path, change, options);
                    continue;
                }

                if (!AnotherCopyStays(group, selection, file))
                {
                    session.Skip(file.Path, T("Keine andere Kopie ist mehr vorhanden – diese Datei bleibt.", "No other copy is left – this file stays."), options);
                    continue;
                }

                var root = request.Result.Search.Folders[Math.Clamp(file.FolderIndex, 0, request.Result.Search.Folders.Count - 1)];
                session.RemoveFile(file.Path, root, options);
            }
        }
        catch (OperationCanceledException)
        {
            return new FileRemovalResult(session.Complete(RunOutcome.Cancelled), session.Items);
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        return new FileRemovalResult(session.Complete(), session.Items);
    }

    /// <summary>The result after a removal: the removed files leave their groups; a group with fewer than two files left goes.</summary>
    public static DuplicateResult AfterRemoval(DuplicateResult result, IEnumerable<RunItem> items)
    {
        var removed = new HashSet<string>(items.Where(item => item.Outcome == RunItemOutcome.Removed).Select(item => item.Location), StringComparer.OrdinalIgnoreCase);
        return Keep(result, file => !removed.Contains(file.Path));
    }

    /// <summary>The result as it is now: the files that are gone (removed elsewhere, still in a backup) leave their groups.</summary>
    public static DuplicateResult Refresh(DuplicateResult result) =>
        Keep(result, file => Machine.Files.Info(file.Path) is { Kind: FileEntryKind.File });

    /// <summary>"Im Ordner zeigen" – the same as the disk analyzer's (false on the demo computer).</summary>
    public static bool ShowInFolder(string path) => DiskAnalyzerService.ShowInFolder(path);

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    private sealed record Listing(List<DuplicateFile> Files, int Unreadable, int Links);

    /// <summary>Every file of the folders that is looked at: not a link, not hidden or system (when asked), not in a protected tree, at least the minimum size.</summary>
    private static Listing List(DuplicateSearch search, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var files = new List<DuplicateFile>();
        var unreadable = 0;
        var links = 0;
        var seen = 0;
        var minimum = Math.Max(1, search.MinimumBytes);
        for (var index = 0; index < folders.Count; index++)
        {
            var pending = new Stack<string>();
            pending.Push(folders[index]);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var folder = pending.Pop();
                List<FileEntry> entries;
                try
                {
                    entries = [.. Machine.Files.List(folder)];
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    unreadable++;
                    continue;
                }

                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++seen % ReportEvery == 0)
                    {
                        search.Progress?.Report(new DuplicateProgress("Suchen", folder, files.Count, 0, 0, 0));
                    }

                    if (entry.IsLink)
                    {
                        links++;
                        continue;
                    }

                    if (search.SkipHidden && entry.IsHidden || search.SkipSystem && entry.IsSystem)
                    {
                        // a hidden folder is not entered: what lies in it is hidden too
                        continue;
                    }

                    if (entry.IsFolder)
                    {
                        // ThixCleaner's data, Program Files, the system: never searched
                        if (SafetyGuard.CheckChosenFolder(entry.Path) is null && !MacPackages.IsPackage(entry.Path))
                        {
                            pending.Push(entry.Path);
                        }

                        continue;
                    }

                    if (entry.Length >= minimum)
                    {
                        files.Add(new DuplicateFile(entry.Path, entry.Length, entry.LastWriteTime, index));
                    }
                }
            }
        }

        search.Progress?.Report(new DuplicateProgress("Suchen", folders[^1], files.Count, 0, 0, 0));
        return new Listing(files, unreadable, links);
    }

    /// <summary>The key of the criteria other than the content (the content always needs the same size first).</summary>
    private static string KeyOf(DuplicateFile file, DuplicateCriteria criteria)
    {
        var parts = new List<string>(3);
        if (criteria.HasFlag(DuplicateCriteria.Name))
        {
            parts.Add(file.Name.ToUpperInvariant());
        }

        if (criteria.HasFlag(DuplicateCriteria.Size) || criteria.HasFlag(DuplicateCriteria.Content))
        {
            parts.Add(file.Bytes.ToString(CultureInfo.InvariantCulture));
        }

        if (criteria.HasFlag(DuplicateCriteria.Date))
        {
            parts.Add(file.LastWriteTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        return string.Join('|', parts);
    }

    /// <summary>
    /// The files of one size (and name/date) split by their content: first the hash of the first block, then – for those that still match – the
    /// SHA-256 of the whole file, streamed. A file that cannot be read is left out and counted.
    /// </summary>
    private static (List<(string Hash, List<DuplicateFile> Files)> Groups, int Hashed, int Failed, long Bytes) ByContent(List<DuplicateFile> files, DuplicateSearch search,
        int hashedBefore, int toCompare, long bytesBefore, CancellationToken cancellationToken)
    {
        var failed = 0;
        var hashed = 0;
        long bytes = 0;
        var byFirstBlock = new Dictionary<string, List<DuplicateFile>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (Hash(file.Path, FirstBlock, cancellationToken) is not { } first)
            {
                failed++;
                continue;
            }

            if (!byFirstBlock.TryGetValue(first, out var same))
            {
                byFirstBlock[first] = same = [];
            }

            same.Add(file);
        }

        var groups = new List<(string, List<DuplicateFile>)>();
        foreach (var candidates in byFirstBlock.Values.Where(list => list.Count > 1))
        {
            var byContent = new Dictionary<string, List<DuplicateFile>>(StringComparer.Ordinal);
            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                search.Progress?.Report(new DuplicateProgress("Vergleichen", file.Path, 0, hashedBefore + hashed, toCompare, bytesBefore + bytes));
                // a file no bigger than the first block was read whole already
                var hash = file.Bytes <= FirstBlock ? Hash(file.Path, FirstBlock, cancellationToken) : Hash(file.Path, null, cancellationToken);
                hashed++;
                bytes += file.Bytes;
                if (hash is null)
                {
                    failed++;
                    continue;
                }

                if (!byContent.TryGetValue(hash, out var same))
                {
                    byContent[hash] = same = [];
                }

                same.Add(file);
            }

            groups.AddRange(byContent.Where(pair => pair.Value.Count > 1).Select(pair => (pair.Key, pair.Value)));
        }

        return (groups, hashed, failed, bytes);
    }

    /// <summary>The SHA-256 (hex) of the first <paramref name="limit"/> bytes or of the whole file (null: all of it), streamed; null when it cannot be read.</summary>
    private static string? Hash(string path, int? limit, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = Machine.Files.OpenRead(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long left = limit ?? long.MaxValue;
            while (left > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (read <= 0)
                {
                    break;
                }

                sha.AppendData(buffer, 0, read);
                left -= read;
            }

            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The newest first (then by path, so the order is the same every time).</summary>
    private static List<DuplicateFile> Ordered(IEnumerable<DuplicateFile> files) =>
        [.. files.OrderByDescending(file => file.LastWriteTime).ThenBy(file => file.FolderIndex).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

    private static DuplicateFile NewestOf(DuplicateGroup group) =>
        group.Files.OrderByDescending(file => file.LastWriteTime).ThenBy(file => file.FolderIndex).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First();

    private static DuplicateFile OldestOf(DuplicateGroup group) =>
        group.Files.OrderBy(file => file.LastWriteTime).ThenBy(file => file.FolderIndex).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First();

    private static void EnsureOneStays(DuplicateGroup group, IReadOnlySet<string> selection)
    {
        if (group.Files.All(file => selection.Contains(file.Path)))
        {
            throw new BusinessException(F("Von „{0}“ wären alle {1} Dateien ausgewählt – mindestens eine bleibt immer.",
                "All {1} files of “{0}” would be selected – at least one always stays.", group.Name, group.Files.Count));
        }
    }

    /// <summary>The chosen files with their groups; a path that is no part of the search is refused.</summary>
    private static List<(DuplicateFile File, DuplicateGroup Group)> Chosen(DuplicateResult result, IReadOnlyCollection<string> paths)
    {
        var chosen = new List<(DuplicateFile, DuplicateGroup)>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var group = result.GroupOf(path) ?? throw new BusinessException(F("„{0}“ gehört zu keiner Gruppe dieser Suche.", "“{0}” belongs to no group of this search.", MachinePath.GetFileName(path)));
            chosen.Add((group.Files.First(file => MachinePath.AreEqual(file.Path, path)), group));
        }

        return chosen;
    }

    /// <summary>Null when the file is as the search found it; otherwise why it stays.</summary>
    private static string? ChangedSinceSearch(DuplicateFile file) => Machine.Files.Info(file.Path) switch
    {
        null => T("Nicht mehr vorhanden.", "No longer there."),
        { Kind: not FileEntryKind.File } => T("Ist keine Datei mehr.", "Is no longer a file."),
        var entry when entry.Length != file.Bytes || entry.LastWriteTime != file.LastWriteTime => T("Seit der Suche verändert – bleibt.", "Changed since the search – stays."),
        _ => null,
    };

    /// <summary>Another file of the group that is not chosen is still there, unchanged.</summary>
    /// <summary>
    /// Another copy of the group stays: not chosen, unchanged – and really another file (not the same file under another spelling: where both
    /// really are must differ; what cannot be resolved is never taken as another copy).
    /// </summary>
    private static bool AnotherCopyStays(DuplicateGroup group, IReadOnlySet<string> selection, DuplicateFile file)
    {
        var real = Machine.Files.FinalPath(file.Path);
        return real is not null && group.Files.Any(other => !ReferenceEquals(other, file) && !selection.Contains(other.Path) && ChangedSinceSearch(other) is null
                                                            && Machine.Files.FinalPath(other.Path) is { } otherReal && !MachinePath.AreEqual(otherReal, real));
    }

    private static DuplicateResult Keep(DuplicateResult result, Func<DuplicateFile, bool> keep) => result with
    {
        Groups = [.. result.Groups
            .Select(group => group with { Files = [.. group.Files.Where(keep)] })
            .Where(group => group.Files.Count > 1)
            .OrderByDescending(group => group.WastedBytes)
            .ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)],
    };
}
