using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// What a <see cref="FileRule"/> names on the machine: its roots (the known folder, the relative path, "*" expanded – only real folders, never a
/// link on the way) and the files below a root that match its pattern and age. The scan and the clean use the same answers.
/// </summary>
public static class FileRules
{
    /// <summary>
    /// The existing folders the rule names on this machine (nothing when the rule is for the other system or its folder is missing). A folder on the
    /// way that may not even be looked at (another account's profile, macOS's privacy protection) is no reason to drop the rule: when no "*" follows,
    /// the full path is a root nobody could verify – the analysis then finds it unreadable (it needs administrator rights) instead of failing.
    /// </summary>
    public static IEnumerable<string> Roots(FileRule rule)
    {
        if (rule.Platform is { } platform && platform != Machine.Platform)
        {
            yield break;
        }

        var start = rule.Folder ?? Machine.Paths[rule.Root];
        if (start is null)
        {
            yield break;
        }

        var startState = StateOf(start);
        if (startState == FolderState.Missing)
        {
            yield break;
        }

        IEnumerable<(string Path, bool Verified)> current = [(MachinePath.Normalize(start), startState == FolderState.Folder)];
        foreach (var segment in rule.RelativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            var step = segment;
            current = Wildcard.HasWildcard(step)
                // a "*" can only be expanded where the folder can be listed
                ? current.Where(folder => folder.Verified)
                    .SelectMany(folder => SubFolders(folder.Path).Where(entry => Wildcard.Matches(step, entry.Name)).Select(entry => (entry.Path, true)))
                : current.Select(folder => Next(folder, step)).Where(folder => folder.Path.Length > 0);
        }

        foreach (var (folder, _) in current)
        {
            yield return folder;
        }
    }

    /// <summary>
    /// The files (and links) below <paramref name="root"/> that the rule takes: name pattern (not the excluded names), sub folders, minimum age (by
    /// <see cref="AgeTime"/>). Lazy and cancellable; a folder that cannot be read goes to <paramref name="onError"/>.
    /// </summary>
    public static IEnumerable<FileEntry> Matches(FileRule rule, string root, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default)
    {
        var cutoff = rule.MinAge is { } age ? AppClock.UtcNow - age : (DateTimeOffset?)null;
        foreach (var entry in Machine.Files.Enumerate(root, rule.Recursive, onError, cancellationToken))
        {
            if (entry.IsFolder || !PatternMatches(rule.FilePattern, entry.Path, root) || IsExcludedName(rule, entry.Path))
            {
                continue;
            }

            if (cutoff is { } limit && AgeTime(entry) > limit)
            {
                continue;
            }

            yield return entry;
        }
    }

    /// <summary>
    /// The time a file counts as old from: the newer of when it was written and when it came here – a file copied, unpacked or extracted a minute
    /// ago keeps its old write time but is new (an installer's payload in %TEMP%).
    /// </summary>
    public static DateTimeOffset AgeTime(FileEntry entry) =>
        entry.CreationTime > entry.LastWriteTime && entry.CreationTime != DateTimeOffset.MinValue ? entry.CreationTime : entry.LastWriteTime;

    /// <summary>Whether the rule leaves the name out (<see cref="FileRule.ExcludePattern"/>).</summary>
    public static bool IsExcludedName(FileRule rule, string path) =>
        !string.IsNullOrWhiteSpace(rule.ExcludePattern) && Wildcard.Matches(rule.ExcludePattern, MachinePath.GetFileName(path));

    /// <summary>
    /// Whether a pattern takes a path: a pattern with a separator is matched against the path below the root ("Cache/*.tmp"), every other one
    /// against the name ("*.log;*.tmp").
    /// </summary>
    public static bool PatternMatches(string pattern, string path, string root)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Trim() == "*")
        {
            return true;
        }

        if (pattern.Contains('/') || pattern.Contains('\\'))
        {
            var relative = MachinePath.IsInside(path, root) ? MachinePath.Relative(path, root) : path;
            return Wildcard.Matches(pattern.Replace('\\', '/'), relative.Replace('\\', '/'));
        }

        return Wildcard.Matches(pattern, MachinePath.GetFileName(path));
    }

    /// <summary>The rule of an own folder of a profile.</summary>
    public static FileRule FromIncludeFolder(IncludeFolder folder) => new()
    {
        Folder = folder.Path,
        FilePattern = string.IsNullOrWhiteSpace(folder.Pattern) ? "*" : folder.Pattern,
        Recursive = folder.Subfolders,
        MinAge = folder.MinAgeDays > 0 ? TimeSpan.FromDays(folder.MinAgeDays) : null,
    };

    private static IEnumerable<FileEntry> SubFolders(string folder)
    {
        try
        {
            return Machine.Files.List(folder).Where(entry => entry.IsFolder).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The next fixed segment: a real folder, or – below a place that cannot be looked at – the path nobody could verify; "" when missing.</summary>
    private static (string Path, bool Verified) Next((string Path, bool Verified) folder, string segment)
    {
        var path = MachinePath.Combine(folder.Path, segment);
        if (!folder.Verified)
        {
            return (path, false);
        }

        return StateOf(path) switch
        {
            FolderState.Folder => (path, true),
            FolderState.Denied => (path, false),
            _ => ("", false),
        };
    }

    private enum FolderState
    {
        Folder,
        Missing,
        Denied,
    }

    /// <summary>A real folder, nothing (or a file, or a link: never followed), or a place that may not be looked at.</summary>
    private static FolderState StateOf(string path)
    {
        try
        {
            return Machine.Files.Info(path) is { Kind: FileEntryKind.Folder } ? FolderState.Folder : FolderState.Missing;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return FolderState.Denied;
        }
    }
}
