using System.Security.Cryptography;
using System.Text;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The tweak set of each device (collection "tweaks" of the general sync): the ids of the tweaks applied on it – never a key, a value or a path.
/// This device writes its own row after a run of tweaks or a revert (and keeps it up to date once it exists); the cloud never changes it. The rows
/// of other devices of the same system become offers ("„ANNA-PC“ hat 3 Tweaks angewendet, die hier fehlen"): "Übernehmen…" plans them from this
/// machine's own catalog and goes through the normal confirmation – the sync never applies anything.
/// </summary>
public static partial class TweakService
{
    /// <summary>
    /// The row of this device: the same id after a reinstall and after the computer was renamed – from the system and the id of the machine
    /// (Windows' MachineGuid, the IOPlatformUUID of a Mac; only its hash leaves the device). Where that cannot be read, from the computer's name.
    /// </summary>
    public static Guid ThisDeviceSetId => MachineIdOfThisDevice() is { } machineId ? MachineSetId(Machine.Platform, machineId) : DeviceSetId(Machine.Platform, Machine.ComputerName);

    /// <summary>The id of a row from the system and the computer's name (where the machine's id cannot be read; the rows of older versions).</summary>
    internal static Guid DeviceSetId(OsPlatform platform, string computerName) => SetIdOf($"thixcleaner.tweaks|{platform}|{computerName.Trim().ToUpperInvariant()}");

    /// <summary>The id of a row from the system and the id of the machine.</summary>
    internal static Guid MachineSetId(OsPlatform platform, string machineId) => SetIdOf($"thixcleaner.tweaks|{platform}|machine|{machineId.Trim().ToUpperInvariant()}");

