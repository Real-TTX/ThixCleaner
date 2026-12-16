using System.Globalization;
using System.Text;

namespace ThixCleaner.Core.Machines;

/// <summary>The kind of a registry value (the business layer's own, so nothing outside Windows needs Microsoft.Win32).</summary>
public enum RegistryKind
{
    None,
    String,
    ExpandString,
    MultiString,
    DWord,
    QWord,
    Binary,

    /// <summary>
    /// A kind .NET cannot read, kept as it is stored: its type number (<see cref="RegistryValue.RawType"/>) and its bytes – REG_DWORD_BIG_ENDIAN (5),
    /// REG_LINK (6), REG_RESOURCE_LIST (8), REG_FULL_RESOURCE_DESCRIPTOR (9), REG_RESOURCE_REQUIREMENTS_LIST (10), any other number, and a DWORD or
    /// QWORD with more bytes than one holds (a shorter one is read as the number it holds and written back in its full size).
    /// </summary>
    Raw,
}

/// <summary>
/// A registry value with its data – JSON-friendly (the journal of a run and the job of the elevated helper carry it): text for String and
/// ExpandString (never expanded), lines for MultiString, a number for DWord (32 bit, as written) and QWord, bytes for Binary and None, the type
/// number and the bytes for Raw.
/// </summary>
public sealed record RegistryValue
{
    /// <summary>The name ("" is the default value of the key).</summary>
    public string Name { get; init; } = "";

    public RegistryKind Kind { get; init; }

    public string? Text { get; init; }

    public string[]? Lines { get; init; }

    public long? Number { get; init; }

    public byte[]? Bytes { get; init; }

    /// <summary>The type number of a <see cref="RegistryKind.Raw"/> value as the registry stores it (REG_LINK = 6 …).</summary>
    public int? RawType { get; init; }

    public static RegistryValue String(string name, string text) => new() { Name = name, Kind = RegistryKind.String, Text = text };

    public static RegistryValue ExpandString(string name, string text) => new() { Name = name, Kind = RegistryKind.ExpandString, Text = text };

    public static RegistryValue MultiString(string name, params string[] lines) => new() { Name = name, Kind = RegistryKind.MultiString, Lines = lines };

    public static RegistryValue DWord(string name, int number) => new() { Name = name, Kind = RegistryKind.DWord, Number = number };

    public static RegistryValue QWord(string name, long number) => new() { Name = name, Kind = RegistryKind.QWord, Number = number };

    public static RegistryValue Binary(string name, params byte[] bytes) => new() { Name = name, Kind = RegistryKind.Binary, Bytes = bytes };

    /// <summary>A value of a kind .NET cannot read: the type number and the bytes as stored.</summary>
    public static RegistryValue Raw(string name, int type, params byte[] bytes) => new() { Name = name, Kind = RegistryKind.Raw, RawType = type, Bytes = bytes };

    /// <summary>The data as text for a list or a message ("C:\Program Files\…", "0x00000001", "02 00 00 00 …").</summary>
    public string DisplayData => Kind switch
    {
        RegistryKind.String or RegistryKind.ExpandString => Text ?? "",
        RegistryKind.MultiString => string.Join(" | ", Lines ?? []),
        RegistryKind.DWord => $"0x{unchecked((uint)(Number ?? 0)):x8} ({unchecked((uint)(Number ?? 0))})",
        RegistryKind.QWord => $"0x{(Number ?? 0):x16} ({Number ?? 0})",
        _ => string.Join(' ', (Bytes ?? []).Select(b => b.ToString("x2", CultureInfo.InvariantCulture))),
    };

    /// <summary>A rough size for the journal and the backup (the data, in bytes).</summary>
    public long ByteSize => Kind switch
    {
        RegistryKind.String or RegistryKind.ExpandString => ((Text?.Length ?? 0) + 1) * 2L,
        RegistryKind.MultiString => (Lines ?? []).Sum(line => (line.Length + 1) * 2L) + 2,
        RegistryKind.DWord => 4,
        RegistryKind.QWord => 8,
        _ => Bytes?.Length ?? 0,
    } + Name.Length * 2L;
}

/// <summary>A key with its values and sub keys, as it was before a change (the backup of a registry fix; written back by the revert).</summary>
public sealed record RegistryKeySnapshot
{
    public string Key { get; init; } = "";

    public List<RegistryValue> Values { get; init; } = [];

    public List<RegistryKeySnapshot> SubKeys { get; init; } = [];

