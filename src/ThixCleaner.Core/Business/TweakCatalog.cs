using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The catalog of tweaks (docs/DESIGN.md › Tweaks): data only – the Windows tweaks (TweakCatalog.Windows.cs) and the macOS tweaks
/// (TweakCatalog.Mac.cs), each with its exact changes, the system's standard, the version it needs, the policies that manage it. Ids are stable.
///
/// The edge of the catalog is <see cref="SafetyGuard"/>, which stays as it is: no tweak writes a Policies key, HKLM\SYSTEM, Winlogon, HKU or HKCR,
/// and none lowers the security of the system (Gatekeeper, quarantine, SIP, Defender, UAC, updates). The catalog is also the elevated helper's
/// allow-list: <see cref="IsElevatedPlace"/>, <see cref="AllowsElevated"/> and <see cref="AllowsElevatedRestore"/> come from the compiled catalog,
/// never from a job.
/// </summary>
public static partial class TweakCatalog
{
    public const string CleanerPrefix = TweakDefinition.CleanerPrefix;

    // The names, descriptions and notes are in the language of the program: the catalog is built once per language (the language changes only with a
    // restart; the tests switch it within one process).
    private static readonly Lazy<IReadOnlyList<TweakDefinition>> GermanCatalog = new(() => [.. WindowsTweaks(), .. MacTweaks()]);

    private static readonly Lazy<IReadOnlyList<TweakDefinition>> EnglishCatalog = new(() => [.. WindowsTweaks(), .. MacTweaks()]);

    private static Lazy<IReadOnlyList<TweakDefinition>> Catalog => IsGerman ? GermanCatalog : EnglishCatalog;

    private static IReadOnlyList<TweakDefinition>? _forTests;

    /// <summary>Every tweak of both systems.</summary>
    public static IReadOnlyList<TweakDefinition> All => _forTests ?? Catalog.Value;

    /// <summary>The tweaks of a system.</summary>
    public static IReadOnlyList<TweakDefinition> For(OsPlatform platform) => [.. All.Where(tweak => tweak.Platform == platform)];

    /// <summary>The tweaks of the machine ThixCleaner works on (the demo shows the other system's).</summary>
    public static IReadOnlyList<TweakDefinition> ForThisMachine() => For(Machine.Platform);

    public static TweakDefinition? ById(string id) => All.FirstOrDefault(tweak => tweak.Id.Equals(id, StringComparison.Ordinal));

    /// <summary>The tweak of an item's cleaner id ("tweak.win.explorer.file-extensions").</summary>
    public static TweakDefinition? FromCleanerId(string cleanerId) =>
        cleanerId.StartsWith(CleanerPrefix, StringComparison.Ordinal) ? ById(cleanerId[CleanerPrefix.Length..]) : null;

    /// <summary>The German word of an area.</summary>
    public static string CategoryName(TweakCategory category) => category switch
    {
        TweakCategory.Privacy => T("Datenschutz", "Privacy"),
        TweakCategory.Start => T("Startmenü", "Start menu"),
        TweakCategory.Tips => T("Tipps & Werbung", "Tips & ads"),
        TweakCategory.Explorer => "Explorer",
        TweakCategory.ContextMenu => T("Kontextmenü", "Context menu"),
        TweakCategory.Taskbar => T("Taskleiste", "Taskbar"),
        TweakCategory.Performance => T("Leistung", "Performance"),
        TweakCategory.Input => T("Eingabe", "Input"),
        TweakCategory.Finder => "Finder",
        TweakCategory.Dock => "Dock",
        TweakCategory.Screenshots => T("Bildschirmfotos", "Screenshots"),
        _ => "System",
    };

