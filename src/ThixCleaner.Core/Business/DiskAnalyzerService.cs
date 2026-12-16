using System.Diagnostics;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Core.Platform;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Speicher" (docs/DESIGN.md › Disk analyzer): what fills a drive or a chosen folder. <see cref="Scan"/> reads every entry once (cancellable,
/// with progress; links are listed, never entered; a folder that cannot be read is counted "nicht lesbar", never an error) and keeps the
/// categories by extension, the biggest folders with the size of their whole tree and the biggest files – overall and of every category.
/// <see cref="Remove"/> takes chosen files and folders of a scan out in one run (kind DiskCleanup): the scanned drive or folder is the allowed
/// area of SafetyGuard, everything goes into the backup by the backup mode and can be reverted.
/// </summary>
public static class DiskAnalyzerService
{
    /// <summary>The cleaner id of the items of a removal (the history shows "Speicher").</summary>
    public const string CleanerId = "disk";

    /// <summary>How many of the biggest folders a scan keeps.</summary>
    public const int FolderLimit = 300;

    /// <summary>How many of the biggest files a scan keeps (overall and of every category).</summary>
    public const int FileLimit = 300;

    /// <summary>How many unreadable folders a scan names.</summary>
    private const int UnreadableNames = 20;

    /// <summary>Progress is reported after so many entries.</summary>
    private const int ReportEvery = 400;

    private static readonly int CategoryCount = Enum.GetValues<FileCategory>().Length;

    private static readonly Dictionary<string, FileCategory> Extensions = BuildExtensions();

    private static readonly string[] InstallerWords = ["setup", "install", "installer", "update", "upgrade"];

    /// <summary>The drives and volumes of the machine, the system drive first.</summary>
    public static IReadOnlyList<DriveSpace> Drives()
    {
        var system = Machine.Paths[KnownFolder.SystemDrive];
        return Machine.Files.Drives()
            .OrderByDescending(drive => system is not null && MachinePath.AreEqual(drive.Root, system))
            .ThenBy(drive => drive.IsRemovable)
            .ThenBy(drive => drive.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>"Windows (C:)", "Macintosh HD", "Videos".</summary>
    public static string LabelOf(string root)
    {
        var drive = Machine.Files.Drives().FirstOrDefault(candidate => MachinePath.AreEqual(candidate.Root, root));
        if (drive is not null)
        {
            return LabelOf(drive);
        }

        var name = MachinePath.GetFileName(root);
        return name.Length > 0 ? name : root;
    }

    /// <summary>"Windows (C:)" on Windows, the name of the volume on a Mac.</summary>
    public static string LabelOf(DriveSpace drive)
    {
        if (!MachinePath.IsWindowsStyle(drive.Root))
        {
            return drive.Label.Length > 0 ? drive.Label : drive.Root;
        }

        var letter = MachinePath.Normalize(drive.Root).TrimEnd('\\');
        return drive.Label.Length > 0 ? $"{drive.Label} ({letter})" : letter;
    }

    /// <summary>
    /// Null when the folder may be analyzed (and what is found in it removed); otherwise the German reason: not a full path, in a protected tree
    /// (SafetyGuard.CheckChosenFolder), missing, a file or a link.
    /// </summary>
    public static string? CheckFolder(string folder)
    {
        var text = folder.Trim();
        if (text.Length == 0)
        {
            return T("Bitte einen Ordner wählen.", "Please choose a folder.");
        }

        if (SafetyGuard.CheckChosenRoot(text) is { } refusal)
        {
            return refusal;
        }

        var entry = Machine.Files.TryInfo(MachinePath.Normalize(text), out var denied);
        if (denied)
        {
            return T("Kein Zugriff auf diesen Ordner.", "No access to this folder.");
        }

        return entry switch
        {
            null => T("Diesen Ordner gibt es nicht.", "This folder does not exist."),
            { Kind: FileEntryKind.Link } => T("Das ist eine Verknüpfung – Verknüpfungen werden nie verfolgt.", "That is a link – links are never followed."),
            { Kind: FileEntryKind.File } => T("Das ist eine Datei, kein Ordner.", "That is a file, not a folder."),
            _ => null,
        };
    }

    /// <summary>The category of a file by its extension (an .exe named like a setup is an installer).</summary>
    public static FileCategory CategoryOf(string path)
    {
        var extension = MachinePath.GetExtension(path).TrimStart('.');
        if (!Extensions.TryGetValue(extension, out var category))
        {
            return FileCategory.Other;
        }

        if (category != FileCategory.Programs || !extension.Equals("exe", StringComparison.OrdinalIgnoreCase))
        {
            return category;
        }

        var name = MachinePath.GetNameWithoutExtension(path);
        return InstallerWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)) ? FileCategory.Installers : FileCategory.Programs;
    }