    public long ByteSize => Values.Sum(value => value.ByteSize) + SubKeys.Sum(sub => sub.ByteSize) + Key.Length * 2L;

    public int ValueCount => Values.Count + SubKeys.Sum(sub => sub.ValueCount);
}

/// <summary>
/// The registry of the machine (<see cref="Machine.Registry"/>, Windows): keys are written "HKCU\Software\…", "HKLM\SOFTWARE\WOW6432Node\…"
/// (the 32-bit view is named, as in regedit: the real registry is opened in its 64-bit view). <see cref="WindowsRegistry"/> is this computer,
/// <see cref="MemoryRegistry"/> the demo and the tests. Names compare case-insensitively.
/// </summary>
public interface IRegistry
{
    bool KeyExists(string key);

    /// <summary>The names of the sub keys (nothing when the key is missing).</summary>
    IReadOnlyList<string> SubKeyNames(string key);

    /// <summary>The values of the key (nothing when the key is missing; a value that cannot be read is left out – <see cref="ValueNames"/> still names it).</summary>
    IReadOnlyList<RegistryValue> Values(string key);

    /// <summary>The names of every value of the key, also of one that cannot be read (nothing when the key is missing).</summary>
    IReadOnlyList<string> ValueNames(string key);

    RegistryValue? GetValue(string key, string name);

    /// <summary>Writes a value (creates the key when it is missing).</summary>
    void SetValue(string key, RegistryValue value);

    /// <summary>Deletes a value; false when it was not there.</summary>
    bool DeleteValue(string key, string name);

    void CreateKey(string key);

    /// <summary>Deletes a key with all its sub keys; false when it was not there.</summary>
    bool DeleteKey(string key);
}

/// <summary>Registry key paths: one spelling ("HKCU\Software\…"), parent, name, and the long hive names of a .reg file.</summary>
public static class RegistryPath
{
    private static readonly (string Short, string Long)[] Hives =
    [
        ("HKCU", "HKEY_CURRENT_USER"),
        ("HKLM", "HKEY_LOCAL_MACHINE"),
        ("HKCR", "HKEY_CLASSES_ROOT"),
        ("HKU", "HKEY_USERS"),
        ("HKCC", "HKEY_CURRENT_CONFIG"),
    ];

    /// <summary>"HKEY_CURRENT_USER/Software\x\" → "HKCU\Software\x".</summary>
    public static string Normalize(string key)
    {
        var parts = key.Trim().Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            throw new ArgumentException("A registry key is needed.", nameof(key));
        }

        var hive = Hives.FirstOrDefault(pair => pair.Short.Equals(parts[0], StringComparison.OrdinalIgnoreCase) || pair.Long.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (hive.Short is null)
        {
            throw new ArgumentException($"{key} names no hive (HKCU, HKLM, HKCR, HKU, HKCC).", nameof(key));
        }

        parts[0] = hive.Short;
        return string.Join('\\', parts);
    }

    /// <summary>"HKCU", "HKLM" …</summary>
    public static string Hive(string key) => Normalize(key).Split('\\')[0];

    /// <summary>The part below the hive ("Software\Microsoft").</summary>
    public static string SubPath(string key)
    {
        var normalized = Normalize(key);
        var index = normalized.IndexOf('\\');
        return index < 0 ? "" : normalized[(index + 1)..];
    }

    public static string Combine(string key, string subKey) => Normalize(key + "\\" + subKey);

    public static string? Parent(string key)
    {
        var normalized = Normalize(key);
        var index = normalized.LastIndexOf('\\');
        return index < 0 ? null : normalized[..index];
    }

    public static string Name(string key)
    {
        var normalized = Normalize(key);
        return normalized[(normalized.LastIndexOf('\\') + 1)..];
    }

    /// <summary>The number of parts, the hive included ("HKCU\Software" = 2).</summary>
    public static int Depth(string key) => Normalize(key).Split('\\').Length;

