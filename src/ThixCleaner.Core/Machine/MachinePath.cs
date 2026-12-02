namespace ThixCleaner.Core.Machines;

/// <summary>
/// Paths of the machine ThixCleaner works on – which need not be the system it runs on: the demo shows a Mac on Windows and a test a Windows
/// computer on a Mac. So <see cref="System.IO.Path"/> (the separator of the running system) is not used for them; a path tells its style itself:
/// "C:\…", "C:/…" and "\\server\share\…" are Windows paths (separator '\'), "/…" is a Unix path (separator '/'). Comparisons ignore case
/// (NTFS and APFS by default; and a protection rule must not be fooled by "c:\WINDOWS").
/// </summary>
public static class MachinePath
{
    /// <summary>"C:\…", "c:/…", "\\server\share\…": a Windows path (backslashes); everything else uses '/'.</summary>
    public static bool IsWindowsStyle(string path) =>
        path.Length >= 2 && (char.IsAsciiLetter(path[0]) && path[1] == ':' || IsUncStart(path));

    /// <summary>The separator of the style of <paramref name="path"/>.</summary>
    public static char SeparatorOf(string path) => IsWindowsStyle(path) ? '\\' : '/';

    /// <summary>An absolute path: a drive ("C:\"), a share ("\\server\share") or the Unix root ("/").</summary>
    public static bool IsRooted(string path) => IsWindowsStyle(path) || path.StartsWith('/');

    /// <summary>
    /// The path in its one spelling: the separators of its style, no doubled separators, no separator at the end (except the root "C:\" or "/").
    /// "." and ".." are left as they are (<see cref="HasRelativeSegments"/> finds them).
    /// </summary>
    public static string Normalize(string path)
    {
        path = path.Trim();
        if (path.Length == 0)
        {
            return path;
        }

        if (!IsWindowsStyle(path))
        {
            var unix = Collapse(path, '/');
            return unix.Length > 1 ? unix.TrimEnd('/') : unix;
        }

        var unc = IsUncStart(path);
        var windows = Collapse(path.Replace('/', '\\'), '\\');
        if (!unc)
        {
            // one spelling of the drive: "c:\…" is "C:\…"
            windows = char.ToUpperInvariant(windows[0]) + windows[1..];
        }

        if (unc)
        {
            windows = "\\" + windows; // Collapse left one of the two leading backslashes
        }

        if (windows.Length == 2 && windows[1] == ':')
        {
            return windows + "\\";
        }

        return windows.Length > 3 || unc ? windows.TrimEnd('\\') : windows;
    }

    /// <summary>The folder and the parts below it, joined with the separator of the folder's style (parts may use '/' or '\').</summary>
    public static string Combine(string folder, params string[] parts)
    {
        var separator = SeparatorOf(folder);
        var result = Normalize(folder);
        foreach (var part in parts)
        {
            // a Windows path takes "/" in its parts too; a Unix path keeps a backslash (it may be part of a name there)
            var piece = separator == '\\' ? part.Replace('/', '\\').Trim('\\') : part.Trim('/');
            if (piece.Length == 0)
            {
                continue;
            }

            result = result.EndsWith(separator) ? result + piece : result + separator + piece;
        }

        return Normalize(result);
    }

    /// <summary>The last part of the path ("C:\Temp\a.txt" → "a.txt"; a root → "").</summary>
    public static string GetFileName(string path)
    {
        var normalized = Normalize(path);
        if (IsRoot(normalized))
        {
            return "";
        }

        var index = normalized.LastIndexOfAny(['\\', '/']);
        return index < 0 ? normalized : normalized[(index + 1)..];
    }

    /// <summary>The folder that holds the path (null for a root or a single name).</summary>
    public static string? GetParent(string path)
    {
        var normalized = Normalize(path);
        if (IsRoot(normalized))
        {
            return null;
        }

        var separator = SeparatorOf(normalized);
        var index = normalized.LastIndexOf(separator);
        if (index < 0)
        {
            return null;
        }

        var parent = normalized[..index];
        if (parent.Length == 0)
        {
            return "/";
        }

        if (parent.Length == 2 && parent[1] == ':')
        {
            return parent + "\\";
        }

        // "\\server\share\x" → "\\server\share"; "\\server" alone is no folder
        return IsUncStart(parent) && parent.Count(c => c == '\\') < 3 ? null : parent;
    }

    /// <summary>The root of the path: "C:\", "\\server\share" or "/".</summary>
    public static string Root(string path)
    {
        var normalized = Normalize(path);
        if (!IsWindowsStyle(normalized))
        {
            return "/";
        }

        if (!IsUncStart(normalized))
        {
            return normalized[..2] + "\\";
        }

        var parts = normalized.TrimStart('\\').Split('\\');
        return parts.Length >= 2 ? $"\\\\{parts[0]}\\{parts[1]}" : normalized;
    }

