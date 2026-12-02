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
    /// <summary>The existing folders the rule names on this machine (nothing when the rule is for the other system or its folder is missing).</summary>
    public static IEnumerable<string> Roots(FileRule rule)
    {
        if (rule.Platform is { } platform && platform != Machine.Platform)
        {
            yield break;
        }

        var start = rule.Folder ?? Machine.Paths[rule.Root];
        if (start is null || Machine.Files.Info(start) is not { Kind: FileEntryKind.Folder })
        {
            yield break;
        }

        IEnumerable<string> current = [MachinePath.Normalize(start)];
        foreach (var segment in rule.RelativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            var step = segment;
            current = Wildcard.HasWildcard(step)
                ? current.SelectMany(folder => SubFolders(folder).Where(entry => Wildcard.Matches(step, entry.Name)).Select(entry => entry.Path))
                : current.Select(folder => MachinePath.Combine(folder, step)).Where(IsRealFolder);
        }

        foreach (var folder in current)
        {
            yield return folder;
        }
    }

    /// <summary>
    /// The files (and links) below <paramref name="root"/> that the rule takes: name pattern, sub folders, minimum age. Lazy and cancellable; a folder
    /// that cannot be read goes to <paramref name="onError"/>.
    /// </summary>
    public static IEnumerable<FileEntry> Matches(FileRule rule, string root, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default)
    {
        var cutoff = rule.MinAge is { } age ? AppClock.UtcNow - age : (DateTimeOffset?)null;
        foreach (var entry in Machine.Files.Enumerate(root, rule.Recursive, onError, cancellationToken))
        {
            if (entry.IsFolder || !PatternMatches(rule.FilePattern, entry.Path, root))
            {
                continue;
            }

            if (cutoff is { } limit && entry.LastWriteTime > limit)
            {
                continue;
            }

            yield return entry;
        }
    }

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

    private static bool IsRealFolder(string path) => Machine.Files.Info(path) is { Kind: FileEntryKind.Folder };
}
