using System.Globalization;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The Windows part of <see cref="TweakService"/>: registry values read and compared with the catalog, and changed only through the primitives of
/// <see cref="RunSession"/> (SetRegistryValue, RemoveRegistryValue, RemoveRegistryKey with its snapshot) – HKLM as one job of the elevated helper.
/// A write Windows refuses below HKCU (a key it protects from programs) stays a skipped item with its own reason and is never escalated.
/// </summary>
public static partial class TweakService
{
    /// <summary>The reason of a refused HKCU write (a key Windows protects from programs): never tried with administrator rights.</summary>
    internal const string ProtectedByWindows = RevertService.ProtectedByWindows;

    private static TweakChangeState EvaluateRegistry(TweakChange change) => change switch
    {
        RegistryChange value when Machine.IsWindows => EvaluateValue(value),
        RegistryBitChange bits when Machine.IsWindows => EvaluateBits(bits),
        _ => new TweakChangeState(change, ChangeSide.Unreadable, T("unbekannt", "unknown"), null, null),
    };

    private static TweakChangeState EvaluateValue(RegistryChange change)
    {
        if (!TryRead(change.Place, change.Name, out var now))
        {
            return new TweakChangeState(change, ChangeSide.Unreadable, T("lässt sich nicht lesen", "cannot be read"), null, null);
        }

        if (now is not null && IsOfAnotherKind(change, now))
        {
            // a REG_BINARY where the catalog knows a DWORD …: neither the tweak's nor Windows' own – never written over
            var kind = KindName(now);
            return new TweakChangeState(change, ChangeSide.Unreadable, $"{ValueText(now)} ({kind})", now, null)
            {
                Problem = F("„{0}“ hat einen anderen Typ ({1}) – ThixCleaner ändert diesen Wert nicht.",
                    "“{0}” has another type ({1}) – ThixCleaner does not change this value.", NameOf(change), kind),
            };
        }

        var keyMissing = !KeyExists(change.KeyToRemove ?? change.Place);
        bool applied, standard;
        if (change.KeyToRemove is not null)
        {
            standard = keyMissing;
            applied = !keyMissing && RegistrySnapshots.SameData(now, change.Applied);
        }
        else
        {
            applied = (change.Applied is null ? now is null : RegistrySnapshots.SameData(now, change.Applied))
                      || change.AlsoApplied.Any(value => RegistrySnapshots.SameData(now, value));
            standard = change.AnyIsDefault || (now is null
                ? change.Default is null || change.AbsentIsDefault
                : RegistrySnapshots.SameData(now, change.Default) || change.AlsoDefault.Any(value => RegistrySnapshots.SameData(now, value)));
        }

        return new TweakChangeState(change, SideFrom(applied, standard), NowText(now, keyMissing), now, null)
        {
            // what "Anwenden" writes first, then what counts as applied too: "nicht gesetzt oder 0"
            AppliedText = string.Join(T(" oder ", " or "), new[] { change.Applied is { } value ? ValueText(value) : T("nicht gesetzt", "not set") }
                .Concat(change.AlsoApplied.Select(ValueText)).Distinct()),
            DefaultText = change.KeyToRemove is not null ? T("Schlüssel fehlt", "key missing") : change.AnyIsDefault ? T("beliebig", "any")
                : change.Default is { } standardValue ? ValueText(standardValue) : T("nicht gesetzt", "not set"),
        };
    }

    private static TweakChangeState EvaluateBits(RegistryBitChange change)
    {
        if (!TryRead(change.Place, change.Name, out var now))
        {
            return new TweakChangeState(change, ChangeSide.Unreadable, T("lässt sich nicht lesen", "cannot be read"), null, null);
        }

        var nowText = now is null ? F("nicht gesetzt ({0})", "not set ({0})", change.DefaultNumber.ToString(CultureInfo.InvariantCulture)) : ValueText(now);
        if ((now is null ? change.DefaultNumber : NumberOf(now)) is not { } number)
        {
            // hex text, binary …: no number whose bit could be changed – never written over
            return new TweakChangeState(change, ChangeSide.Unreadable, nowText, now, null)
            {
                Problem = F("„{0}“ ist keine Zahl ({1}) – ThixCleaner ändert diesen Wert nicht.",
                    "“{0}” is not a number ({1}) – ThixCleaner does not change this value.", NameOf(change), nowText),
            };
        }

        var applied = ((number & change.Mask) != 0) == change.AppliedHasBit;
        return new TweakChangeState(change, applied ? ChangeSide.Applied : ChangeSide.Default, nowText, now, null)
        {
            AppliedText = ValueText(WithBit(change, now, number, change.AppliedHasBit)),
            DefaultText = ValueText(WithBit(change, now, number, !change.AppliedHasBit)),
        };
    }

