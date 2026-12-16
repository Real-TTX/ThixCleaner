using System.Text.RegularExpressions;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>"brew outdated --json=v2": the formulae and casks a newer version is known for (pinned formulae are not updated).</summary>
public static class BrewOutput
{
    /// <summary>The outdated formulae and casks; empty when the text is no such JSON.</summary>
    public static IReadOnlyList<OutdatedProgram> Parse(string json)
    {
        var programs = new List<OutdatedProgram>();
        System.Text.Json.JsonDocument document;
        try
        {
            var start = json.IndexOf('{');
            if (start < 0)
            {
                return [];
            }

            document = System.Text.Json.JsonDocument.Parse(json[start..]);
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }

        using (document)
        {
            foreach (var (property, isCask) in new[] { ("formulae", false), ("casks", true) })
            {
                if (!document.RootElement.TryGetProperty(property, out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var item in list.EnumerateArray())
                {
                    var name = Text(item, "name");
                    if (name.Length == 0)
                    {
                        continue;
                    }

                    var pinned = item.TryGetProperty("pinned", out var pin) && pin.ValueKind == System.Text.Json.JsonValueKind.True;
                    programs.Add(new OutdatedProgram
                    {
                        Tool = UpdateTool.Homebrew,
                        Id = name,
                        Name = name,
                        InstalledVersion = Versions(item),
                        AvailableVersion = Text(item, "current_version"),
                        Source = isCask ? "Homebrew Cask" : "Homebrew",
                        IsCask = isCask,
                        CanUpdate = !pinned,
                        OnlyAlone = pinned,
                        Note = pinned ? T("Angeheftet (brew pin) – wird nicht aktualisiert.", "Pinned (brew pin) – is not updated.") : "",
                    });
                }
            }
        }

        return programs;
    }

    private static string Text(System.Text.Json.JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>"installed_versions" is a list (v2) – some versions write a single text.</summary>
    private static string Versions(System.Text.Json.JsonElement item)
    {
        if (!item.TryGetProperty("installed_versions", out var versions))
        {
            return "";
        }

        return versions.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Array => versions.EnumerateArray().Select(version => version.GetString() ?? "").LastOrDefault(version => version.Length > 0) ?? "",
            System.Text.Json.JsonValueKind.String => versions.GetString() ?? "",
            _ => "",
        };
    }
}

/// <summary>"mas outdated": one line per app of the App Store ("497799835 Xcode (16.1 -> 16.2)"); other lines (warnings) are left out.</summary>
public static partial class MasOutput
{
    public static IReadOnlyList<OutdatedProgram> Parse(string output)
    {
        var programs = new List<OutdatedProgram>();
        foreach (var line in output.Replace("\r", "").Split('\n'))
        {
            var match = Line().Match(line);
            if (!match.Success)
            {
                continue;
            }

            programs.Add(new OutdatedProgram
            {
                Tool = UpdateTool.AppStore,
                Id = match.Groups["id"].Value,
                Name = match.Groups["name"].Value.Trim(),
                InstalledVersion = match.Groups["installed"].Value.Trim(),
                AvailableVersion = match.Groups["available"].Value.Trim(),
                Source = "App Store",
            });
        }

        return programs;
    }

    [GeneratedRegex(@"^\s*(?<id>\d+)\s+(?<name>.+?)\s+\((?<installed>[^()]*?)\s*->\s*(?<available>[^()]*?)\)\s*$")]
    private static partial Regex Line();
}
