using System.Globalization;
using System.Security;
using System.Text;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The <c>defaults</c> tool of macOS in memory (the demo and the tests; <see cref="ScriptedCommandRunner.Route"/>): domains with typed keys,
/// answered like the real tool – <c>export &lt;domain&gt; -</c> (an XML plist, an empty one for a domain that does not exist), <c>read</c>,
/// <c>write</c> with -bool / -int / -float / -string (no type: a string), <c>delete</c> – with its exit codes (1 for a missing key or a domain
/// that may not be written). A key can also hold a value of another type (<see cref="SeedOther"/>), which a tweak never changes.
/// </summary>
public sealed class MemoryDefaults
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, object>> _domains = new(StringComparer.Ordinal);
    private readonly HashSet<string> _denied = new(StringComparer.Ordinal);

    /// <summary>
    /// <c>export</c> of a domain that does not exist answers like <c>defaults read</c>: "Domain … does not exist", exit code 1 (tests: whichever way the
    /// real tool answers, such a domain is empty, not unknown). Off: an empty plist, exit code 0.
    /// </summary>
    public bool MissingDomainFails { get; set; }

    /// <summary>A key with its value (demo, tests).</summary>
    public void Seed(string domain, string key, PreferenceValue value)
    {
        lock (_gate)
        {
            DomainOf(domain, create: true)![key] = value;
        }
    }

    /// <summary>A key with a value of another type, as plist XML ("&lt;array/&gt;", "&lt;date&gt;…&lt;/date&gt;").</summary>
    public void SeedOther(string domain, string key, string plistXml)
    {
        lock (_gate)
        {
            DomainOf(domain, create: true)![key] = new Other(plistXml);
        }
    }

    /// <summary>Writes and deletes in the domain fail (exit code 1), like a domain macOS protects.</summary>
    public void Deny(string domain)
    {
        lock (_gate)
        {
            _denied.Add(Normalize(domain));
        }
    }

    /// <summary>The value of the key (null: not set or of another type).</summary>
    public PreferenceValue? Get(string domain, string key)
    {
        lock (_gate)
        {
            return DomainOf(domain, create: false)?.GetValueOrDefault(key) as PreferenceValue;
        }
    }

    /// <summary>Whether the key is set (in any type).</summary>
    public bool Has(string domain, string key)
    {
        lock (_gate)
        {
            return DomainOf(domain, create: false)?.ContainsKey(key) == true;
        }
    }

    /// <summary>One call of <c>defaults</c> with its arguments.</summary>
    public ProcessResult Run(IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
        {
            return Usage();
        }

        lock (_gate)
        {
            return arguments[0] switch
            {
                "export" when arguments.Count == 3 && arguments[2] == "-" => Export(arguments[1]),
                "read" when arguments.Count == 3 => Read(arguments[1], arguments[2]),
                "write" when arguments.Count >= 4 => Write(arguments[1], arguments[2], [.. arguments.Skip(3)]),
                "delete" when arguments.Count == 3 => Delete(arguments[1], arguments[2]),
                _ => Usage(),
            };
        }
    }

    private ProcessResult Export(string domain)
    {
        if (MissingDomainFails && DomainOf(domain, create: false) is null)
        {
            return new ProcessResult(1, "", $"\nDomain {domain} does not exist\n");
        }

        var text = new StringBuilder("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>

            """);
        foreach (var (key, value) in (IEnumerable<KeyValuePair<string, object>>?)DomainOf(domain, create: false) ?? [])
        {
            text.Append("\t<key>").Append(SecurityElement.Escape(key)).Append("</key>\n\t").Append(ElementOf(value)).Append('\n');
        }

        return new ProcessResult(0, text.Append("</dict>\n</plist>\n").ToString(), "");
    }

    private ProcessResult Read(string domain, string key)
    {
        if (DomainOf(domain, create: false)?.GetValueOrDefault(key) is not { } value)
        {
            return Missing(domain, key);
        }

        var output = value switch
        {
            PreferenceValue { Kind: PreferenceKind.Bool } flag => flag.Flag == true ? "1" : "0",
            PreferenceValue preference => preference.DisplayData,
            Other other => other.Xml,
            _ => "",
        };
        return new ProcessResult(0, output + "\n", "");
    }

    private ProcessResult Write(string domain, string key, IReadOnlyList<string> rest)
    {
        if (_denied.Contains(Normalize(domain)))
        {
            return new ProcessResult(1, "", $"Could not write domain {domain}; exiting");
        }

        PreferenceValue? value = rest switch
        {
            [var text] => PreferenceValue.String(text),
            ["-string", var text] => PreferenceValue.String(text),
            ["-bool" or "-boolean", var flag] => flag.ToLowerInvariant() switch
            {
                "true" or "yes" or "1" => PreferenceValue.Bool(true),
                "false" or "no" or "0" => PreferenceValue.Bool(false),
                _ => null,
            },
            ["-int" or "-integer", var number] => long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? PreferenceValue.Int(whole) : null,
            ["-float", var number] => double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? PreferenceValue.Float(real) : null,
            _ => null,
        };
        if (value is null)
        {
            return Usage();
        }

        DomainOf(domain, create: true)![key] = value;
        return new ProcessResult(0, "", "");
    }

    private ProcessResult Delete(string domain, string key)
    {
        if (_denied.Contains(Normalize(domain)))
        {
            return new ProcessResult(1, "", $"Could not write domain {domain}; exiting");
        }

        if (DomainOf(domain, create: false) is not { } values || !values.Remove(key))
        {
            return Missing(domain, key);
        }

        return new ProcessResult(0, "", "");
    }

    private static ProcessResult Missing(string domain, string key) =>
        new(1, "", $"\nThe domain/default pair of ({domain}, {key}) does not exist\n");

    private static ProcessResult Usage() => new(1, "", "Command line interface to a user's defaults.");

    private Dictionary<string, object>? DomainOf(string domain, bool create)
    {
        var name = Normalize(domain);
        if (_domains.TryGetValue(name, out var values))
        {
            return values;
        }

        if (!create)
        {
            return null;
        }

        values = new Dictionary<string, object>(StringComparer.Ordinal);
        _domains[name] = values;
        return values;
    }

    /// <summary>The global domain answers to its three names.</summary>
    private static string Normalize(string domain) => domain is "-g" or "-globalDomain" or "NSGlobalDomain" ? "NSGlobalDomain" : domain;

    private static string ElementOf(object value) => value switch
    {
        PreferenceValue { Kind: PreferenceKind.Bool } flag => flag.Flag == true ? "<true/>" : "<false/>",
        PreferenceValue { Kind: PreferenceKind.Integer } number => $"<integer>{number.DisplayData}</integer>",
        PreferenceValue { Kind: PreferenceKind.Real } real => $"<real>{real.DisplayData}</real>",
        PreferenceValue text => $"<string>{SecurityElement.Escape(text.Text ?? "")}</string>",
        Other other => other.Xml,
        _ => "<string/>",
    };

    /// <summary>A value of another type, kept as its plist XML.</summary>
    private sealed record Other(string Xml);
}