    /// <summary>
    /// Whether the elevated helper may change the registry at this key for a tweak: exactly the HKLM keys of the catalog's changes and the trees
    /// of their HKLM keys to remove – nothing beside them.
    /// </summary>
    public static bool IsElevatedPlace(string key)
    {
        string normalized;
        try
        {
            normalized = RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return MachineChanges().Any(change => RegistryPath.AreEqual(change.Place, normalized)
                                              || change.KeyToRemove is { } top && RegistryPath.IsAtOrInside(normalized, top));
    }

    /// <summary>
    /// Whether the elevated helper may run this operation of a job: its cleaner id names a catalog tweak, key and value name are exactly one of
    /// that tweak's HKLM changes, a value written is that change's applied or standard data, a value removed is one whose applied or standard
    /// state is "absent", a key removed is that change's key to remove. Everything else is refused, whatever the job says.
    /// </summary>
    public static bool AllowsElevated(JobOperation operation)
    {
        if (FromCleanerId(operation.CleanerId) is not { } tweak)
        {
            return false;
        }

        string key;
        try
        {
            key = RegistryPath.Normalize(operation.Key);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return tweak.Changes.OfType<RegistryChange>().Where(IsMachineChange).Any(change => operation.Kind switch
        {
            JobOperationKind.SetRegistryValue => RegistryPath.AreEqual(change.Place, key) && operation.Value is { } value
                                                 && value.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase)
                                                 && (RegistrySnapshots.SameData(value, change.Applied) || RegistrySnapshots.SameData(value, change.Default)),
            JobOperationKind.RemoveRegistryValue => RegistryPath.AreEqual(change.Place, key)
                                                    && operation.ValueName.Equals(change.Name, StringComparison.OrdinalIgnoreCase)
                                                    && (change.Applied is null || change.Default is null || change.AnyIsDefault),
            JobOperationKind.RemoveRegistryKey => change.KeyToRemove is { } top && RegistryPath.AreEqual(top, key),
            _ => false,
        });
    }

    /// <summary>
    /// Whether the elevated helper may put back this registry item of a run (a Restore of a job): its cleaner id names a catalog tweak, and the item
    /// puts back exactly one of that tweak's HKLM changes – the change's key and value name with a value before that is the change's applied or
    /// standard data (none only where the change knows an absent value), or the change's key to remove holding nothing but that change's value on
    /// the way down to it. Everything else is refused, whatever the journal says (a forged item would write any value there as administrator).
    /// </summary>
    public static bool AllowsElevatedRestore(string cleanerId, RegistryItemData data)
    {
        if (FromCleanerId(cleanerId) is not { } tweak)
        {
            return false;
        }

        try
        {
            return tweak.Changes.OfType<RegistryChange>().Where(IsMachineChange)
                .Any(change => data.KeyBefore is { } snapshot ? RestoresKey(change, data, snapshot) : RestoresValue(change, data));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Tests: a catalog of their own (null: the compiled one) – the helper in the same process follows it too.</summary>
    internal static void UseForTests(IReadOnlyList<TweakDefinition>? catalog) => _forTests = catalog;

    private static IEnumerable<RegistryChange> MachineChanges() => All.SelectMany(tweak => tweak.Changes).OfType<RegistryChange>().Where(IsMachineChange);

    private static bool IsMachineChange(RegistryChange change) => RegistryPath.Hive(change.Place) == "HKLM";

    /// <summary>A value back: the change's key and name, the data before one the catalog knows for it (or none where an absent value is allowed).</summary>
    private static bool RestoresValue(RegistryChange change, RegistryItemData data)
    {
        if (!RegistryPath.AreEqual(change.Place, data.Key) || !data.ValueName.Equals(change.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return data.Before is { } before
            ? IsCatalogData(change, before)
            : change.Applied is null || change.Default is null || change.AbsentIsDefault || change.AnyIsDefault;
    }

    /// <summary>A key back: exactly the change's key to remove, every key of it on the way down to the change's key, no value but the change's own.</summary>
    private static bool RestoresKey(RegistryChange change, RegistryItemData data, RegistryKeySnapshot snapshot)
    {
        if (change.KeyToRemove is not { } top || !RegistryPath.AreEqual(top, data.Key) || !RegistryPath.AreEqual(top, snapshot.Key))
        {
            return false;
        }

        var keys = KeysOf(snapshot).ToList();
        if (keys.Any(key => !RegistryPath.IsAtOrInside(change.Place, key.Key)))
        {
            return false;
        }

        var values = keys.SelectMany(key => key.Values.Select(value => (key.Key, Value: value))).ToList();
        return values.Count == 0
               || values is [var only] && RegistryPath.AreEqual(only.Key, change.Place) && IsCatalogData(change, only.Value);
    }

    private static bool IsCatalogData(RegistryChange change, RegistryValue value) =>
        value.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase)
        && (RegistrySnapshots.SameData(value, change.Applied) || RegistrySnapshots.SameData(value, change.Default)
            || change.AlsoDefault.Concat(change.AlsoApplied).Any(known => RegistrySnapshots.SameData(value, known)));

    private static IEnumerable<RegistryKeySnapshot> KeysOf(RegistryKeySnapshot snapshot) => [snapshot, .. snapshot.SubKeys.SelectMany(KeysOf)];

    // ---- Helpers of the data files ------------------------------------------------------------------------------------

    private static TweakCondition From(Version version) => new() { MinVersion = version };

    private static TweakCondition Before(Version version) => new() { BeforeVersion = version };

    private static TweakCondition KeyExists(string key, string reason = "") => new() { RegistryKey = key, Reason = reason };

    /// <summary>A DWORD: applied, the standard (null: absent), whether an absent value is the standard too, another standard value.</summary>
    private static RegistryChange DWord(string key, string name, int applied, int? standard, bool absentIsStandard = false, int? alsoStandard = null,
        TweakCondition? when = null) => new()
    {
        Place = key,
        Name = name,
        Applied = RegistryValue.DWord(name, applied),
        Default = standard is { } value ? RegistryValue.DWord(name, value) : null,
        AbsentIsDefault = absentIsStandard,
        AlsoDefault = alsoStandard is { } also ? [RegistryValue.DWord(name, also)] : [],
        When = when,
    };

    /// <summary>A text value (REG_SZ) with its standard; an absent value counts as the standard.</summary>
    private static RegistryChange Text(string key, string name, string applied, string standard) => new()
    {
        Place = key,
        Name = name,
        Applied = RegistryValue.String(name, applied),
        Default = RegistryValue.String(name, standard),
        AbsentIsDefault = true,
    };

    /// <summary>A key the tweak makes, holding one value; "Standard" removes <paramref name="top"/> again.</summary>
    private static RegistryChange KeyWith(string key, RegistryValue applied, string top, TweakCondition? when = null) => new()
    {
        Place = key,
        Name = applied.Name,
        Applied = applied,
        KeyToRemove = top,
        When = when,
    };

    /// <summary>A defaults key whose standard is "not set" (and the other given values).</summary>
    private static PreferenceChange Preference(string domain, string key, PreferenceValue applied, params PreferenceValue[] alsoStandard) => new()
    {
        Place = domain,
        Name = key,
        Applied = applied,
        AlsoDefault = alsoStandard,
    };

    /// <summary>A defaults bool whose standard is "not set" or the opposite value.</summary>
    private static PreferenceChange Flag(string domain, string key, bool applied) =>
        Preference(domain, key, PreferenceValue.Bool(applied), PreferenceValue.Bool(!applied));
}
