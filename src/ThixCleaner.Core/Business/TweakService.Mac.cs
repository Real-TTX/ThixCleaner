using System.Runtime.CompilerServices;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The macOS part of <see cref="TweakService"/>: the person's preferences through <c>defaults</c> (<see cref="MacDefaults"/>). Each change reads the
/// key right before (type and value, or "not set"), writes or deletes it, reads it back, and records an item of kind
/// <see cref="RunItemKind.Preference"/> with both values in the journal – the same precedent as the login items: the data is in journal.json and
/// the protocol, no plist file is copied (cfprefsd makes restoring plist files unreliable). The way back (<see cref="RevertPreference"/>,
/// registered when the module loads) writes the value before in its exact type – only while the key is still what the run left.
/// </summary>
public static partial class TweakService
{
    /// <summary>
    /// The way back of a macOS preference item, the guard of DisableTweaks and the follow-up of every revert of a run of tweaks (this device's tweak
    /// set) – registered once, when the module loads: a revert from Verlauf or the tray needs them too.
    /// </summary>
#pragma warning disable CA2255 // the feature's way back must be known before any page of it was opened
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RegisterWayBack()
    {
        RevertService.RegisterHandler(RunItemKind.Preference, RevertPreference);
        RevertService.RegisterGuard(RunKind.Tweak, RevertRefusal);
        RunRevert.RegisterFollowUp(RunKind.Tweak, RememberThisDeviceAsync);
    }

    private static async Task<TweakChangeState> EvaluatePreferenceAsync(PreferenceChange change, Reader reader, CancellationToken cancellationToken)
    {
        if (!Machine.IsMacOS || !MacDefaults.IsValidDomain(change.Place) || !MacDefaults.IsValidKey(change.Name))
        {
            return new TweakChangeState(change, ChangeSide.Unreadable, T("unbekannt", "unknown"), null, null);
        }

        if (!reader.Domains.TryGetValue(change.Place, out var values))
        {
            values = await MacDefaults.ExportAsync(change.Place, cancellationToken).ConfigureAwait(false);
            reader.Domains[change.Place] = values;
        }

        if (values is null)
        {
            return new TweakChangeState(change, ChangeSide.Unreadable, T("unbekannt", "unknown"), null, null);
        }

        var present = values.TryGetValue(change.Name, out var now);
        if (present && now is null)
        {
            // an array, a date, data …: never changed by a tweak
            return new TweakChangeState(change, ChangeSide.Unreadable, T("anderer Typ", "another type"), null, null)
            {
                Problem = F("„{0}“ hat einen anderen Typ – ThixCleaner ändert diesen Wert nicht.", "“{0}” has another type – ThixCleaner does not change this value.", change.Name),
            };
        }

        var appliedValue = AppliedValueOf(change);
        var applied = appliedValue is not null
            ? PreferenceValue.SameMeaning(now, appliedValue) || IsHomeFolder(now, change.AppliedHomeFolder)
            : change.AppliedHomeFolder.Length == 0 && !present;
        var standard = !present
            ? change.Default is null
            : PreferenceValue.SameMeaning(now, change.Default) || change.AlsoDefault.Any(value => PreferenceValue.SameMeaning(now, value))
              || IsHomeFolder(now, change.DefaultHomeFolder);
        var standardFolder = change.DefaultHomeFolder.Length > 0 ? HomePathOf(change.DefaultHomeFolder) : null;
        return new TweakChangeState(change, SideFrom(applied, standard), PreferenceText(now), null, now)
        {
            AppliedText = PreferenceText(appliedValue),
            DefaultText = standardFolder is null
                ? PreferenceText(change.Default)
                : F("{0} oder {1}", "{0} or {1}", PreferenceText(change.Default), PreferenceText(PreferenceValue.String(standardFolder))),
        };
    }

    /// <summary>
    /// Whether a value is the path of that folder of the person – with or without the "/" at its end, as the Screenshot app writes it ("Desktop" →
    /// "/Users/anna/Desktop/").
    /// </summary>
    private static bool IsHomeFolder(PreferenceValue? value, string relative) =>
        relative.Length > 0 && value is { Kind: PreferenceKind.String, Text: { Length: > 1 } text } && HomePathOf(relative) is { } folder
        && string.Equals(text.TrimEnd('/'), folder.TrimEnd('/'), StringComparison.Ordinal);

