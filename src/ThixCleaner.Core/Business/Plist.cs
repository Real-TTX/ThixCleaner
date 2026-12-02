using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Business;

/// <summary>
/// Property lists of macOS (Info.plist of an app, the plist of a LaunchAgent): the XML form is read here; a binary one is turned into XML by
/// "plutil -convert xml1" on this computer (<see cref="ReadAsync"/>). Values: string, bool, long, double, a list, a dictionary.
/// </summary>
public static class Plist
{
    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };

    /// <summary>The dictionary at the top of the plist file, or null when it cannot be read.</summary>
    public static async Task<Dictionary<string, object?>?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        byte[] bytes;
        try
        {
            bytes = Machine.Files.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (bytes.Length >= 6 && System.Text.Encoding.ASCII.GetString(bytes, 0, 6) == "bplist")
        {
            if (Machine.Commands.Find("plutil") is null)
            {
                return null;
            }

            var converted = await Machine.Commands.RunAsync("plutil", ["-convert", "xml1", "-o", "-", path], cancellationToken: cancellationToken).ConfigureAwait(false);
            return converted.Succeeded ? Parse(converted.Output) : null;
        }

        return Parse(System.Text.Encoding.UTF8.GetString(bytes));
    }

    /// <summary>The dictionary at the top of an XML plist, or null when it is none.</summary>
    public static Dictionary<string, object?>? Parse(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), Settings);
            var document = XDocument.Load(reader);
            return document.Root?.Elements().FirstOrDefault() is { Name.LocalName: "dict" } dict ? Dictionary(dict) : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public static string? String(IReadOnlyDictionary<string, object?> plist, string key) => plist.GetValueOrDefault(key) as string;

    /// <summary>A list of texts (ProgramArguments); empty when it is missing.</summary>
    public static IReadOnlyList<string> Strings(IReadOnlyDictionary<string, object?> plist, string key) =>
        plist.GetValueOrDefault(key) is List<object?> list ? [.. list.OfType<string>()] : [];

    public static bool? Bool(IReadOnlyDictionary<string, object?> plist, string key) => plist.GetValueOrDefault(key) as bool?;

    private static Dictionary<string, object?> Dictionary(XElement dict)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        string? key = null;
        foreach (var element in dict.Elements())
        {
            if (element.Name.LocalName == "key")
            {
                key = element.Value;
                continue;
            }

            if (key is not null)
            {
                result[key] = Value(element);
                key = null;
            }
        }

        return result;
    }

    private static object? Value(XElement element) => element.Name.LocalName switch
    {
        "dict" => Dictionary(element),
        "array" => element.Elements().Select(Value).ToList(),
        "string" or "date" or "data" => element.Value,
        "integer" => long.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null,
        "real" => double.TryParse(element.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? real : null,
        "true" => true,
        "false" => false,
        _ => null,
    };
}
