using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The packaged apps (MSIX, Microsoft Store) of the person signed in and the startup tasks of their manifests – what Task Manager lists besides the Run
/// keys and the startup folders. "Get-AppxPackage" (Windows PowerShell, <see cref="ListScript"/>) tells the packages as JSON; the AppxManifest.xml in
/// the folder of each package holds its &lt;StartupTask TaskId Enabled DisplayName&gt; (uap5:, desktop: … – any namespace) inside an Extension of the
/// category "windows.startupTask"; the program is the Extension's Executable or else the one of its Application.
/// </summary>
public static class AppPackages
{
    /// <summary>A package as Get-AppxPackage tells it (frameworks and packages without a folder are left out by the script).</summary>
    public sealed record Package(string Name, string FamilyName, string FullName, string Location, string Publisher);

    /// <summary>A startup task of a manifest: its id, whether the app brings it switched on, its name, the program and the name of its app.</summary>
    public sealed record StartupTask(string TaskId, bool Enabled, string DisplayName, string Executable, string AppDisplayName);

    /// <summary>What ThixCleaner reads of a manifest: the name and publisher of the package and its startup tasks.</summary>
    public sealed record Manifest(string DisplayName, string PublisherDisplayName, IReadOnlyList<StartupTask> StartupTasks);

    /// <summary>The name of a package's manifest in its folder.</summary>
    public const string ManifestName = "AppxManifest.xml";

    /// <summary>A name Windows looks up in the package's resources ("ms-resource:AppName").</summary>
    public const string ResourcePrefix = "ms-resource:";

    /// <summary>
    /// The listing for "powershell -EncodedCommand": the packages of this user as JSON, every character beyond ASCII written as \uXXXX – so the code
    /// page of the console can never garble a name or a folder.
    /// </summary>
    public const string ListScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $ProgressPreference = 'SilentlyContinue'
        $packages = @(Get-AppxPackage | Where-Object { -not $_.IsFramework -and $_.InstallLocation } | ForEach-Object {
          [pscustomobject]@{ name = $_.Name; familyName = $_.PackageFamilyName; fullName = $_.PackageFullName; location = $_.InstallLocation; publisher = $_.Publisher }
        })
        $json = ConvertTo-Json -InputObject $packages -Compress
        [regex]::Replace($json, '[^\x00-\x7F]', { param($match) '\u{0:x4}' -f [int][char]$match.Value })
        """;

    /// <summary>The arguments of the listing (read only – the read-only end-to-end test lets exactly these through).</summary>
    public static IReadOnlyList<string> ListArguments { get; } = ["-NoProfile", "-NonInteractive", "-EncodedCommand", ProgramService.EncodedCommand(ListScript)];

    /// <summary>The packages of the JSON of <see cref="ListScript"/> (an array, or one object); nothing when it is no such JSON.</summary>
    public static IReadOnlyList<Package> Parse(string json) => TryParse(json, out var packages) ? packages : [];

    /// <summary>
    /// The packages of the JSON of <see cref="ListScript"/> (an array, or one object); false when the output is no such JSON at all – PowerShell in the
    /// Constrained Language Mode, which an administrator can enforce, refuses the script and answers with an error instead (then the list is unknown,
    /// not empty: the page says so). An empty array is a list without packages.
    /// </summary>
    public static bool TryParse(string output, out IReadOnlyList<Package> packages)
    {
        packages = [];
        var start = output.IndexOfAny(['[', '{']);
        if (start < 0)
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(output[start..]);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            {
                return false;
            }

            var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : [root];
            packages = items
                .Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => new Package(Text(item, "name"), Text(item, "familyName"), Text(item, "fullName"), Text(item, "location"), Text(item, "publisher")))
                .Where(package => package.FamilyName.Length > 0 && package.Location.Length > 0)
                .ToList();
            return true;
        }
    }

    /// <summary>The manifest as its file holds it: UTF-8 – most begin with its byte order mark – or the encoding its byte order mark names.</summary>
    public static Manifest? ReadManifest(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ReadManifest(reader.ReadToEnd());
    }

    /// <summary>The name, the publisher and the startup tasks of a manifest; null when it has no startup task or is no XML.</summary>
    public static Manifest? ReadManifest(string xml)
    {
        if (!xml.Contains("windows.startupTask", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        XDocument document;
        try
        {
            // a byte order mark left in the text is no XML
            document = XDocument.Parse(xml.TrimStart('﻿'));
        }
        catch (XmlException)
        {
            return null;
        }

        if (document.Root is not { } root)
        {
            return null;
        }

        var tasks = root.Descendants().Where(element => element.Name.LocalName == "StartupTask").Select(TaskOf).OfType<StartupTask>().ToList();
        if (tasks.Count == 0)
        {
            return null;
        }

        var properties = ChildOf(root, "Properties");
        return new Manifest(ChildOf(properties, "DisplayName")?.Value.Trim() ?? "", ChildOf(properties, "PublisherDisplayName")?.Value.Trim() ?? "", tasks);
    }

    /// <summary>The common name of a publisher ("CN=Microsoft Corporation, O=…" → "Microsoft Corporation"; a quoted one without its quotes); "" for a GUID.</summary>
    public static string PublisherName(string publisher)
    {
        var start = publisher.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? 3
            : publisher.IndexOf(", CN=", StringComparison.OrdinalIgnoreCase) is var index and >= 0 ? index + 5
            : -1;
        if (start < 0)
        {
            return "";
        }

        var rest = publisher[start..];
        var name = rest.StartsWith('"')
            ? rest[1..].Split('"')[0]
            : rest.Split(',')[0];
        return Guid.TryParse(name.Trim(), out _) ? "" : name.Trim();
    }

    /// <summary>Whether the text names a resource of the package instead of being the text itself.</summary>
    public static bool IsResourceReference(string text) => text.TrimStart().StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase);

    private static StartupTask? TaskOf(XElement task)
    {
        var extension = task.Parent;
        if (extension is null || !string.Equals(AttributeOf(extension, "Category"), "windows.startupTask", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var taskId = AttributeOf(task, "TaskId");
        if (taskId.Length == 0)
        {
            return null;
        }

        var application = task.Ancestors().FirstOrDefault(element => element.Name.LocalName == "Application");
        var executable = AttributeOf(extension, "Executable");
        if (executable.Length == 0 && application is not null)
        {
            executable = AttributeOf(application, "Executable");
        }

        var appName = application is not null && ChildOf(application, "VisualElements") is { } visual ? AttributeOf(visual, "DisplayName") : "";
        var enabled = AttributeOf(task, "Enabled") is "true" or "1";
        return new StartupTask(taskId, enabled, AttributeOf(task, "DisplayName"), executable, appName);
    }

    private static XElement? ChildOf(XElement? parent, string localName) => parent?.Elements().FirstOrDefault(element => element.Name.LocalName == localName);

    private static string AttributeOf(XElement element, string name) => element.Attribute(name)?.Value.Trim() ?? "";

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";
}