    /// <summary>The path of a folder below the person's home ("Desktop" → /Users/anna/Desktop), whether it exists or not (null: no home).</summary>
    private static string? HomePathOf(string relative) =>
        Machine.Paths[KnownFolder.Home] is { } home ? MachinePath.Combine(home, [.. relative.Split('/', StringSplitOptions.RemoveEmptyEntries)]) : null;

    /// <summary>The value "Anwenden" writes: the catalog's, or the full path of the person's folder (the screenshots' folder; null when it is missing).</summary>
    private static PreferenceValue? AppliedValueOf(PreferenceChange change) =>
        change.AppliedHomeFolder.Length > 0
            ? HomeFolderOf(change.AppliedHomeFolder) is { } folder ? PreferenceValue.String(folder) : null
            : change.Applied;

    private static Target? PreferenceTarget(TweakDefinition tweak, TweakChangeState state, PreferenceChange change, TweakSide side)
    {
        var bytes = (state.Preference?.ByteSize ?? 8) + change.Name.Length * 2L;
        if (side == TweakSide.Applied && change.Applied is null && change.AppliedHomeFolder.Length == 0)
        {
            // applied is "not set"
            return state.Preference is null ? null : new Target(tweak, state, TargetAction.DeletePreference, state.Now, T("nicht gesetzt", "not set"), false, bytes);
        }

        if (side == TweakSide.Applied)
        {
            // the folder of the person may be gone since it was read: then nothing is written
            return AppliedValueOf(change) is { } value
                ? new Target(tweak, state, TargetAction.WritePreference, state.Now, PreferenceText(value), false, bytes) { Preference = value }
                : null;
        }

        if (change.Default is { } standard)
        {
            return new Target(tweak, state, TargetAction.WritePreference, state.Now, PreferenceText(standard), false, bytes) { Preference = standard };
        }

        return state.Preference is null ? null : new Target(tweak, state, TargetAction.DeletePreference, state.Now, T("nicht gesetzt", "not set"), false, bytes);
    }

