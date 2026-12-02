using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The catalog of tweaks (docs/DESIGN.md › Tweaks): data only – the Windows tweaks (TweakCatalog.Windows.cs) and the macOS tweaks
/// (TweakCatalog.Mac.cs), each with its exact changes, the system's standard, the version it needs, the policies that manage it. Ids are stable.
///
/// The edge of the catalog is <see cref="SafetyGuard"/>, which stays as it is: no tweak writes a Policies key, HKLM\SYSTEM, Winlogon, HKU or HKCR,
/// and none lowers the security of the system (Gatekeeper, quarantine, SIP, Defender, UAC, updates). The catalog is also the elevated helper's
/// allow-list: <see cref="IsElevatedPlace"/> and <see cref="AllowsElevated"/> come from the compiled catalog, never from a job.
/// </summary>
public static partial class TweakCatalog
{
    public const string CleanerPrefix = TweakDefinition.CleanerPrefix;

    private static readonly Lazy<IReadOnlyList<TweakDefinition>> Catalog = new(() => [.. WindowsTweaks(), .. MacTweaks()]);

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
        TweakCategory.Privacy => "Datenschutz",
        TweakCategory.Start => "Startmenü",
        TweakCategory.Tips => "Tipps & Werbung",
        TweakCategory.Explorer => "Explorer",
        TweakCategory.ContextMenu => "Kontextmenü",
        TweakCategory.Taskbar => "Taskleiste",
        TweakCategory.Performance => "Leistung",
        TweakCategory.Input => "Eingabe",
        TweakCategory.Finder => "Finder",
        TweakCategory.Dock => "Dock",
        TweakCategory.Screenshots => "Bildschirmfotos",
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

    /// <summary>Tests: a catalog of their own (null: the compiled one) – the helper in the same process follows it too.</summary>
    internal static void UseForTests(IReadOnlyList<TweakDefinition>? catalog) => _forTests = catalog;

    private static IEnumerable<RegistryChange> MachineChanges() => All.SelectMany(tweak => tweak.Changes).OfType<RegistryChange>().Where(IsMachineChange);

    private static bool IsMachineChange(RegistryChange change) => RegistryPath.Hive(change.Place) == "HKLM";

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
