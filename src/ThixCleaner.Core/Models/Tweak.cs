using System.Text.Json.Serialization;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Models;

/// <summary>The area a tweak belongs to (the page groups by it; the German words are <see cref="Business.TweakCatalog.CategoryName"/>).</summary>
public enum TweakCategory
{
    // ---- Windows ----
    Privacy,
    Start,
    Tips,
    Explorer,
    ContextMenu,
    Taskbar,
    Performance,
    Input,

    // ---- macOS ----
    Finder,
    Dock,
    Screenshots,
    System,
}

/// <summary>When a change shows: at once, after a restart of the Explorer, Finder, Dock or menu bar, after signing out or a restart.</summary>
public enum TweakEffect
{
    Immediately,
    ExplorerRestart,
    FinderRestart,
    DockRestart,
    MenuBarRestart,
    SignOut,
    Restart,
}

/// <summary>
/// The state of a tweak on this machine: Standard | Geändert | Teilweise | Von der Organisation verwaltet | Nicht verfügbar | Unbekannt (a value
/// that is neither the tweak's nor Windows' / macOS' own, or one that cannot be read or has another type).
/// </summary>
public enum TweakState
{
    Default,
    Applied,
    Partial,
    Managed,
    NotAvailable,
    Unknown,
}

/// <summary>Which way a run sets tweaks: applied, or back to the system's standard ("Auf Standard zurücksetzen").</summary>
public enum TweakSide
{
    Applied,
    Default,
}

/// <summary>Where one change of a tweak is now.</summary>
public enum ChangeSide
{
    Applied,
    Default,

    /// <summary>Both at once (a value whose standard is "any value", and which the tweak only removes).</summary>
    Both,

    /// <summary>A value of its own (neither the tweak's nor the system's).</summary>
    Other,

    /// <summary>
    /// The value is there but cannot be read, or is of a type a tweak never touches (a REG_BINARY where the catalog knows a DWORD, a number of flags
    /// that is no number, an array of macOS): it is never changed (<see cref="TweakChangeState.Problem"/> says why).
    /// </summary>
    Unreadable,
}

/// <summary>What must hold on the machine for a tweak or one of its changes (all given parts must hold).</summary>
public sealed record TweakCondition
{
    /// <summary>The system version from (Windows: 10.0.&lt;build&gt;.&lt;revision&gt;, macOS: 14.0).</summary>
    public Version? MinVersion { get; init; }

    /// <summary>The first system version that no longer has it (exclusive).</summary>
    public Version? BeforeVersion { get; init; }

    /// <summary>A registry key that must exist (Windows: a class Windows registers, a key a change may only write into, never create).</summary>
    public string RegistryKey { get; init; } = "";

    /// <summary>A folder below the person's home that must exist (macOS: "Library/Mobile Documents/com~apple~CloudDocs").</summary>
    public string HomeFolder { get; init; } = "";

    /// <summary>Why the tweak is not available when the condition does not hold (German).</summary>
    public string Reason { get; init; } = "";
}

/// <summary>One change a tweak makes: a registry value or key (Windows) or a <c>defaults</c> key (macOS).</summary>
[JsonDerivedType(typeof(RegistryChange), "registry")]
[JsonDerivedType(typeof(RegistryBitChange), "registryBit")]
[JsonDerivedType(typeof(PreferenceChange), "preference")]
public abstract record TweakChange
{
    /// <summary>The registry key ("HKCU\Software\…") or the defaults domain ("com.apple.finder", "NSGlobalDomain").</summary>
    public required string Place { get; init; }

    /// <summary>The value name ("" is the default value of a key) or the defaults key.</summary>
    public string Name { get; init; } = "";

    /// <summary>The change only applies when this holds (a version, a key that exists); else it is left out.</summary>
    public TweakCondition? When { get; init; }
}

/// <summary>
/// A registry value. <see cref="Applied"/> and <see cref="Default"/> are the data (null: the value is absent); <see cref="AlsoDefault"/> are other
/// data Windows treats as standard (LaunchTo = 2, TaskbarAl = 1), <see cref="AlsoApplied"/> other data that mean the same as the applied state
/// (never written). An absent value counts as standard when <see cref="Default"/> is null or <see cref="AbsentIsDefault"/>. A value of a kind none
/// of these data has (a REG_BINARY where the catalog knows a DWORD) is never changed. A key-shaped change (<see cref="KeyToRemove"/>: the classic
/// context menu, the Gallery) is standard while that key is missing, and "Standard" removes that key.
/// </summary>
public sealed record RegistryChange : TweakChange
{
    public RegistryValue? Applied { get; init; }

