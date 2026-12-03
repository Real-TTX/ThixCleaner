using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The state of tweaks and what a run would do: each change is read from the machine and compared with the catalog. The precedence of the
/// states: Nicht verfügbar (system, version, a class or folder that is missing) → Von der Organisation verwaltet (a policy or profile sets it) →
/// Unbekannt (a value of its own or one that cannot be read) → Geändert / Standard / Teilweise.
/// </summary>
public static partial class TweakService
{
    /// <summary>What one change does in a run: write a value, remove a value, remove the key it made; set or delete a defaults key.</summary>
    private enum TargetAction
    {
        SetValue,
        RemoveValue,
        RemoveKey,
        WritePreference,
        DeletePreference,
    }

    /// <summary>One change still to do: the action with its value or key, the texts of the confirmation, rights and the size for the backup.</summary>
    private sealed record Target(TweakDefinition Tweak, TweakChangeState State, TargetAction Action, string Before, string After, bool NeedsAdmin, long Bytes)
    {
        public RegistryValue? Value { get; init; }

        public string? Key { get; init; }

        public PreferenceValue? Preference { get; init; }
    }

    /// <summary>What one reading of the tweaks shares: the version of the system, the domains of <c>defaults</c> read so far, the notes.</summary>
    private sealed class Reader(Version? version)
    {
        public Version? Version => version;

        public Dictionary<string, IReadOnlyDictionary<string, PreferenceValue?>?> Domains { get; } = new(StringComparer.Ordinal);

        public List<string> Notes { get; } = [];
    }

    private static async Task<TweakList> ReadAsync(IReadOnlyList<TweakDefinition> tweaks, CancellationToken cancellationToken)
    {
        var version = await SystemVersionAsync(cancellationToken).ConfigureAwait(false);
        var reader = new Reader(version);
        if (version is null)
        {
            reader.Notes.Add(Machine.IsWindows
                ? "Die Windows-Version ließ sich nicht lesen – ohne sie ändert ThixCleaner keine Tweaks."
                : "Die macOS-Version ließ sich nicht lesen (sw_vers) – ohne sie ändert ThixCleaner keine Tweaks.");
        }

        var entries = new List<TweakEntry>();
        foreach (var tweak in tweaks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(await EntryAsync(tweak, reader, cancellationToken).ConfigureAwait(false));
        }

        if (reader.Domains.Values.Any(domain => domain is null))
        {
            reader.Notes.Add("Das Programm „defaults“ ließ sich nicht fragen – die Einstellungen von macOS sind unbekannt.");
        }

        return new TweakList(entries, reader.Notes, version, entries.Count(entry => entry.State == TweakState.NotAvailable));
    }

    private static async Task<TweakEntry> EntryAsync(TweakDefinition tweak, Reader reader, CancellationToken cancellationToken)
    {
        if (UnavailableReason(tweak, reader.Version) is { } reason)
        {
            return new TweakEntry { Tweak = tweak, State = TweakState.NotAvailable, Reason = reason };
        }

        var applicable = tweak.Changes.Where(change => change.When is null || Holds(change.When, reader.Version)).ToList();
        if (applicable.Count == 0)
        {
            return new TweakEntry { Tweak = tweak, State = TweakState.NotAvailable, Reason = "Gibt es auf diesem System nicht." };
        }

        var states = new List<TweakChangeState>();
        foreach (var change in applicable)
        {
            states.Add(change is PreferenceChange preference
                ? await EvaluatePreferenceAsync(preference, reader, cancellationToken).ConfigureAwait(false)
                : EvaluateRegistry(change));
        }

        var untested = tweak.VerifiedThrough is { } verified && reader.Version!.Major > verified.Major;
        var untestedNote = untested ? $"Für {VersionName(reader.Version!, tweak.Platform)} nicht geprüft." : "";
        var managed = Machine.IsWindows
            ? ManagedByPolicy(tweak)
            : await ManagedByProfileAsync(applicable.OfType<PreferenceChange>(), cancellationToken).ConfigureAwait(false);
        if (managed is not null)
        {
            return new TweakEntry { Tweak = tweak, State = TweakState.Managed, Changes = states, Reason = managed, Untested = untested };
        }

        var unknown = states.FirstOrDefault(state => state.Side is ChangeSide.Other or ChangeSide.Unreadable);
        var considered = states.Where(state => state.Side != ChangeSide.Both).ToList();
        var applied = considered.Count(state => state.Side == ChangeSide.Applied);
        var state = unknown is not null ? TweakState.Unknown
            : considered.Count == 0 || considered.All(change => change.Side == ChangeSide.Default) ? TweakState.Default
            : applied == considered.Count ? TweakState.Applied
            : TweakState.Partial;
        var why = unknown switch
        {
            { Side: ChangeSide.Unreadable } => UnreadableReason(unknown),
            { } other => $"Eigener Wert bei „{NameOf(other.Change)}“: {other.Now}",
            _ when state == TweakState.Partial => $"{Number(applied)} von {Number(considered.Count)} Änderungen angewendet.",
            _ => "",
        };
        var readable = states.All(change => change.Side != ChangeSide.Unreadable);
        return new TweakEntry
        {
            Tweak = tweak,
            State = state,
            Changes = states,
            Reason = string.Join(" ", new[] { why, untestedNote }.Where(part => part.Length > 0)),
            Untested = untested,
            CanApply = readable && states.Any(change => change.Side is not (ChangeSide.Applied or ChangeSide.Both)),
            CanReset = readable && states.Any(change => change.Side is not (ChangeSide.Default or ChangeSide.Both)),
        };
    }