    /// <summary>A drive, a share or "/" itself.</summary>
    public static bool IsRoot(string path)
    {
        var normalized = path.Length > 0 && !IsWindowsStyle(path) ? Collapse(path.Trim(), '/') : path.Trim();
        if (normalized == "/")
        {
            return true;
        }

        if (!IsWindowsStyle(normalized))
        {
            return false;
        }

        if (IsUncStart(normalized))
        {
            return normalized.Replace('/', '\\').TrimStart('\\').TrimEnd('\\').Split('\\').Length <= 2;
        }

        return normalized.Length == 2 || normalized.Length == 3 && normalized[2] is '\\' or '/';
    }

    /// <summary>The parts below the root ("C:\Users\Anna" → Users, Anna; "/Users/anna" → Users, anna).</summary>
    public static IReadOnlyList<string> Segments(string path)
    {
        var normalized = Normalize(path);
        var root = IsRooted(normalized) ? Root(normalized) : "";
        var rest = normalized[Math.Min(root.Length, normalized.Length)..];
        return rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether a part of the path is "." or ".." (such a path is never removed: it could point anywhere).</summary>
    public static bool HasRelativeSegments(string path) =>
        path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or "..");

    /// <summary>The same place (one spelling, case ignored).</summary>
    public static bool AreEqual(string first, string second) =>
        string.Equals(Comparable(Normalize(first)), Comparable(Normalize(second)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The text in the form it is compared in: Unicode NFC. A Mac keeps many names decomposed ("Für" from the Finder, NFD) while a typed
    /// exclusion is composed ("Für"): for the comparison they are the same name. The paths used to reach a file keep their own spelling.
    /// </summary>
    public static string Comparable(string text) => text.IsNormalized(System.Text.NormalizationForm.FormC) ? text : text.Normalize(System.Text.NormalizationForm.FormC);

    /// <summary>The path lies below the folder (not the folder itself).</summary>
    public static bool IsInside(string path, string folder)
    {
        var normalizedPath = Comparable(Normalize(path));
        var normalizedFolder = Comparable(Normalize(folder));
        if (normalizedFolder.Length == 0 || normalizedPath.Length <= normalizedFolder.Length)
        {
            return false;
        }

        if (!normalizedPath.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // "C:\" and "/" end with their separator already
        return normalizedFolder.EndsWith('\\') || normalizedFolder.EndsWith('/') || normalizedPath[normalizedFolder.Length] is '\\' or '/';
    }

    /// <summary>The path is the folder or lies below it.</summary>
    public static bool IsAtOrInside(string path, string folder) => AreEqual(path, folder) || IsInside(path, folder);

    /// <summary>The part of the path below the folder ("C:\A\B\c.txt", "C:\A" → "B\c.txt"); "" for the folder itself.</summary>
    public static string Relative(string path, string folder)
    {
        if (AreEqual(path, folder))
        {
            return "";
        }

        if (!IsInside(path, folder))
        {
            throw new ArgumentException($"{path} is not inside {folder}.", nameof(path));
        }

        var normalizedFolder = Normalize(folder);
        var normalizedPath = Normalize(path);
        if (normalizedPath.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[normalizedFolder.Length..].TrimStart('\\', '/');
        }

        // the same folder in another Unicode form (NFC / NFD): cut in the compared form
        return Comparable(normalizedPath)[Comparable(normalizedFolder).Length..].TrimStart('\\', '/');
    }

    /// <summary>".txt" of "a.txt" ("" when there is none; ".bashrc" has none).</summary>
    public static string GetExtension(string path)
    {
        var name = GetFileName(path);
        var index = name.LastIndexOf('.');
        return index <= 0 ? "" : name[index..];
    }

    /// <summary>"a" of "a.txt".</summary>
    public static string GetNameWithoutExtension(string path)
    {
        var name = GetFileName(path);
        var extension = GetExtension(name);
        return extension.Length == 0 ? name : name[..^extension.Length];
    }

    private static bool IsUncStart(string path) => path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/' && path.Length > 2 && path[2] is not '\\' and not '/';

    private static string Collapse(string path, char separator)
    {
        var builder = new System.Text.StringBuilder(path.Length);
        foreach (var c in path)
        {
            if (c == separator && builder.Length > 0 && builder[^1] == separator)
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}

/// <summary>
/// File name patterns as the cleaners write them: "*" any number of characters, "?" one character, case ignored, several patterns separated by
/// ";" ("*.dmg;*.pkg"). A pattern with a separator is matched against the whole path, otherwise against the name.
/// </summary>
public static class Wildcard
{
    public static bool Matches(string pattern, string text)
    {
        // a typed pattern (NFC) matches a decomposed name of a Mac (NFD) and the other way round
        pattern = MachinePath.Comparable(pattern);
        text = MachinePath.Comparable(text);
        foreach (var part in pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (MatchesOne(part, text))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the text has a wildcard at all ("Cache" is a plain name, "Profile *" is not).</summary>
    public static bool HasWildcard(string text) => text.Contains('*') || text.Contains('?');

    private static bool MatchesOne(string pattern, string text)
    {
        // iterative matching with back-tracking on the last star (no regular expressions: patterns come from people)
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