    public RegistryValue? Default { get; init; }

    public IReadOnlyList<RegistryValue> AlsoDefault { get; init; } = [];

    /// <summary>
    /// Other data that count as applied too, never written (Microsoft's documented "Never" of the feedback frequency keeps PeriodInNanoSeconds = 0,
    /// the Settings app removes it).
    /// </summary>
    public IReadOnlyList<RegistryValue> AlsoApplied { get; init; } = [];

    public bool AbsentIsDefault { get; init; }

    /// <summary>
    /// Any value counts as standard: "Standard" leaves it alone (a value the tweak only removes; no vetted tweak has one since the feedback's period
    /// follows Microsoft's table – the helper's allow-list and the tests still know it).
    /// </summary>
    public bool AnyIsDefault { get; init; }

    /// <summary>The key "Standard" removes (the top key the tweak makes); null for a plain value.</summary>
    public string? KeyToRemove { get; init; }
}

/// <summary>
/// One bit of a number kept in a registry value (the flags of the sticky keys as decimal text): the tweak sets or clears exactly that bit and keeps
/// every other one. An absent value counts as <see cref="DefaultNumber"/>.
/// </summary>
public sealed record RegistryBitChange : TweakChange
{
    public long Mask { get; init; }

    /// <summary>The applied state has the bit set (false: cleared).</summary>
    public bool AppliedHasBit { get; init; }

    /// <summary>The number Windows has without a value ("510").</summary>
    public long DefaultNumber { get; init; }
}

/// <summary>
/// A key of the macOS preferences (<c>defaults</c>): <see cref="TweakChange.Place"/> is the domain, <see cref="TweakChange.Name"/> the key.
/// <see cref="Applied"/> / <see cref="Default"/> null is "not set" (the standard of almost every key). <see cref="AppliedHomeFolder"/>: the applied
/// value is the full path of a folder of the person (the screenshots' folder) – it must exist and lie in the home folder.
/// </summary>
public sealed record PreferenceChange : TweakChange
{
    public PreferenceValue? Applied { get; init; }

    public PreferenceValue? Default { get; init; }

    public IReadOnlyList<PreferenceValue> AlsoDefault { get; init; } = [];

    /// <summary>The applied value is the path of this folder below the home folder ("Pictures").</summary>
    public string AppliedHomeFolder { get; init; } = "";

    /// <summary>The path of this folder below the home folder counts as standard too ("Desktop": what the Screenshot app writes for macOS' own place).</summary>
    public string DefaultHomeFolder { get; init; } = "";
}

/// <summary>
/// A policy that decides a tweak for the organisation (read only, never written): on Windows a value in a Policies / PolicyManager key (any value
/// there means managed), on macOS a key of a domain in the managed preferences.
/// </summary>
public sealed record TweakPolicy(string Place, string Name);

/// <summary>
/// A tweak: a named setting of the system made of one or more changes, catalogued in <see cref="Business.TweakCatalog"/>. Applying it or setting it
/// back to the standard is a run of kind <see cref="RunKind.Tweak"/> with one item per change – journaled and revertible like everything else.
/// </summary>
public sealed record TweakDefinition
{
    public const string CleanerPrefix = "tweak.";

    /// <summary>Stable, never renamed ("win.explorer.file-extensions", "mac.finder.show-path-bar").</summary>
    public required string Id { get; init; }

    public TweakCategory Category { get; init; }

    public required string Name { get; init; }

    public required string Description { get; init; }

    public OsPlatform Platform { get; init; }

    public IReadOnlyList<TweakChange> Changes { get; init; } = [];

    public TweakEffect Effect { get; init; }

    public bool Recommended { get; init; }

    public Risk Risk { get; init; }

    /// <summary>The first system version that has it (null: every version ThixCleaner runs on).</summary>
    public Version? MinVersion { get; init; }

    /// <summary>The first system version that no longer has it (exclusive; null: none).</summary>
    public Version? BeforeVersion { get; init; }