    private static Guid SetIdOf(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

    private static (MachineContext Machine, string? Id)? _macMachineId;

    /// <summary>
    /// The id of the machine (null: it cannot be read): Windows' MachineGuid (HKLM\SOFTWARE\Microsoft\Cryptography, readable by every user), the
    /// IOPlatformUUID of a Mac (ioreg, kept per machine).
    /// </summary>
    internal static string? MachineIdOfThisDevice()
    {
        if (Machine.IsWindows)
        {
            try
            {
                return Machine.Registry.GetValue(@"HKLM\SOFTWARE\Microsoft\Cryptography", "MachineGuid")?.Text is { } text && Guid.TryParse(text, out var guid)
                    ? guid.ToString("D")
                    : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        var current = Machine.Current;
        if (_macMachineId is { } cached && ReferenceEquals(cached.Machine, current))
        {
            return cached.Id;
        }

        var id = MacPlatformUuid();
        _macMachineId = (current, id);
        return id;
    }

    private static string? MacPlatformUuid()
    {
        const string ioreg = "/usr/sbin/ioreg";
        if (!Machine.IsMacOS || Machine.Commands.Find(ioreg) is null)
        {
            return null;
        }

        var result = Machine.Commands.RunAsync(ioreg, ["-rd1", "-c", "IOPlatformExpertDevice"]).GetAwaiter().GetResult();
        var match = System.Text.RegularExpressions.Regex.Match(result.Output, "\"IOPlatformUUID\"\\s*=\\s*\"([0-9A-Fa-f-]{36})\"");
        return result.Succeeded && match.Success && Guid.TryParse(match.Groups[1].Value, out var guid) ? guid.ToString("D") : null;
    }

    /// <summary>
    /// The offers of other devices of this system: their applied tweaks that this machine has, that no organisation manages here and that are not
    /// applied here yet (ids this version does not know are counted); offers the person hid stay hidden until that device changes its set.
    /// </summary>
    public static IReadOnlyList<TweakOffer> Offers(TweakList list)
    {
        var own = ThisDeviceSetId;
        var older = DeviceSetId(Machine.Platform, Machine.ComputerName); // this device's row of an older version (from its name)
        var hidden = SettingsService.Get().HiddenTweakOffers;
        var offers = new List<TweakOffer>();
        foreach (var set in CleanerStore.Load<TweakSet>().Where(set => set.Id != own && set.Id != older && set.Platform == Machine.Platform)
                     .OrderBy(set => set.DeviceName, StringComparer.CurrentCultureIgnoreCase))
        {
            if (hidden.TryGetValue(set.Id, out var hiddenAt) && hiddenAt >= set.UpdateDate)
            {
                continue;
            }

            var missing = set.Applied
                .Select(id => list.Entries.FirstOrDefault(entry => entry.Id == id))
                .OfType<TweakEntry>()
                .Where(entry => entry.State is not (TweakState.Applied or TweakState.Managed or TweakState.NotAvailable) && entry.CanApply)
                .Select(entry => entry.Id)
                .ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            var unknown = set.Applied.Count(id => TweakCatalog.ById(id) is null);
            offers.Add(new TweakOffer(set.Id, set.DeviceName, set.UpdateDate, missing, unknown));
        }

        return offers;
    }

    /// <summary>The offers of other devices on the tweaks of this machine as they are now.</summary>
    public static async Task<IReadOnlyList<TweakOffer>> OffersAsync(CancellationToken cancellationToken = default) =>
        Offers(await ListAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>"Ausblenden": the offer of that device stays hidden until it changes its set (remembered on this device only).</summary>
    public static void HideOffer(Guid setId)
    {
        if (CleanerStore.Find<TweakSet>(setId) is not { } set)
        {
            return;
        }

        SettingsStore.Update(settings => settings with
        {
            HiddenTweakOffers = new Dictionary<Guid, DateTimeOffset>(settings.HiddenTweakOffers) { [setId] = set.UpdateDate },
        });
        DataEvents.Raise(EntityKind.TweakSet, setId);
    }

    /// <summary>"Übernehmen…": the plan of the offered tweaks from this machine's own catalog (the confirmation shows it; refused under DisableTweaks).</summary>
    public static Task<TweakPlan> PlanOfferAsync(TweakOffer offer, CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureTweaksAllowed();
        return PlanAsync(offer.TweakIds, TweakSide.Applied, cancellationToken);
    }

    /// <summary>
    /// After a run of tweaks and after every revert of one (<see cref="RunRevert.RegisterFollowUp"/>: Verlauf, the page, the tray): every tweak is read
    /// again and this device's row is written (made when there is none yet). A failure is logged, never thrown – the run or the revert is done, and the
    /// next reading of the tweaks writes the row.
    /// </summary>
    internal static async Task RememberThisDeviceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = await ReadAsync(TweakCatalog.ForThisMachine(), cancellationToken).ConfigureAwait(false);
            UpdateThisDevice(list.Entries, createRow: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // never thrown: it follows a run or a revert that is done (and must never hide that run's own error)
            Log.Warning($"The tweak set of this device could not be written: {exception.Message}");
        }
    }

    /// <summary>
    /// This device's row gets the ids of its applied tweaks – written only when they changed (or the device's name), and made only when asked to
    /// (after a run) and there is something to tell.
    /// </summary>
    internal static void UpdateThisDevice(IReadOnlyList<TweakEntry> entries, bool createRow)
    {
        var applied = entries.Where(entry => entry.State == TweakState.Applied).Select(entry => entry.Id).Order(StringComparer.Ordinal).ToList();
        var id = ThisDeviceSetId;
        ForgetOlderRow(id);
        var row = CleanerStore.Find<TweakSet>(id);
        if (row is null && (!createRow || applied.Count == 0))
        {
            return;
        }

        if (row is not null && row.Applied.SequenceEqual(applied, StringComparer.Ordinal) && row.DeviceName == Machine.ComputerName && row.Platform == Machine.Platform)
        {
            return;
        }

        var now = AppClock.Stamp();
        var set = (row ?? new TweakSet { Id = id, CreateDate = now }) with
        {
            DeviceName = Machine.ComputerName,
            Platform = Machine.Platform,
            Applied = applied,
            UpdateDate = now,
        };
        CleanerStore.Save(set, SyncState.Pending);
        DataEvents.Raise(EntityKind.TweakSet, id);
    }

    /// <summary>
    /// The row an older version wrote for this device under its name, now that the row's id comes from the machine: it goes (with its tombstone for
    /// the cloud), so no device – this one included – keeps it as an offer.
    /// </summary>
    private static void ForgetOlderRow(Guid id)
    {
        var older = DeviceSetId(Machine.Platform, Machine.ComputerName);
        if (older == id || CleanerStore.Find<TweakSet>(older) is not { } row || row.Platform != Machine.Platform
            || !row.DeviceName.Equals(Machine.ComputerName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CleanerStore.Delete(EntityKind.TweakSet, older, AppClock.Stamp(), keepTombstone: true);
        DataEvents.Raise(EntityKind.TweakSet, older);
    }
}