    /// <summary>
    /// Reads the drive or folder: totals, categories, the biggest folders (tree sizes) and files. Links are never entered, folders that cannot be
    /// read are counted, other volumes below a drive (macOS) are left out. Throws <see cref="BusinessException"/> (field "folder") for a folder
    /// that may not be analyzed and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static DiskScanResult Scan(string root, IProgress<DiskScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (CheckFolder(root) is { } refusal)
        {
            throw new BusinessException(refusal, "folder");
        }

        var started = Stopwatch.StartNew();
        var top = MachinePath.Normalize(root.Trim());
        var tally = new Tally(top, CategoryCount);
        var otherVolumes = OtherVolumesBelow(top);
        var unreadable = new List<string>();
        var unreadableCount = 0;
        var seen = 0;
        var pending = new Stack<string>();
        pending.Push(top);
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
                // "nicht lesbar": counted, never an error
                unreadableCount++;
                if (unreadable.Count < UnreadableNames)
                {
                    unreadable.Add(folder);
                }

                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (entry.Kind)
                {
                    case FileEntryKind.Folder when otherVolumes.Any(volume => MachinePath.AreEqual(volume, entry.Path)):
                        tally.OtherVolumes.Add(entry.Path);
                        break;
                    case FileEntryKind.Folder:
                        tally.AddFolder(entry, folder);
                        pending.Push(entry.Path);
                        break;
                    case FileEntryKind.Link:
                        // listed, never entered
                        tally.Links++;
                        break;
                    default:
                        tally.AddFile(entry, folder, CategoryOf(entry.Path));
                        break;
                }