    public static bool AreEqual(string first, string second) => string.Equals(Normalize(first), Normalize(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>The key is <paramref name="parent"/> or lies below it.</summary>
    public static bool IsAtOrInside(string key, string parent)
    {
        var normalizedKey = Normalize(key);
        var normalizedParent = Normalize(parent);
        return normalizedKey.Equals(normalizedParent, StringComparison.OrdinalIgnoreCase)
               || normalizedKey.StartsWith(normalizedParent + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"HKEY_CURRENT_USER\Software\…" (a .reg file).</summary>
    public static string LongForm(string key)
    {
        var normalized = Normalize(key);
        var hive = Hive(normalized);
        return Hives.First(pair => pair.Short == hive).Long + normalized[hive.Length..];
    }
}

/// <summary>
/// A key could not be taken whole: a value of it (or of a sub key) could not be read. A key is never removed without a full snapshot, so
/// <see cref="Business.RunSession.RemoveRegistryKey"/> leaves it with this reason.
/// </summary>
public sealed class IncompleteSnapshotException(string message) : IOException(message);

/// <summary>Snapshots of keys and the .reg file of a backup ("Windows Registry Editor Version 5.00", for a manual restore with regedit).</summary>
public static class RegistrySnapshots
{
    /// <summary>
    /// The key with everything in it (null when it is missing). Every value must come along – also the kinds .NET cannot read (<see cref="RegistryKind.Raw"/>);
    /// a value that cannot be read at all throws <see cref="IncompleteSnapshotException"/>.
    /// </summary>
    public static RegistryKeySnapshot? Take(IRegistry registry, string key)
    {
        if (!registry.KeyExists(key))
        {
            return null;
        }

        var normalized = Canonical(registry, key);
        var values = registry.Values(normalized);
        var missing = registry.ValueNames(normalized).FirstOrDefault(name => !values.Any(value => value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        if (missing is not null)
        {
            throw new IncompleteSnapshotException(F(
                "Der Wert „{0}“ in {1} lässt sich nicht lesen und damit nicht sichern – ohne vollständige Sicherung wird der Schlüssel nicht entfernt.",
                "The value “{0}” in {1} cannot be read and so cannot be backed up – without a complete backup the key is not removed.",
                missing.Length == 0 ? T("(Standard)", "(Default)") : missing, normalized));
        }

        return new RegistryKeySnapshot
        {
            Key = normalized,
            Values = [.. values],
            SubKeys = [.. registry.SubKeyNames(normalized).Select(name => Take(registry, RegistryPath.Combine(normalized, name))).OfType<RegistryKeySnapshot>()],
        };
    }

    /// <summary>The key as the registry spells it (each part as its parent lists it; a missing part as given).</summary>
    public static string Canonical(IRegistry registry, string key)
    {
        var parts = RegistryPath.Normalize(key).Split('\\');
        var current = parts[0];
        foreach (var part in parts.Skip(1))
        {
            var name = registry.SubKeyNames(current).FirstOrDefault(candidate => candidate.Equals(part, StringComparison.OrdinalIgnoreCase)) ?? part;
            current += "\\" + name;
        }

        return current;
    }

    /// <summary>The keys and values of a snapshot together (the key itself included).</summary>
    public static int Count(RegistryKeySnapshot snapshot) => 1 + snapshot.Values.Count + snapshot.SubKeys.Sum(Count);

    /// <summary>
    /// Whether the key holds a value of that name although <see cref="IRegistry.GetValue"/> gave nothing for it: it is there, but cannot be read – so it
    /// is neither "missing" nor "none before", and nothing may overwrite or remove it without its data.
    /// </summary>
    public static bool IsUnreadable(IRegistry registry, string key, string name, RegistryValue? read) =>
        read is null && registry.ValueNames(key).Any(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why a value that cannot be read is left as it is.</summary>
    public static string UnreadableReason(string name) =>
        F("Der Wert „{0}“ ist da, lässt sich aber nicht lesen und damit nicht sichern – er bleibt, wie er ist.",
            "The value “{0}” is there but cannot be read and so cannot be backed up – it stays as it is.", name.Length == 0 ? T("(Standard)", "(Default)") : name);

    /// <summary>Whether two values hold the same data (record equality compares the arrays by reference, so not with ==).</summary>
    public static bool SameData(RegistryValue? first, RegistryValue? second)
    {
        if (first is null || second is null)
        {
            return first is null && second is null;
        }

        return first.Name.Equals(second.Name, StringComparison.OrdinalIgnoreCase)
               && first.Kind == second.Kind
               && first.RawType == second.RawType
               && string.Equals(first.Text, second.Text, StringComparison.Ordinal)
               && first.Number == second.Number
               && (first.Lines ?? []).SequenceEqual(second.Lines ?? [], StringComparer.Ordinal)
               && (first.Bytes ?? []).SequenceEqual(second.Bytes ?? []);
    }

    /// <summary>Writes the key back as it was (values that were added meanwhile stay).</summary>
    public static void Restore(IRegistry registry, RegistryKeySnapshot snapshot)
    {
        registry.CreateKey(snapshot.Key);
        foreach (var value in snapshot.Values)
        {
            registry.SetValue(snapshot.Key, value);
        }

        foreach (var sub in snapshot.SubKeys)
        {
            Restore(registry, sub);
        }
    }

    /// <summary>The text of a .reg file with the given keys (with all their values and sub keys) and single values.</summary>
    public static string ToRegFile(IEnumerable<RegistryKeySnapshot> keys, IEnumerable<(string Key, RegistryValue Value)> values)
    {
        var text = new StringBuilder("Windows Registry Editor Version 5.00\r\n");
        foreach (var key in keys)
        {
            AppendKey(text, key);
        }

        foreach (var group in values.GroupBy(pair => RegistryPath.Normalize(pair.Key), StringComparer.OrdinalIgnoreCase))
        {
            text.Append("\r\n[").Append(RegistryPath.LongForm(group.Key)).Append("]\r\n");
            foreach (var (_, value) in group)
            {
                AppendValue(text, value);
            }
        }

        return text.ToString();
    }

    private static void AppendKey(StringBuilder text, RegistryKeySnapshot key)
    {
        text.Append("\r\n[").Append(RegistryPath.LongForm(key.Key)).Append("]\r\n");
        foreach (var value in key.Values)
        {
            AppendValue(text, value);
        }

        foreach (var sub in key.SubKeys)
        {
            AppendKey(text, sub);
        }
    }

    private static void AppendValue(StringBuilder text, RegistryValue value)
    {
        if (HasControlCharacters(value.Name))
        {
            // a name with a line break cannot be written into a .reg file (the journal keeps the value)
            text.Append("; ein Wert mit Steuerzeichen im Namen steht nur in journal.json\r\n");
            return;
        }

        var name = value.Name.Length == 0 ? "@" : $"\"{Escape(value.Name)}\"";
        var data = value.Kind switch
        {
            // regedit writes a text with line breaks as hex(1): a quoted one would break the file
            RegistryKind.String when HasControlCharacters(value.Text ?? "") => Hex("hex(1)", Encoding.Unicode.GetBytes((value.Text ?? "") + "\0")),
            RegistryKind.String => $"\"{Escape(value.Text ?? "")}\"",
            RegistryKind.DWord => $"dword:{unchecked((uint)(value.Number ?? 0)):x8}",
            RegistryKind.QWord => Hex("hex(b)", BitConverter.GetBytes(value.Number ?? 0)),
            RegistryKind.ExpandString => Hex("hex(2)", Encoding.Unicode.GetBytes((value.Text ?? "") + "\0")),
            RegistryKind.MultiString => Hex("hex(7)", Encoding.Unicode.GetBytes(string.Concat((value.Lines ?? []).Select(line => line + "\0")) + "\0")),
            RegistryKind.Binary => Hex("hex", value.Bytes ?? []),
            // regedit's way for every other kind: its type number in hex – hex(5) big endian, hex(6) link, hex(8) / hex(9) / hex(a) resources
            RegistryKind.Raw => Hex($"hex({value.RawType ?? 0:x})", value.Bytes ?? []),
            _ => Hex("hex(0)", value.Bytes ?? []),
        };
        text.Append(name).Append('=').Append(data).Append("\r\n");
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static bool HasControlCharacters(string text) => text.Any(character => character < ' ');

    /// <summary>The bytes of a .reg file as regedit reads them: UTF-16 little endian with its byte order mark (else umlauts come back garbled).</summary>
    public static byte[] RegFileBytes(string text) => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];

    /// <summary>"hex:01,02,…" wrapped like regedit writes it (lines of about 80 characters, continued with a backslash).</summary>
    private static string Hex(string prefix, byte[] bytes)
    {
        var text = new StringBuilder(prefix).Append(':');
        var lineLength = text.Length;
        for (var index = 0; index < bytes.Length; index++)
        {
            var piece = bytes[index].ToString("x2", CultureInfo.InvariantCulture) + (index < bytes.Length - 1 ? "," : "");
            if (lineLength + piece.Length > 77 && index < bytes.Length - 1)
            {
                text.Append("\\\r\n  ");
                lineLength = 2;
            }

            text.Append(piece);
            lineLength += piece.Length;
        }

        return text.ToString();
    }
}