    /// <summary>
    /// Every key of the run: the backup is decided as for a registry value (<see cref="RunSession.DecideBackup"/>: the mode, the limit and the drive of
    /// the backup, the person's "Ohne Sicherung fortfahren", RequireBackup) – what the confirmation said is what the run does.
    /// </summary>
    private static async Task ApplyPreferencesAsync(RunSession session, IReadOnlyList<Target> targets, TweakSide side, CancellationToken cancellationToken)
    {
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (keep, skip) = session.DecideBackup(target.Bytes);
            if (skip is not null)
            {
                session.Record(NewItem(target) with { Outcome = RunItemOutcome.Skipped, Message = skip });
                continue;
            }

            var item = await ChangePreferenceAsync(session, target, side, keep, cancellationToken).ConfigureAwait(false);
            if (keep && item.Outcome != RunItemOutcome.Removed)
            {
                session.RefundBackup(target.Bytes);
            }

            session.Record(item);
        }
    }

    private static RunItem NewItem(Target target) => new()
    {
        Kind = RunItemKind.Preference,
        CleanerId = target.Tweak.CleanerId,
        Location = $"{target.State.Change.Place} › {target.State.Change.Name}",
        SyncState = SyncState.LocalOnly,
    };

    /// <summary>One key: read before, write or delete, read back – the item says what it is now.</summary>
    private static async Task<RunItem> ChangePreferenceAsync(RunSession session, Target target, TweakSide side, bool keep, CancellationToken cancellationToken)
    {
        var domain = target.State.Change.Place;
        var key = target.State.Change.Name;
        var item = NewItem(target);
        var before = await MacDefaults.ExportAsync(domain, cancellationToken).ConfigureAwait(false);
        if (before is null)
        {
            return item with
            {
                Outcome = RunItemOutcome.Failed,
                Message = T("Das Programm „defaults“ ließ sich nicht ausführen – nichts geändert.", "The program “defaults” could not be run – nothing changed."),
            };
        }

        var present = before.TryGetValue(key, out var old);
        if (present && old is null)
        {
            return item with
            {
                Outcome = RunItemOutcome.Skipped,
                Message = T("Der Wert hat einen anderen Typ – ThixCleaner ändert ihn nicht.", "The value has another type – ThixCleaner does not change it."),
            };
        }

        var written = target.Action == TargetAction.WritePreference ? target.Preference : null;
        var result = written is not null
            ? await MacDefaults.WriteAsync(domain, key, written, cancellationToken).ConfigureAwait(false)
            : await MacDefaults.DeleteAsync(domain, key, cancellationToken).ConfigureAwait(false);

        // read back (a second time when cfprefsd does not answer at once)
        var after = await MacDefaults.ExportAsync(domain, CancellationToken.None).ConfigureAwait(false)
                    ?? await MacDefaults.ExportAsync(domain, CancellationToken.None).ConfigureAwait(false);
        string Data(PreferenceValue? now) => JsonSerializer.Serialize(new PreferenceItemData
        {
            Domain = domain,
            Key = key,
            Before = old,
            After = now,
            Name = target.Tweak.Name,
        }, CleanerStore.Json);

        if (after is null)
        {
            // defaults wrote and then could not be asked: the change is recorded as written – the way back still writes nothing over a newer value
            return result.Succeeded
                ? Done(session, item, target, side, keep, Data(written), T(" (nicht bestätigt: macOS ließ sich danach nicht fragen)", " (not confirmed: macOS could not be asked afterwards)"))
                : item with { Outcome = RunItemOutcome.Failed, Message = F("Fehlgeschlagen: {0}", "Failed: {0}", result.Message) };
        }

        var nowPresent = after.TryGetValue(key, out var now);
        if (written is not null ? PreferenceValue.SameData(now, written) : !nowPresent)
        {
            return Done(session, item, target, side, keep, Data(now), "");
        }

        if (!(nowPresent && now is null) && !PreferenceValue.SameData(now, old))
        {
            // the key changed, but not to the target: it is recorded as it is now, so the way back can still put the old value back
            return Done(session, item, target, side, keep, Data(now), F(" (macOS hat einen anderen Wert gespeichert: {0})", " (macOS saved another value: {0})", PreferenceText(now)));
        }

        var problem = result.Succeeded
            ? F("macOS hat den Wert nicht übernommen (jetzt: {0}).", "macOS did not take the value (now: {0}).", PreferenceText(now))
            : F("Fehlgeschlagen: {0}", "Failed: {0}", result.Message);
        return item with { Outcome = RunItemOutcome.Failed, Message = problem, Data = Data(now) };
    }

    /// <summary>A key that changed: the item with the way it went, the backup (or none) and when it shows; <paramref name="note"/> after the verb.</summary>
    private static RunItem Done(RunSession session, RunItem item, Target target, TweakSide side, bool keep, string data, string note)
    {
        var verb = (side == TweakSide.Applied ? T("Angewendet", "Applied") : T("Auf Standard gesetzt", "Set to default")) + note;
        var backup = BackupNote(session, keep, side);
        var effect = EffectSentence(target.Tweak.Effect);
        return item with
        {
            Outcome = RunItemOutcome.Removed,
            BackedUp = keep,
            Revertible = keep,
            Message = effect.Length > 0 ? $"{verb}{backup} {effect}" : verb + backup,
            Data = data,
        };
    }

    /// <summary>
    /// Von der Organisation verwaltet: a configuration profile sets one of the keys – or managed preferences of its domain are there but cannot be
    /// read (they count as set, never as free).
    /// </summary>
    private static async Task<string?> ManagedByProfileAsync(IEnumerable<PreferenceChange> changes, CancellationToken cancellationToken)
    {
        foreach (var change in changes.Where(change => MacDefaults.IsValidDomain(change.Place) && MacDefaults.IsValidKey(change.Name)))
        {
            switch (await MacDefaults.IsManagedAsync(change.Place, change.Name, cancellationToken).ConfigureAwait(false))
            {
                case true:
                    return F("Von der Organisation verwaltet – ein Konfigurationsprofil legt „{0}“ fest.", "Managed by your organization – a configuration profile sets “{0}”.", change.Name);
                case null:
                    return T("Von der Organisation verwaltet – die verwalteten Einstellungen ließen sich nicht lesen.",
                        "Managed by your organization – the managed settings could not be read.");
            }
        }

        return null;
    }

    /// <summary>
    /// The way back of a preference item (<see cref="RevertService"/>): the key must still hold what the run left (else "seit der Änderung
    /// verändert", final); then the value before goes back in its exact type, or the key is deleted when it was not set. Only keys of the catalog.
    /// </summary>
    private static string? RevertPreference(RunItem item)
    {
        if (PreferenceDataOf(item) is not { } data)
        {
            return T("Dafür gibt es keine Sicherung.", "There is no backup of it.");
        }

        if (!Machine.IsMacOS)
        {
            return T("Einstellungen von macOS gibt es nur unter macOS.", "Settings of macOS exist only on macOS.");
        }

        var known = TweakCatalog.All.SelectMany(tweak => tweak.Changes).OfType<PreferenceChange>()
            .Any(change => change.Place == data.Domain && change.Name == data.Key);
        if (!known || !MacDefaults.IsValidDomain(data.Domain) || !MacDefaults.IsValidKey(data.Key))
        {
            return F("„{0} › {1}“ ändert ThixCleaner nicht.", "ThixCleaner does not change “{0} › {1}”.", data.Domain, data.Key);
        }

        var values = MacDefaults.ExportAsync(data.Domain).GetAwaiter().GetResult();
        if (values is null)
        {
            return T("Das Programm „defaults“ ließ sich nicht ausführen.", "The program “defaults” could not be run.");
        }

        var present = values.TryGetValue(data.Key, out var now);
        if (present && now is null || !PreferenceValue.SameData(present ? now : null, data.After))
        {
            return RevertService.ChangedSince;
        }

        var result = data.Before is { } before
            ? MacDefaults.WriteAsync(data.Domain, data.Key, before).GetAwaiter().GetResult()
            : present ? MacDefaults.DeleteAsync(data.Domain, data.Key).GetAwaiter().GetResult() : new ProcessResult(0, "", "");
        if (!result.Succeeded)
        {
            return F("Der Wert ließ sich nicht zurückschreiben: {0}", "The value could not be written back: {0}", result.Message);
        }

        var again = MacDefaults.ExportAsync(data.Domain).GetAwaiter().GetResult();
        var back = again is not null && PreferenceValue.SameData(again.GetValueOrDefault(data.Key), data.Before)
                                     && (data.Before is not null || !again.ContainsKey(data.Key));
        return back ? null : T("macOS hat den Wert davor nicht übernommen.", "macOS did not take the value before.");
    }

    private static PreferenceItemData? PreferenceDataOf(RunItem item)
    {
        if (item.Kind != RunItemKind.Preference || item.Data.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PreferenceItemData>(item.Data, CleanerStore.Json) is { Domain.Length: > 0, Key.Length: > 0 } data ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TweakSide PreferenceSideOf(TweakDefinition tweak, PreferenceItemData data)
    {
        var change = tweak.Changes.OfType<PreferenceChange>().FirstOrDefault(candidate => candidate.Place == data.Domain && candidate.Name == data.Key);
        if (change is null)
        {
            return TweakSide.Applied;
        }

        if (change.AppliedHomeFolder.Length > 0)
        {
            return data.After is not null ? TweakSide.Applied : TweakSide.Default;
        }

        return change.Applied is not null && PreferenceValue.SameMeaning(data.After, change.Applied) ? TweakSide.Applied : TweakSide.Default;
    }

    /// <summary>"true", "0.25", "\"jpg\"", "nicht gesetzt".</summary>
    public static string PreferenceText(PreferenceValue? value) => value switch
    {
        null => T("nicht gesetzt", "not set"),
        { Kind: PreferenceKind.String } text => $"\"{text.Text}\"",
        _ => value.DisplayData,
    };
}