    /// <summary>macOS: the newest major version the key was checked for; a newer one shows "nicht geprüft" and is never recommended.</summary>
    public Version? VerifiedThrough { get; init; }

    /// <summary>What else must hold (a class Windows registers, iCloud Drive).</summary>
    public TweakCondition? Requires { get; init; }

    public IReadOnlyList<TweakPolicy> Policies { get; init; } = [];

    /// <summary>What the person should know before (German; side effects, where Windows / macOS has its own switch).</summary>
    public string Note { get; init; } = "";

    /// <summary>The key is stored, but whether the system honours it on every version is not proven ("Wirkung nicht garantiert").</summary>
    public bool EffectUncertain { get; init; }

    /// <summary>A change below HKLM: Windows asks once for administrator rights.</summary>
    [JsonIgnore]
    public bool RequiresAdmin => Changes.Any(change => change is RegistryChange or RegistryBitChange && RegistryPath.Hive(change.Place) == "HKLM");

    /// <summary>"tweak.&lt;id&gt;": the cleaner id of its items in a run.</summary>
    [JsonIgnore]
    public string CleanerId => CleanerPrefix + Id;
}

/// <summary>One change of a tweak as it is now: its side, the value now as text, the value itself.</summary>
public sealed record TweakChangeState(TweakChange Change, ChangeSide Side, string Now, RegistryValue? Registry, PreferenceValue? Preference)
{
    /// <summary>
    /// Why a value is never changed (<see cref="ChangeSide.Unreadable"/>; German): "„HideFileExt“ hat einen anderen Typ (REG_BINARY) – ThixCleaner
    /// ändert diesen Wert nicht." Empty: it cannot be read.
    /// </summary>
    public string Problem { get; init; } = "";

    /// <summary>The value to write for "Anwenden" (null: none, or the value goes) – resolved on this machine.</summary>
    public string AppliedText { get; init; } = "";

    /// <summary>The value of the standard as text.</summary>
    public string DefaultText { get; init; } = "";
}

/// <summary>A tweak on this machine: its state with the reason, the state of each change, and whether it can be applied or set back.</summary>
public sealed record TweakEntry
{
    public required TweakDefinition Tweak { get; init; }

    public TweakState State { get; init; }

    public IReadOnlyList<TweakChangeState> Changes { get; init; } = [];

    /// <summary>Why (German): the policy that manages it, why it is not available, the value of its own.</summary>
    public string Reason { get; init; } = "";

    /// <summary>The system is newer than the version the tweak was checked on (macOS): it is shown, never recommended.</summary>
    public bool Untested { get; init; }

    public bool CanApply { get; init; }

    public bool CanReset { get; init; }

    [JsonIgnore]
    public string Id => Tweak.Id;

    /// <summary>Recommended – and checked on this version of the system.</summary>
    [JsonIgnore]
    public bool IsRecommended => Tweak.Recommended && !Untested;

    /// <summary>"Geändert": applied, in part or with a value of its own.</summary>
    [JsonIgnore]
    public bool IsChanged => State is TweakState.Applied or TweakState.Partial or TweakState.Unknown;
}

/// <summary>Every tweak of the machine with its state; <see cref="NotAvailable"/> counts those this system does not have (the page hides them).</summary>
public sealed record TweakList(IReadOnlyList<TweakEntry> Entries, IReadOnlyList<string> Notes, Version? SystemVersion, int NotAvailable)
{
    /// <summary>The entries the page shows (not the ones this system does not have).</summary>
    public IReadOnlyList<TweakEntry> Available => [.. Entries.Where(entry => entry.State != TweakState.NotAvailable)];
}

/// <summary>The filter of the page: Alle | Geändert | Standard | Empfohlen (recommended and not applied yet).</summary>
public enum TweakFilter
{
    All,
    Changed,
    Default,
    Recommended,
}

/// <summary>The order of the page: by area, by name, by state.</summary>
public enum TweakSort
{
    Category,
    Name,
    State,
}

/// <summary>What the page shows of a <see cref="TweakList"/>: search, filter, area and order.</summary>
public sealed record TweakQuery
{
    public string Search { get; init; } = "";

    public TweakFilter Filter { get; init; }

    public TweakCategory? Category { get; init; }