                if (++seen % ReportEvery == 0)
                {
                    progress?.Report(new DiskScanProgress(folder, tally.FileCount, tally.FolderCount, tally.TotalBytes));
                }
            }
        }

        progress?.Report(new DiskScanProgress(top, tally.FileCount, tally.FolderCount, tally.TotalBytes));
        var drive = Machine.Files.Drives().FirstOrDefault(candidate => MachinePath.AreEqual(candidate.Root, top));
        var rules = RemovalRules.Current();
        return new DiskScanResult
        {
            Root = top,
            IsDrive = drive is not null || MachinePath.IsRoot(top),
            Label = LabelOf(top),
            ScannedAt = AppClock.Stamp(),
            Duration = started.Elapsed,
            TotalBytes = tally.TotalBytes,
            FileCount = tally.FileCount,
            FolderCount = tally.FolderCount,
            LinkCount = tally.Links,
            UnreadableCount = unreadableCount,
            UnreadableFolders = unreadable,
            OtherVolumes = tally.OtherVolumes,
            Categories = tally.Categories(),
            Folders = tally.BiggestFolders(top, rules),
            Files = tally.BiggestFiles(top, rules),
        };
    }

    /// <summary>Null when the entry may be removed from the scanned area; otherwise the German reason (SafetyGuard with the global exclusions).</summary>
    public static string? RemovalRefusal(DiskScanResult scan, string path) => RefusalOf(path, scan.Root, RemovalRules.Current());

    /// <summary>The pre-check of the confirmation: what goes into the backup, what goes without, what does not fit (BackupService.Plan).</summary>
    public static BackupPlan PlanRemoval(DiskScanResult scan, IReadOnlyCollection<string> paths)
    {
        var rules = RemovalRules.Current();
        return BackupService.Plan(Chosen(scan, paths)
            .Where(entry => RefusalOf(entry.Path, scan.Root, rules) is null)
            .Select(entry => new BackupNeed(entry.Bytes, Divisible: entry.IsFolder)));
    }

    /// <summary>
    /// "Entfernen": the chosen files and folders in one run (kind DiskCleanup) – each one asks SafetyGuard with the scanned drive or folder as the
    /// allowed area, goes into the backup by the backup mode and can be reverted. A path inside another chosen folder goes with that folder. Throws
    /// <see cref="BusinessException"/> when nothing is chosen or nothing of it may be removed.
    /// </summary>
    public static FileRemovalResult Remove(DiskRemovalRequest request, CancellationToken cancellationToken = default)
    {
        var chosen = Chosen(request.Scan, request.Paths);
        if (chosen.Count == 0)
        {
            throw new BusinessException(T("Bitte zuerst einen Ordner oder eine Datei auswählen.", "Please select a folder or a file first."));
        }

        if (SafetyGuard.CheckChosenFolder(request.Scan.Root) is { } area)
        {
            throw new BusinessException(area);
        }

        var rules = RemovalRules.Current();
        var refusals = chosen.Select(entry => RefusalOf(entry.Path, request.Scan.Root, rules)).ToList();
        if (refusals.All(reason => reason is not null))
        {
            throw new BusinessException(chosen.Count == 1 ? refusals[0]! : F("Nichts davon darf entfernt werden: {0}", "None of it may be removed: {0}", refusals[0]));
        }

        if (request.AllowWithoutBackup)
        {
            AccessGuard.EnsureRemovalWithoutBackupAllowed();
        }

        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup)
        {
            Plan = request.Plan,
            AllowWithoutBackup = request.AllowWithoutBackup,
            Progress = request.Progress,
        });
        session.Log($"Speicher: {chosen.Count} ausgewählt in {request.Scan.Label}.");
        var options = new ItemOptions { CleanerId = CleanerId };
        try
        {
            foreach (var entry in chosen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Machine.Files.TryInfo(entry.Path, out _) is { IsSystem: true })
                {
                    session.Skip(entry.Path, SystemFile, options with { Kind = entry.IsFolder ? RunItemKind.Folder : RunItemKind.File });
                }
                else if (entry.IsFolder)
                {
                    session.RemoveFolder(entry.Path, request.Scan.Root, options, cancellationToken);
                }
                else
                {
                    session.RemoveFile(entry.Path, request.Scan.Root, options);
                }
            }
        }
        catch (OperationCanceledException)
        {
            var cancelled = session.Complete(RunOutcome.Cancelled);
            return new FileRemovalResult(cancelled, session.Items);
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        var run = session.Complete();
        return new FileRemovalResult(run, session.Items);
    }

    /// <summary>
    /// The scan after a removal (no new scan): what was removed leaves the lists, its bytes and files leave the folders above it, the totals and
    /// its categories. Skipped items change nothing.
    /// </summary>
    public static DiskScanResult AfterRemoval(DiskScanResult scan, IEnumerable<RunItem> items) =>
        Without(scan, items.Where(item => item.Outcome == RunItemOutcome.Removed).Select(item => (item.Location, item.Bytes, item.FileCount)));

    /// <summary>
    /// The scan before a removal after the removal was reverted: everything that came back is in it again, what stayed in the backup (restore
    /// failed) is taken out.
    /// </summary>
    public static DiskScanResult AfterRevert(DiskScanResult before, RevertResult revert) =>
        Without(before, revert.Items.Where(item => item.Outcome == RunItemOutcome.RestoreFailed).Select(item => (item.Location, item.Bytes, item.FileCount)));

    /// <summary>
    /// "Im Ordner zeigen": Explorer or Finder opens the folder with the entry chosen. False on a machine that is not this computer (the demo):
    /// there is no real folder to show. Throws <see cref="BusinessException"/> when the entry is gone.
    /// </summary>
    public static bool ShowInFolder(string path)
    {
        if (Machine.Files.Info(path) is null)
        {
            throw new BusinessException(T("Das gibt es nicht mehr.", "That no longer exists."));
        }

        if (!Machine.IsThisComputer)
        {
            return false;
        }

        FileSystemActions.Reveal(path);
        return true;
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    /// <summary>Why a system file or folder (the page file, "System Volume Information") stays, whatever SafetyGuard allows below a drive.</summary>
    private static string SystemFile => T("Eine Datei des Systems wird nie entfernt.", "A file of the system is never removed.");

    /// <summary>SafetyGuard's answer for the place, and the system files of the disk analyzer.</summary>
    private static string? RefusalOf(string path, string root, RemovalRules rules) =>
        SafetyGuard.Check(path, root, rules) ?? MacPackages.RefusalOf(path) ?? (Machine.Files.TryInfo(path, out _) is { IsSystem: true } ? SystemFile : null);

    /// <summary>The entries of the scan that were chosen, without those inside another chosen folder.</summary>
    private static List<DiskEntry> Chosen(DiskScanResult scan, IReadOnlyCollection<string> paths)
    {
        var all = scan.Folders.Concat(scan.Files).ToList();
        var chosen = new List<DiskEntry>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (MachinePath.AreEqual(path, scan.Root))
            {
                // the drive or folder itself is the allowed area, never removed itself
                throw new BusinessException(SafetyGuard.ProtectionOf(scan.Root) ?? T("Der analysierte Ordner selbst wird nie entfernt – nur was darin liegt.",
                "The analyzed folder itself is never removed – only what lies in it."));
            }

            var entry = all.FirstOrDefault(candidate => MachinePath.AreEqual(candidate.Path, path))
                ?? throw new BusinessException(F("„{0}“ gehört nicht zu dieser Analyse.", "“{0}” does not belong to this analysis.", MachinePath.GetFileName(path)));
            chosen.Add(entry);
        }

        return chosen
            .Where(entry => !chosen.Any(other => other.IsFolder && !ReferenceEquals(other, entry) && MachinePath.IsInside(entry.Path, other.Path)))
            .ToList();
    }

    private static DiskScanResult Without(DiskScanResult scan, IEnumerable<(string Location, long Bytes, int Files)> gone)
    {
        var removed = gone.Where(part => part.Location.Length > 0).ToList();
        if (removed.Count == 0)
        {
            return scan;
        }

        var categoryBytes = scan.Categories.Select(usage => usage.Bytes).ToArray();
        var categoryFiles = scan.Categories.Select(usage => usage.Files).ToArray();
        var folders = scan.Folders.ToList();
        var files = scan.Files.ToList();
        long totalBytes = 0;
        var totalFiles = 0;
        foreach (var (location, bytes, count) in removed)
        {
            totalBytes += bytes;
            totalFiles += count;
            var file = files.FirstOrDefault(entry => MachinePath.AreEqual(entry.Path, location));
            var folder = folders.FirstOrDefault(entry => MachinePath.AreEqual(entry.Path, location));
            if (file is not null)
            {
                categoryBytes[(int)file.Category] -= bytes;
                categoryFiles[(int)file.Category] -= count;
            }
            else if (folder is not null && folder.Bytes > 0)
            {
                // a folder that went only in part (a file in use stayed): its categories in proportion
                var share = Math.Min(1.0, (double)bytes / folder.Bytes);
                for (var index = 0; index < CategoryCount && index < folder.CategoryBytes.Count; index++)
                {
                    categoryBytes[index] -= (long)Math.Round(folder.CategoryBytes[index] * share);
                    categoryFiles[index] -= (int)Math.Round(folder.CategoryFiles[index] * share);
                }
            }

            folders = [.. folders
                .Where(entry => !MachinePath.IsAtOrInside(entry.Path, location))
                .Select(entry => MachinePath.IsInside(location, entry.Path) ? Shrunk(entry, bytes, count, file, folder) : entry)];
            files.RemoveAll(entry => MachinePath.IsAtOrInside(entry.Path, location));
        }

        return scan with
        {
            TotalBytes = Math.Max(0, scan.TotalBytes - totalBytes),
            FileCount = Math.Max(0, scan.FileCount - totalFiles),
            Categories = [.. scan.Categories.Select((usage, index) => usage with { Bytes = Math.Max(0, categoryBytes[index]), Files = Math.Max(0, categoryFiles[index]) })],
            Folders = [.. folders.OrderByDescending(entry => entry.Bytes)],
            Files = files,
        };
    }

    /// <summary>A folder above a removed entry: smaller by it (and by its categories).</summary>
    private static DiskEntry Shrunk(DiskEntry folder, long bytes, int count, DiskEntry? removedFile, DiskEntry? removedFolder)
    {
        var categoryBytes = folder.CategoryBytes.ToArray();
        var categoryFiles = folder.CategoryFiles.ToArray();
        if (removedFile is not null && (int)removedFile.Category < categoryBytes.Length)
        {
            categoryBytes[(int)removedFile.Category] -= bytes;
            categoryFiles[(int)removedFile.Category] -= count;
        }
        else if (removedFolder is not null && removedFolder.Bytes > 0)
        {
            var share = Math.Min(1.0, (double)bytes / removedFolder.Bytes);
            for (var index = 0; index < categoryBytes.Length && index < removedFolder.CategoryBytes.Count; index++)
            {
                categoryBytes[index] -= (long)Math.Round(removedFolder.CategoryBytes[index] * share);
                categoryFiles[index] -= (int)Math.Round(removedFolder.CategoryFiles[index] * share);
            }
        }

        return folder with
        {
            Bytes = Math.Max(0, folder.Bytes - bytes),
            Files = Math.Max(0, folder.Files - count),
            CategoryBytes = [.. categoryBytes.Select(value => Math.Max(0, value))],
            CategoryFiles = [.. categoryFiles.Select(value => Math.Max(0, value))],
        };
    }

    /// <summary>
    /// The roots of other drives and volumes that lie below the scanned one (macOS: /Volumes/Backup below "/") and the data volume of macOS
    /// (/System/Volumes/Data shows the same files as /Users through firmlinks: it would count twice).
    /// </summary>
    private static List<string> OtherVolumesBelow(string root)
    {
        var volumes = Machine.Files.Drives().Select(drive => MachinePath.Normalize(drive.Root)).Where(drive => MachinePath.IsInside(drive, root)).ToList();
        if (!MachinePath.IsWindowsStyle(root) && MachinePath.IsRoot(root))
        {
            volumes.Add("/System/Volumes");
            // everything mounted below /Volumes – network shares, disk images, Time Machine (hidden .timemachine) – is another volume, whatever its kind
            try
            {
                volumes.AddRange(Machine.Files.List("/Volumes").Where(entry => entry.IsFolder).Select(entry => entry.Path)
                    .Where(path => !volumes.Contains(path, StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                volumes.Add("/Volumes");
            }
        }

        return volumes;
    }

    private static Dictionary<string, FileCategory> BuildExtensions()
    {
        var map = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory category, string extensions)
        {
            foreach (var extension in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                map[extension] = category;
            }
        }

        Add(FileCategory.Pictures, "jpg jpeg jpe png gif bmp tif tiff webp heic heif avif raw cr2 cr3 nef arw orf rw2 dng svg ico psd xcf");
        Add(FileCategory.Music, "mp3 m4a m4b aac flac wav ogg oga opus wma aif aiff alac mid midi");
        Add(FileCategory.Videos, "mp4 m4v mkv mov avi wmv webm flv mpg mpeg mts m2ts 3gp vob");
        Add(FileCategory.Documents, "pdf doc docx docm xls xlsx xlsm ppt pptx odt ods odp rtf txt md csv pages numbers key epub one");
        Add(FileCategory.Archives, "zip rar 7z tar gz tgz bz2 xz zst cab lz lzma");
        Add(FileCategory.Installers, "msi msix msixbundle appx appxbundle msu dmg pkg mpkg iso img");
        Add(FileCategory.Programs, "exe dll com ocx so dylib jar apk app bat cmd ps1");
        return map;
    }

    /// <summary>
    /// The counting of one scan: a node per folder (its tree size and the bytes of every category below it, added up to the root as the files come),
    /// the biggest files of every category in a bounded heap.
    /// </summary>
    private sealed class Tally
    {
        private readonly Dictionary<string, Node> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<PriorityQueue<(FileEntry Entry, string Folder), long>> _biggest = [];
        private readonly long[] _categoryBytes;
        private readonly int[] _categoryFiles;
        private readonly Node _root;

        public Tally(string root, int categories)
        {
            _categoryBytes = new long[categories];
            _categoryFiles = new int[categories];
            _root = new Node(root, null, DateTimeOffset.MinValue, false, categories);
            _folders[root] = _root;
            for (var index = 0; index < categories; index++)
            {
                _biggest.Add(new PriorityQueue<(FileEntry, string), long>());
            }
        }

        public long TotalBytes { get; private set; }

        public int FileCount { get; private set; }

        public int FolderCount { get; private set; }

        public int Links { get; set; }

        /// <summary>Folders of other volumes that were left out.</summary>
        public List<string> OtherVolumes { get; } = [];

        public void AddFolder(FileEntry entry, string parent)
        {
            _folders[entry.Path] = new Node(entry.Path, _folders.GetValueOrDefault(parent), entry.LastWriteTime, entry.IsSystem, _categoryBytes.Length);
            FolderCount++;
        }

        public void AddFile(FileEntry entry, string folder, FileCategory category)
        {
            var index = (int)category;
            TotalBytes += entry.Length;
            FileCount++;
            _categoryBytes[index] += entry.Length;
            _categoryFiles[index]++;
            for (var node = _folders.GetValueOrDefault(folder); node is not null; node = node.Parent)
            {
                node.Bytes += entry.Length;
                node.Files++;
                node.CategoryBytes[index] += entry.Length;
                node.CategoryFiles[index]++;
            }

            var heap = _biggest[index];
            if (heap.Count < FileLimit)
            {
                heap.Enqueue((entry, folder), entry.Length);
            }
            else if (heap.TryPeek(out _, out var smallest) && entry.Length > smallest)
            {
                heap.DequeueEnqueue((entry, folder), entry.Length);
            }
        }

        public IReadOnlyList<CategoryUsage> Categories() =>
            [.. Enum.GetValues<FileCategory>().Select(category => new CategoryUsage(category, _categoryBytes[(int)category], _categoryFiles[(int)category]))];

        public IReadOnlyList<DiskEntry> BiggestFolders(string root, RemovalRules rules) =>
        [
            .. _folders.Values
                .Where(node => !ReferenceEquals(node, _root))
                .OrderByDescending(node => node.Bytes)
                .ThenBy(node => node.Path, StringComparer.OrdinalIgnoreCase)
                .Take(FolderLimit)
                .Select(node => new DiskEntry
                {
                    Path = node.Path,
                    Name = MachinePath.GetFileName(node.Path),
                    IsFolder = true,
                    Bytes = node.Bytes,
                    Files = node.Files,
                    LastWriteTime = node.Written,
                    Category = FileCategory.Other,
                    CategoryBytes = node.CategoryBytes,
                    CategoryFiles = node.CategoryFiles,
                    Folder = node.Parent?.Path ?? root,
                    Protection = SafetyGuard.Check(node.Path, root, rules) ?? (node.IsSystem ? SystemFile : null),
                }),
        ];

        public IReadOnlyList<DiskEntry> BiggestFiles(string root, RemovalRules rules) =>
        [
            .. _biggest
                .SelectMany((heap, index) => heap.UnorderedItems.Select(item => (item.Element.Entry, item.Element.Folder, Category: (FileCategory)index)))
                .OrderByDescending(item => item.Entry.Length)
                .ThenBy(item => item.Entry.Path, StringComparer.OrdinalIgnoreCase)
                .Select(item => new DiskEntry
                {
                    Path = item.Entry.Path,
                    Name = item.Entry.Name,
                    Bytes = item.Entry.Length,
                    Files = 1,
                    LastWriteTime = item.Entry.LastWriteTime,
                    Category = item.Category,
                    Folder = item.Folder,
                    Protection = SafetyGuard.Check(item.Entry.Path, root, rules) ?? (item.Entry.IsSystem ? SystemFile : null),
                }),
        ];

        private sealed class Node(string path, Node? parent, DateTimeOffset written, bool isSystem, int categories)
        {
            public string Path { get; } = path;

            public Node? Parent { get; } = parent;

            public DateTimeOffset Written { get; } = written;

            public bool IsSystem { get; } = isSystem;

            public long Bytes { get; set; }

            public int Files { get; set; }

            public long[] CategoryBytes { get; } = new long[categories];

            public int[] CategoryFiles { get; } = new int[categories];
        }
    }
}