    /// <summary>Why the tweak is not available here (null: it is).</summary>
    private static string? UnavailableReason(TweakDefinition tweak, Version? version)
    {
        if (tweak.Platform != Machine.Platform)
        {
            return tweak.Platform == OsPlatform.Windows ? "Gibt es nur unter Windows." : "Gibt es nur unter macOS.";
        }

        if (version is null)
        {
            return Machine.IsWindows ? "Die Windows-Version ließ sich nicht lesen." : "Die macOS-Version ließ sich nicht lesen.";
        }

        if (tweak.MinVersion is { } minimum && version < minimum)
        {
            return $"Gibt es erst ab {VersionName(minimum, tweak.Platform)}.";
        }

        if (tweak.BeforeVersion is { } before && version >= before)
        {
            return $"Gibt es ab {VersionName(before, tweak.Platform)} so nicht mehr.";
        }

        if (tweak.Requires is { } requires && !Holds(requires, version))
        {
            return requires.Reason.Length > 0 ? requires.Reason : "Gibt es auf diesem System nicht.";
        }

        return null;
    }

    /// <summary>Whether the condition holds on the machine (every part that is given).</summary>
    private static bool Holds(TweakCondition condition, Version? version)
    {
        if (condition.MinVersion is { } minimum && (version is null || version < minimum))
        {
            return false;
        }

        if (condition.BeforeVersion is { } before && (version is null || version >= before))
        {
            return false;
        }

        if (condition.RegistryKey.Length > 0 && !(Machine.IsWindows && KeyExists(condition.RegistryKey)))
        {
            return false;
        }

        return condition.HomeFolder.Length == 0 || HomeFolderOf(condition.HomeFolder) is not null;
    }

    private static bool KeyExists(string key)
    {
        try
        {
            return Machine.Registry.KeyExists(key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// The full path of a folder below the person's home ("Pictures" → /Users/anna/Pictures) – only when it is a real folder (no link) that still
    /// lies in the home folder with every link resolved; null otherwise.
    /// </summary>
    internal static string? HomeFolderOf(string relative)
    {
        if (Machine.Paths[KnownFolder.Home] is not { } home)
        {
            return null;
        }

        var path = MachinePath.Combine(home, [.. relative.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
        try
        {
            if (Machine.Files.Info(path) is not { IsFolder: true })
            {
                return null;
            }

            var final = Machine.Files.FinalPath(path);
            var finalHome = Machine.Files.FinalPath(home) ?? home;
            return final is not null && MachinePath.IsInside(final, finalHome) ? path : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The changes of the entries that are not at the side yet, and the tweaks left out with their reason.</summary>
    private static (List<Target> Targets, List<TweakSkip> Skipped) TargetsOf(IReadOnlyList<TweakEntry> entries, TweakSide side)
    {
        var targets = new List<Target>();
        var skipped = new List<TweakSkip>();
        foreach (var entry in entries)
        {
            if (entry.State is TweakState.NotAvailable or TweakState.Managed)
            {
                skipped.Add(new TweakSkip(entry.Tweak, entry.State == TweakState.Managed ? entry.Reason : $"Nicht verfügbar: {entry.Reason}"));
                continue;
            }

            if (entry.Changes.FirstOrDefault(change => change.Side == ChangeSide.Unreadable) is { } unreadable)
            {
                skipped.Add(new TweakSkip(entry.Tweak, UnreadableReason(unreadable)));
                continue;
            }

            var own = entry.Changes.Select(change => TargetOf(entry.Tweak, change, side)).OfType<Target>().ToList();
            if (own.Count == 0)
            {
                skipped.Add(new TweakSkip(entry.Tweak, side == TweakSide.Applied ? "Schon so eingestellt." : "Steht schon auf Standard."));
                continue;
            }

            targets.AddRange(own);
        }

        return (targets, skipped);
    }

    private static Target? TargetOf(TweakDefinition tweak, TweakChangeState state, TweakSide side)
    {
        var reached = side == TweakSide.Applied ? state.Side is ChangeSide.Applied or ChangeSide.Both : state.Side is ChangeSide.Default or ChangeSide.Both;
        if (reached || state.Side == ChangeSide.Unreadable)
        {
            return null;
        }

        return state.Change is PreferenceChange preference ? PreferenceTarget(tweak, state, preference, side) : RegistryTarget(tweak, state, side);
    }

    /// <summary>The way a run went for a tweak (from what its items wrote compared with the catalog; the first item that tells it).</summary>
    private static TweakSide SideOf(TweakDefinition tweak, IReadOnlyList<RunItem> items)
    {
        foreach (var item in items)
        {
            TweakSide? side = RunSession.DataOf(item) is { } registry ? RegistrySideOf(tweak, registry)
                : PreferenceDataOf(item) is { } preference ? PreferenceSideOf(tweak, preference)
                : null;
            if (side is { } known)
            {
                return known;
            }
        }

        return TweakSide.Applied;
    }

    /// <summary>Why a value is never changed: its own problem (another type, no number) or that it cannot be read.</summary>
    private static string UnreadableReason(TweakChangeState state) =>
        state.Problem.Length > 0 ? state.Problem : $"„{NameOf(state.Change)}“ lässt sich nicht lesen – ThixCleaner ändert diesen Wert nicht.";

    /// <summary>The value's name as the person sees it ("(Standard)" for the default value of a key).</summary>
    private static string NameOf(TweakChange change) => change.Name.Length == 0 ? "(Standard)" : change.Name;

    private static string Number(int count) => Infrastructure.GermanText.Count(count);
}