    private static Target? RegistryTarget(TweakDefinition tweak, TweakChangeState state, TweakSide side)
    {
        switch (state.Change)
        {
            case RegistryBitChange bits:
                var number = state.Registry is null ? bits.DefaultNumber : NumberOf(state.Registry);
                return number is null ? null : SetTarget(tweak, state, WithBit(bits, state.Registry, number.Value, side == TweakSide.Applied ? bits.AppliedHasBit : !bits.AppliedHasBit));
            case RegistryChange change when side == TweakSide.Applied:
                return change.Applied is { } applied ? SetTarget(tweak, state, applied) : state.Registry is null ? null : RemoveTarget(tweak, state);
            case RegistryChange { KeyToRemove: { } top }:
                return RemoveKeyTarget(tweak, state, top);
            case RegistryChange change:
                if (change.AnyIsDefault)
                {
                    return null;
                }

                return change.Default is { } standard ? SetTarget(tweak, state, standard) : state.Registry is null ? null : RemoveTarget(tweak, state);
            default:
                return null;
        }
    }

    private static Target SetTarget(TweakDefinition tweak, TweakChangeState state, RegistryValue value) =>
        new(tweak, state, TargetAction.SetValue, state.Now, ValueText(value), NeedsAdmin(state.Change.Place), state.Registry?.ByteSize ?? value.ByteSize)
        {
            Value = value,
        };

    private static Target RemoveTarget(TweakDefinition tweak, TweakChangeState state) =>
        new(tweak, state, TargetAction.RemoveValue, state.Now, T("nicht gesetzt", "not set"), NeedsAdmin(state.Change.Place), state.Registry?.ByteSize ?? 0);

    /// <summary>
    /// "Standard" of a key the tweak makes: the key goes (with its snapshot) when it holds nothing but the tweak's value; a key someone else put
    /// more into only loses that value.
    /// </summary>
    private static Target? RemoveKeyTarget(TweakDefinition tweak, TweakChangeState state, string top)
    {
        if (!KeyExists(top))
        {
            return null;
        }

        RegistryKeySnapshot? snapshot;
        try
        {
            snapshot = RegistrySnapshots.Take(Machine.Registry, top);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            snapshot = null;
        }

        var own = state.Registry is null ? 0 : 1;
        if (snapshot is not null && snapshot.ValueCount - own == 0)
        {
            return new Target(tweak, state, TargetAction.RemoveKey, state.Now, T("Schlüssel entfernt", "key removed"), NeedsAdmin(top), snapshot.ByteSize) { Key = top };
        }

        return own == 1 ? RemoveTarget(tweak, state) : null;
    }

    private static async Task ApplyRegistryAsync(RunSession session, IReadOnlyList<Target> targets, CancellationToken cancellationToken)
    {
        var elevated = new List<JobOperation>();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var change = target.State.Change;
            var options = new ItemOptions
            {
                CleanerId = target.Tweak.CleanerId,
                Kind = target.Action == TargetAction.RemoveKey ? RunItemKind.RegistryKey : RunItemKind.RegistryValue,
            };
            if (target.NeedsAdmin)
            {
                // HKLM: one job of the elevated helper for all of them (one prompt); its allow-list is the catalog
                elevated.Add(target.Action switch
                {
                    TargetAction.SetValue => JobOperation.SetRegistryValue(change.Place, target.Value!, options),
                    TargetAction.RemoveValue => JobOperation.RemoveRegistryValue(change.Place, change.Name, options),
                    _ => JobOperation.RemoveRegistryKey(target.Key!, options),
                });
                continue;
            }

            _ = target.Action switch
            {
                TargetAction.SetValue => session.SetRegistryValue(change.Place, target.Value!, options),
                TargetAction.RemoveValue => session.RemoveRegistryValue(change.Place, change.Name, options),
                _ => session.RemoveRegistryKey(target.Key!, options),
            };
        }