    public TweakSort Sort { get; init; }
}

/// <summary>One change a run will make, for the confirmation: "HKCU\…\Advanced › HideFileExt: 1 → 0".</summary>
public sealed record TweakStep(TweakDefinition Tweak, TweakChange Change, string Before, string After, bool NeedsAdmin)
{
    /// <summary>"HKCU\…\Explorer\Advanced", "com.apple.finder".</summary>
    public string Place => Change.Place;

    /// <summary>The value name ("(Standard)" for the default value of a key) or the defaults key.</summary>
    public string Name => Change is PreferenceChange || Change.Name.Length > 0 ? Change.Name : T("(Standard)", "(Default)");
}

/// <summary>A tweak a run leaves out, with the reason (managed, not available, a value that cannot be read, already so).</summary>
public sealed record TweakSkip(TweakDefinition Tweak, string Reason);

/// <summary>
/// What applying or setting back tweaks will do (the confirmation): the exact changes, the tweaks left out with their reason, the effects (restarts),
/// the backup's pre-check and whether Windows will ask for administrator rights.
/// </summary>
public sealed record TweakPlan
{
    public TweakSide Side { get; init; }

    public IReadOnlyList<string> TweakIds { get; init; } = [];

    public IReadOnlyList<TweakStep> Steps { get; init; } = [];

    public IReadOnlyList<TweakSkip> Skipped { get; init; } = [];

    public IReadOnlySet<TweakEffect> Effects { get; init; } = new HashSet<TweakEffect>();

    public required BackupPlan Backup { get; init; }

    public bool NeedsAdmin { get; init; }

    /// <summary>The tweaks that will change (each once, in the order of the steps).</summary>
    [JsonIgnore]
    public IReadOnlyList<TweakDefinition> Tweaks => [.. Steps.Select(step => step.Tweak).DistinctBy(tweak => tweak.Id)];

    /// <summary>Nothing of it can be reverted from Verlauf (BackupMode None): the other way ("Auf Standard zurücksetzen" / "Anwenden") stays possible.</summary>
    [JsonIgnore]
    public bool IsFinal => Backup.IsFinal;
}

/// <summary>What a run of tweaks did: the run, its items, the restarts still to do (only on the person's click) and the way it set them.</summary>
public sealed record TweakResult(CleanRun Run, IReadOnlyList<RunItem> Items, IReadOnlyList<TweakEffect> PendingEffects, TweakSide Side = TweakSide.Applied)
{
    public bool Succeeded => Items.Count > 0 && Items.All(item => item.Outcome == RunItemOutcome.Removed);

    /// <summary>The reason of the first item that did not work ("" when every one did).</summary>
    public string Problem => Items.FirstOrDefault(item => item.Outcome != RunItemOutcome.Removed)?.Message ?? "";
}

/// <summary>A run that changed a tweak (its tab "Verlauf"): the run, the way it went, how it ended for this tweak, a German line.</summary>
public sealed record TweakHistoryEntry(CleanRun Run, TweakSide Side, RunItemOutcome Outcome, string Message);

/// <summary>Another device of the same system applied tweaks that are missing here: "Übernehmen…" plans them from this machine's own catalog.</summary>
public sealed record TweakOffer(Guid SetId, string DeviceName, DateTimeOffset UpdatedAt, IReadOnlyList<string> TweakIds, int UnknownHere);

/// <summary>
/// The tweaks one device has applied (synced, collection "tweaks"): the ids only – never a key, a value or a path. Another device of the same
/// system may offer them ("Übernehmen…"); nothing is ever applied by the sync.
/// </summary>
public sealed record TweakSet : CleanerEntity
{
    public string DeviceName { get; init; } = "";

    public OsPlatform Platform { get; init; }

    public List<string> Applied { get; init; } = [];

    public override string SortName() => DeviceName;
}

/// <summary>The data of a macOS preference item (<see cref="RunItem.Data"/>): domain and key, the value before and after (null: not set), the tweak's name.</summary>
public sealed record PreferenceItemData
{
    public string Domain { get; init; } = "";

    public string Key { get; init; } = "";

    public PreferenceValue? Before { get; init; }

    public PreferenceValue? After { get; init; }

    /// <summary>What the person knows the change by (the tweak's name).</summary>
    public string Name { get; init; } = "";
}
