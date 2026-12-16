using System.Text.RegularExpressions;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The text of "winget upgrade --include-unknown …": a table whose header is in the language of Windows ("Name Id Version Verfügbar Quelle" /
/// "Name Id Version Available Source"), a line of dashes under it, rows padded to the columns – a long name or id shortened with "…" – and lines
/// after it ("3 Aktualisierungen verfügbar.", a second table of packages that need explicit targeting). The columns are where the words of the
/// header start; the language of the words does not matter. Progress (spinner, bars, carriage returns, colour codes) is stripped first.
/// </summary>
public static partial class WingetOutput
{
    /// <summary>What winget says when nothing is to be updated (English and German), with or without a table.</summary>
    private static readonly string[] NothingToUpdate =
    [
        "No installed package found matching input criteria", "No available upgrade found", "No applicable upgrade found", "No newer package versions are available",
        "Es wurde kein installiertes Paket gefunden", "Kein verfügbares Upgrade gefunden", "Keine verfügbaren Upgrades", "Kein anwendbares Upgrade gefunden",
        "Keine neueren Paketversionen verfügbar",
    ];

    /// <summary>The rows of every table in the output (empty when there is none).</summary>
    public static IReadOnlyList<OutdatedProgram> Parse(string output)
    {
        var lines = Lines(output);
        var programs = new List<OutdatedProgram>();
        var table = 0;
        for (var index = 1; index < lines.Count; index++)
        {
            if (!IsDashes(lines[index]))
            {
                continue;
            }

            var starts = ColumnStarts(lines[index - 1]);
            if (starts.Count < 4)
            {
                continue;
            }

            for (var row = index + 1; row < lines.Count; row++)
            {
                var line = lines[row];
                if (line.Trim().Length == 0 || line.TrimEnd().EndsWith(':') || (row + 1 < lines.Count && IsDashes(lines[row + 1])))
                {
                    break;
                }

                if (ParseRow(line, starts) is { } program && !programs.Any(known => known.Id.Equals(program.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    programs.Add(program with { OnlyAlone = table > 0 });
                }
            }

            table++;
        }

        return programs;
    }

    /// <summary>Whether the output has a table of updates at all.</summary>
    public static bool HasTable(string output) => Lines(output).Any(IsDashes);

    /// <summary>Whether winget said that there is nothing to update (also with a non-zero exit code).</summary>
    public static bool SaysNothingToUpdate(string output) =>
        NothingToUpdate.Any(text => output.Contains(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>The lines as they would stand on the console: after the last carriage return, without colour codes and progress bars.</summary>
    private static List<string> Lines(string output)
    {
        var lines = new List<string>();
        foreach (var raw in Escape().Replace(output, "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw[(raw.LastIndexOf('\r') + 1)..].TrimEnd();
            if (line.Contains('█') || line.Contains('▒'))
            {
                continue;
            }

            // what is left of the spinner ("-", "\", "|", "/") before the header
            lines.Add(Spinner().Replace(line, ""));
        }

        return lines;
    }

    private static bool IsDashes(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 10 && trimmed.All(c => c is '-' or '─');
    }

    /// <summary>Where the words of the header start (index 0 and every letter after a space).</summary>
    private static List<int> ColumnStarts(string header)
    {
        var starts = new List<int>();
        for (var index = 0; index < header.Length; index++)
        {
            if (header[index] != ' ' && (index == 0 || header[index - 1] == ' '))
            {
                starts.Add(index);
            }
        }

        return starts;
    }

    private static OutdatedProgram? ParseRow(string line, List<int> starts)
    {
        var aligned = line.Length > starts[3] && starts.Skip(1).Where(start => start < line.Length).All(start => line[start - 1] == ' ');
        string name, id, version, available, source;
        if (aligned)
        {
            string Cell(int column) => column + 1 < starts.Count
                ? line[Math.Min(starts[column], line.Length)..Math.Min(starts[column + 1], line.Length)].Trim()
                : starts[column] < line.Length ? line[starts[column]..].Trim() : "";
            (name, id, version, available, source) = (Cell(0), Cell(1), Cell(2), Cell(3), starts.Count > 4 ? Cell(4) : "");
        }
        else
        {
            // a name of wide characters moves the columns: the cells after the name never hold a space
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var tail = starts.Count > 4 ? 4 : 3;
            if (tokens.Length < tail + 1)
            {
                return null;
            }

            source = starts.Count > 4 ? tokens[^1] : "";
            available = tokens[^(tail == 4 ? 2 : 1)];
            version = tokens[^(tail == 4 ? 3 : 2)];
            id = tokens[^tail];
            name = string.Join(' ', tokens[..^tail]);
        }

        if (!IsId(id) || !IsVersion(available) || version.Length == 0 || name.Length == 0)
        {
            return null;
        }

        var truncated = id.EndsWith('…') || name.EndsWith('…');
        var idTruncated = id.EndsWith('…');
        return new OutdatedProgram
        {
            Tool = UpdateTool.Winget,
            Id = id,
            Name = name,
            InstalledVersion = version,
            AvailableVersion = available,
            Source = source,
            IsTruncated = truncated,
            CanUpdate = !idTruncated,
            Note = idTruncated
                ? T("winget hat die Id gekürzt – bitte in einem Terminal mit „winget upgrade“ aktualisieren.", "winget shortened the ID – please update in a terminal with “winget upgrade”.")
                : "",
        };
    }

    private static bool IsId(string id) => id.Length > 0 && IdPattern().IsMatch(id);

    private static bool IsVersion(string version) => version.Length > 0 && version.Any(char.IsAsciiDigit) && !version.Contains(' ');

    [GeneratedRegex(@"^[\w.+\-…]+$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Escape();

    [GeneratedRegex(@"^\s*[-\\|/]\s+(?=\S)")]
    private static partial Regex Spinner();
}