        if (elevated.Count > 0)
        {
            var job = ElevationService.CreateJob(session, elevated);
            await ElevationService.RunElevatedAsync(session, job, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The registry items of the run get what the person knows them by: the tweak's name, the message of the way it went (a refused HKCU write: Windows
    /// protects it), no bytes ("Bereinigt" counts nothing of a tweak) and every key the tweak made in their tree – so whichever of its values goes
    /// back last also removes the keys, whatever the order.
    /// </summary>
    private static void Polish(RunSession session, TweakSide side)
    {
        foreach (var group in session.Items.Where(item => item.Kind != RunItemKind.Preference).GroupBy(item => item.CleanerId))
        {
            if (TweakCatalog.FromCleanerId(group.Key) is not { } tweak)
            {
                continue;
            }

            var created = group.Select(RunSession.DataOf).OfType<RegistryItemData>().SelectMany(data => data.CreatedKeys)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var item in group)
            {
                var updated = item with { Message = MessageOf(session, tweak, item, side), Bytes = item.Outcome == RunItemOutcome.Removed ? 0 : item.Bytes };
                if (RunSession.DataOf(item) is { } data)
                {
                    var own = created.Where(key => RegistryPath.IsAtOrInside(data.Key, key)).ToList();
                    updated = updated with { Data = JsonSerializer.Serialize(data with { Name = tweak.Name, CreatedKeys = own }, CleanerStore.Json) };
                }

                if (updated != item)
                {
                    session.Update(updated);
                }
            }
        }
    }

    private static string MessageOf(RunSession session, TweakDefinition tweak, RunItem item, TweakSide side)
    {
        if (item.Outcome == RunItemOutcome.Skipped && item.Message is "Administratorrechte nötig." or "Administrator rights needed." && item.Location.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
        {
            return RevertService.ProtectedByWindowsText;
        }

        if (item.Outcome != RunItemOutcome.Removed)
        {
            return item.Message;
        }

        var verb = side == TweakSide.Applied ? T("Angewendet", "Applied") : T("Auf Standard gesetzt", "Set to default");
        var effect = EffectSentence(tweak.Effect);
        var backup = BackupNote(session, item.BackedUp, side);
        return effect.Length > 0 ? $"{verb}{backup} {effect}" : verb + backup;
    }

    /// <summary>
    /// Where the value before is, after the verb of an item: in the backup (" – der Wert davor steht im Verlauf und in registry.reg."), or without one
    /// with the real reason – the setting "Nichts sichern" or the full limit or drive of the backup the person went on without – and the other way
    /// that stays possible ("Auf Standard zurücksetzen" after applying, "Anwenden" after setting back).
    /// </summary>
    private static string BackupNote(RunSession session, bool backedUp, TweakSide side)
    {
        if (backedUp)
        {
            return Machine.IsWindows
                ? T(" – der Wert davor steht im Verlauf und in registry.reg.", " – the value before is in History and in registry.reg.")
                : T(" – der Wert davor steht im Verlauf.", " – the value before is in History.");
        }

        return F(" – ohne Sicherung ({0}); {1} bleibt möglich.", " – without backup ({0}); {1} remains possible.", session.WithoutBackupReason, OtherWayOf(side));
    }

    /// <summary>The way that stays possible when a run of tweaks cannot go back through Verlauf: "„Auf Standard zurücksetzen“" or "„Anwenden“".</summary>
    public static string OtherWayOf(TweakSide side) => side == TweakSide.Applied ? T("„Auf Standard zurücksetzen“", "“Reset to default”") : T("„Anwenden“", "“Apply”");

    /// <summary>Von der Organisation verwaltet: a value of one of the tweak's policies is there (a policy that cannot be read counts too).</summary>
    private static string? ManagedByPolicy(TweakDefinition tweak)
    {
        foreach (var policy in tweak.Policies)
        {
            try
            {
                if (Machine.Registry.ValueNames(policy.Place).Any(name => name.Equals(policy.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    return F("Von der Organisation verwaltet – die Richtlinie „{0}“ legt das fest.", "Managed by your organization – the policy “{0}” sets it.", policy.Name);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return T("Von der Organisation verwaltet – die Richtlinien dieses Computers ließen sich nicht lesen.",
                    "Managed by your organization – the policies of this computer could not be read.");
            }
        }

        return null;
    }

    /// <summary>The way an item of a run went (null: it does not tell – a value removed both ways, like the feedback's period).</summary>
    private static TweakSide? RegistrySideOf(TweakDefinition tweak, RegistryItemData data)
    {
        if (data.KeyBefore is not null)
        {
            return TweakSide.Default;
        }

        var change = tweak.Changes.FirstOrDefault(candidate => candidate is RegistryChange or RegistryBitChange
                                                               && RegistryPath.AreEqual(candidate.Place, data.Key)
                                                               && candidate.Name.Equals(data.ValueName, StringComparison.OrdinalIgnoreCase));
        return change switch
        {
            RegistryChange value when data.After is { } after => RegistrySnapshots.SameData(after, value.Applied) ? TweakSide.Applied : TweakSide.Default,
            RegistryChange { Applied: null, Default: null } => null,
            RegistryChange value => value.Applied is null ? TweakSide.Applied : TweakSide.Default,
            RegistryBitChange bits => data.After is { } written && NumberOf(written) is { } number && ((number & bits.Mask) != 0) == bits.AppliedHasBit
                ? TweakSide.Applied
                : TweakSide.Default,
            _ => null,
        };
    }

    /// <summary>A value of a kind none of the change's data has (only where the catalog knows a kind: "any value" takes every kind).</summary>
    private static bool IsOfAnotherKind(RegistryChange change, RegistryValue now)
    {
        if (change.AnyIsDefault)
        {
            return false;
        }

        var kinds = new[] { change.Applied, change.Default }.Concat(change.AlsoDefault).Concat(change.AlsoApplied).OfType<RegistryValue>()
            .Select(value => value.Kind).ToList();
        return kinds.Count > 0 && !kinds.Contains(now.Kind);
    }

    /// <summary>"REG_DWORD", "REG_SZ", "REG_BINARY" … – the type of a value as regedit names it.</summary>
    private static string KindName(RegistryValue value) => value.Kind switch
    {
        RegistryKind.String => "REG_SZ",
        RegistryKind.ExpandString => "REG_EXPAND_SZ",
        RegistryKind.MultiString => "REG_MULTI_SZ",
        RegistryKind.DWord => "REG_DWORD",
        RegistryKind.QWord => "REG_QWORD",
        RegistryKind.Binary => "REG_BINARY",
        RegistryKind.None => "REG_NONE",
        _ => F("Typ {0}", "Type {0}", (value.RawType ?? 0).ToString(CultureInfo.InvariantCulture)),
    };

    private static bool TryRead(string key, string name, out RegistryValue? value)
    {
        try
        {
            value = Machine.Registry.GetValue(key, name);
            return !RegistrySnapshots.IsUnreadable(Machine.Registry, key, name, value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            value = null;
            return false;
        }
    }

    private static bool NeedsAdmin(string key) => RegistryPath.Hive(key) == "HKLM" && !Machine.IsElevated;

    private static ChangeSide SideFrom(bool applied, bool standard) =>
        applied && standard ? ChangeSide.Both : applied ? ChangeSide.Applied : standard ? ChangeSide.Default : ChangeSide.Other;

    /// <summary>A number kept in a value: a DWORD / QWORD, or decimal text ("510").</summary>
    private static long? NumberOf(RegistryValue value) => value.Kind switch
    {
        RegistryKind.DWord => unchecked((uint)(value.Number ?? 0)),
        RegistryKind.QWord => value.Number,
        RegistryKind.String => long.TryParse(value.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null,
        _ => null,
    };

    /// <summary>The value with the bit set or cleared, in the kind it has (text when it is absent).</summary>
    private static RegistryValue WithBit(RegistryBitChange change, RegistryValue? now, long number, bool set)
    {
        var target = set ? number | change.Mask : number & ~change.Mask;
        return now?.Kind switch
        {
            RegistryKind.DWord => RegistryValue.DWord(change.Name, unchecked((int)target)),
            RegistryKind.QWord => RegistryValue.QWord(change.Name, target),
            _ => RegistryValue.String(change.Name, target.ToString(CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>"0", "510" (as text: "\"510\""), "nicht gesetzt", "Schlüssel fehlt".</summary>
    private static string NowText(RegistryValue? now, bool keyMissing) => now is not null ? ValueText(now) : keyMissing ? T("Schlüssel fehlt", "key missing") : T("nicht gesetzt", "not set");

    /// <summary>The data of a value for the confirmation: numbers decimal, texts in quotes.</summary>
    public static string ValueText(RegistryValue value) => value.Kind switch
    {
        RegistryKind.DWord => unchecked((uint)(value.Number ?? 0)).ToString(CultureInfo.InvariantCulture),
        RegistryKind.QWord => (value.Number ?? 0).ToString(CultureInfo.InvariantCulture),
        RegistryKind.String or RegistryKind.ExpandString => $"\"{value.Text}\"",
        RegistryKind.MultiString => string.Join(", ", (value.Lines ?? []).Select(line => $"\"{line}\"")),
        _ => value.DisplayData,
    };
}
