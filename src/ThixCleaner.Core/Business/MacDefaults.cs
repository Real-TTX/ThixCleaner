using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The macOS preferences through the <c>defaults</c> tool of the machine (<see cref="Machine.Commands"/>; an argument list, never a shell):
/// a whole domain read as XML (<c>defaults export &lt;domain&gt; -</c>, types kept exactly), a key written with its type, a key deleted, and
/// whether a configuration profile manages a key (/Library/Managed Preferences). cfprefsd caches the preferences, so a tweak never writes plist
/// files itself.
/// </summary>
internal static partial class MacDefaults
{
    public const string Program = "defaults";

    /// <summary>The domain of the global preferences (its managed file is ".GlobalPreferences").</summary>
    public const string GlobalDomain = "NSGlobalDomain";

    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,199}$")]
    private static partial Regex DomainPattern();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9 ._-]{0,199}$")]
    private static partial Regex KeyPattern();

    /// <summary>A domain like "com.apple.finder" or "NSGlobalDomain" (never a path, never an option).</summary>
    public static bool IsValidDomain(string domain) => DomainPattern().IsMatch(domain);

    /// <summary>A key like "AppleShowAllFiles", "show-recents" or "Siri Data Sharing Opt-In Status" (never an option).</summary>
    public static bool IsValidKey(string key) => KeyPattern().IsMatch(key) && !key.EndsWith(' ');

    /// <summary>
    /// Every key of the domain with its value (a key of another type – an array, a date, data – is there with null). Empty when the domain does not
    /// exist yet – whether <c>defaults</c> answers that with an empty plist or with "Domain … does not exist" and an exit code of its own (as
    /// <c>defaults read</c> does; writing a key is what makes the domain); null when <c>defaults</c> cannot be asked.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, PreferenceValue?>?> ExportAsync(string domain, CancellationToken cancellationToken = default)
    {
        EnsureValid(domain, null);
        if (Machine.Commands.Find(Program) is null)
        {
            return null;
        }

        var result = await Machine.Commands.RunAsync(Program, ["export", domain, "-"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            return Parse(result.Output);
        }

        return IsMissingDomain(result) ? new Dictionary<string, PreferenceValue?>(StringComparer.Ordinal) : null;
    }

    /// <summary>The answer of <c>defaults</c> for a domain that does not exist yet ("Domain com.apple.desktopservices does not exist").</summary>
    private static bool IsMissingDomain(ProcessResult result) =>
        result.ExitCode is > 0 and < 128 && result.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>defaults write &lt;domain&gt; &lt;key&gt; -bool true</c> (the type of the value decides the option).</summary>
    public static Task<ProcessResult> WriteAsync(string domain, string key, PreferenceValue value, CancellationToken cancellationToken = default)
    {
        EnsureValid(domain, key);
        return Machine.Commands.RunAsync(Program, ["write", domain, key, .. value.WriteArguments], cancellationToken: cancellationToken);
    }

    /// <summary><c>defaults delete &lt;domain&gt; &lt;key&gt;</c>: the key is "not set" again.</summary>
    public static Task<ProcessResult> DeleteAsync(string domain, string key, CancellationToken cancellationToken = default)
    {
        EnsureValid(domain, key);
        return Machine.Commands.RunAsync(Program, ["delete", domain, key], cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Whether a configuration profile (MDM) sets the key: the managed preferences of the device and of this user
    /// (/Library/Managed Preferences/[&lt;user&gt;/]&lt;domain&gt;.plist). True: a profile sets it; null: such a file is there but cannot be read
    /// (plutil fails or is missing, the file is denied or no plist) – that counts as managed, never as free; false: no profile sets it.
    /// </summary>
    public static async Task<bool?> IsManagedAsync(string domain, string key, CancellationToken cancellationToken = default)
    {
        EnsureValid(domain, key);
        var file = domain == GlobalDomain ? ".GlobalPreferences" : domain;
        var user = Machine.Paths[KnownFolder.Home] is { } home ? MachinePath.GetFileName(home) : null;
        string[] places = user is { Length: > 0 }
            ? [$"/Library/Managed Preferences/{file}.plist", $"/Library/Managed Preferences/{user}/{file}.plist"]
            : [$"/Library/Managed Preferences/{file}.plist"];
        var unreadable = false;
        foreach (var place in places)
        {
            Dictionary<string, object?>? plist;
            try
            {
                if (!Machine.Files.FileExists(place))
                {
                    continue;
                }

                plist = await Plist.ReadAsync(place, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                plist = null;
            }

            if (plist is null)
            {
                unreadable = true;
                continue;
            }

            if (plist.ContainsKey(key))
            {
                return true;
            }
        }

        return unreadable ? null : false;
    }

    /// <summary>The top dictionary of an exported domain with each value in its exact type (null for another type); null when it is no plist.</summary>
    internal static Dictionary<string, PreferenceValue?>? Parse(string xml)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), Settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        if (document.Root?.Elements().FirstOrDefault() is not { Name.LocalName: "dict" } dict)
        {
            return null;
        }

        var values = new Dictionary<string, PreferenceValue?>(StringComparer.Ordinal);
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
                values[key] = ValueOf(element);
                key = null;
            }
        }

        return values;
    }

    private static PreferenceValue? ValueOf(XElement element) => element.Name.LocalName switch
    {
        "true" => PreferenceValue.Bool(true),
        "false" => PreferenceValue.Bool(false),
        "integer" => long.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? PreferenceValue.Int(number) : null,
        "real" => double.TryParse(element.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? PreferenceValue.Float(real) : null,
        "string" => PreferenceValue.String(element.Value),
        _ => null,
    };

    private static void EnsureValid(string domain, string? key)
    {
        if (!IsValidDomain(domain) || key is not null && !IsValidKey(key))
        {
            throw new ArgumentException($"„{domain}{(key is null ? "" : " › " + key)}“ ist keine Einstellung, die ThixCleaner ändert.");
        }
    }
}
