using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The cleaning profiles (synced: the same on every device). The built-in "Standard" always exists (<see cref="EnsureDefault"/>): it has the same
/// id on every device and an old date, so a change made anywhere wins over a fresh one; it cannot be deleted or renamed, and without a selection
/// of its own it is the defaults of the catalog (<see cref="CleanersOf"/>). Every change checks the policy LockConfiguration.
/// </summary>
public static class ProfileService
{
    public const int MaxNameLength = 80;

    public const int MaxDescriptionLength = 500;

    public const string DefaultName = "Standard";

    /// <summary>The id of "Standard" – the same on every device, so the cloud has one.</summary>
    public static readonly Guid DefaultProfileId = new("5f0c1e7a-0d2b-4c8e-9a51-7b3d2e6f4a10");

    /// <summary>The date of a fresh "Standard": older than any change, so a change of another device wins.</summary>
    private static readonly DateTimeOffset DefaultDate = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Every profile, "Standard" first.</summary>
    public static IReadOnlyList<CleanProfile> List()
    {
        EnsureDefault();
        return CleanerStore.Load<CleanProfile>();
    }

    public static CleanProfile? Get(Guid id) => id == DefaultProfileId ? EnsureDefault() : CleanerStore.Find<CleanProfile>(id);

    /// <summary>"Standard" (made when it is missing).</summary>
    public static CleanProfile EnsureDefault()
    {
        if (CleanerStore.Find<CleanProfile>(DefaultProfileId) is { } existing)
        {
            return existing;
        }

        var profile = new CleanProfile
        {
            Id = DefaultProfileId,
            Name = DefaultName,
            Description = "Die empfohlene Auswahl: temporäre Dateien, Caches, Papierkorb – sicher und rückgängig zu machen.",
            IsDefault = true,
            CreateDate = DefaultDate,
            UpdateDate = DefaultDate,
        };
        CleanerStore.Save(profile, SyncState.Synced);
        DataEvents.Raise(EntityKind.Profile, profile.Id);
        return profile;
    }

    /// <summary>The profile of "Jetzt reinigen", "Alles bereinigen" and the smart cleaning on this device (the setting, else "Standard").</summary>
    public static CleanProfile ForThisDevice() =>
        SettingsService.Get().DefaultProfileId is { } id && Get(id) is { } chosen ? chosen : EnsureDefault();

    /// <summary>The cleaners of the profile on this machine's system ("Standard" without its own selection: the defaults of the catalog).</summary>
    public static IReadOnlyList<CleanerDefinition> CleanersOf(CleanProfile profile)
    {
        var platform = Machine.Platform;
        if (profile.IsDefault && profile.SelectedCleanerIds.Count == 0)
        {
            return CleanerCatalog.Defaults(platform);
        }

        var ids = profile.SelectedCleanerIds.ToHashSet(StringComparer.Ordinal);
        return [.. CleanerCatalog.For(platform).Where(cleaner => ids.Contains(cleaner.Id))];
    }

    /// <summary>The own folders of the profile as rules (folders that do not exist on this machine are left out).</summary>
    public static IReadOnlyList<FileRule> IncludeRulesOf(CleanProfile profile) =>
        [.. profile.IncludeFolders.Where(folder => Machine.Files.IsFolderOrDenied(folder.Path)).Select(FileRules.FromIncludeFolder)];

    public static CleanProfile Create(ProfileInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var checkedInput = Validate(input, null);
        var now = AppClock.Stamp();
        var profile = Apply(new CleanProfile { CreateDate = now }, checkedInput) with { UpdateDate = now };
        CleanerStore.Save(profile);
        DataEvents.Raise(EntityKind.Profile, profile.Id);
        return profile;
    }

    public static CleanProfile Update(Guid id, ProfileInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var existing = Get(id) ?? throw new BusinessException(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."));
        var checkedInput = Validate(existing.IsDefault ? input with { Name = DefaultName } : input, existing);
        var profile = Apply(existing, checkedInput) with { UpdateDate = AppClock.Stamp() };
        CleanerStore.Save(profile);
        DataEvents.Raise(EntityKind.Profile, id);
        return profile;
    }

    public static void Delete(Guid id)
    {
        AccessGuard.EnsureConfigurationEditable();
        var existing = Get(id) ?? throw new BusinessException(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."));
        if (existing.IsDefault)
        {
            throw new BusinessException(T("Das Profil „Standard“ kann nicht gelöscht werden.", "The profile “Standard” cannot be deleted."));
        }

        CleanerStore.Delete(EntityKind.Profile, id, AppClock.Stamp(), keepTombstone: true);
        SettingsService.ForgetDefaultProfile(id);
        DataEvents.Raise(EntityKind.Profile, id);
    }

    private static CleanProfile Apply(CleanProfile profile, ProfileInput input) => profile with
    {
        Name = input.Name,
        Description = input.Description,
        SelectedCleanerIds = [.. input.SelectedCleanerIds],
        IncludeFolders = [.. input.IncludeFolders],
        ExcludePatterns = [.. input.ExcludePatterns],
        Schedule = input.Schedule,
        Quiet = input.Quiet,
    };

    private static ProfileInput Validate(ProfileInput input, CleanProfile? existing)
    {
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte einen Namen für das Profil angeben.", "Please enter a name for the profile."), nameof(ProfileInput.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(ProfileInput.Name));
        }

        if (CleanerStore.Load<CleanProfile>().Any(other => other.Id != existing?.Id && string.Equals(other.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Ein Profil „{0}“ gibt es schon.", "A profile “{0}” already exists.", name), nameof(ProfileInput.Name));
        }

        var description = input.Description.Trim();
        if (description.Length > MaxDescriptionLength)
        {
            throw new BusinessException(F("Die Beschreibung ist zu lang (höchstens {0} Zeichen).", "The description is too long (at most {0} characters).", MaxDescriptionLength),
                nameof(ProfileInput.Description));
        }

        var known = existing?.SelectedCleanerIds.ToHashSet(StringComparer.Ordinal) ?? [];
        var ids = input.SelectedCleanerIds.Select(id => id.Trim()).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (ids.FirstOrDefault(id => !known.Contains(id) && CleanerCatalog.Find(id) is null) is { } unknown)
        {
            throw new BusinessException(F("Den Bereich „{0}“ gibt es nicht.", "The area “{0}” does not exist.", unknown), nameof(ProfileInput.SelectedCleanerIds));
        }

        var folders = new List<IncludeFolder>();
        foreach (var folder in input.IncludeFolders)
        {
            var path = folder.Path.Trim();
            if (SafetyGuard.CheckChosenRoot(path) is { } refusal)
            {
                throw new BusinessException($"{refusal} ({(path.Length == 0 ? T("leer", "empty") : path)})", nameof(ProfileInput.IncludeFolders));
            }

            if (folder.MinAgeDays is < 0 or > 3650)
            {
                throw new BusinessException(T("Das Mindestalter liegt zwischen 0 und 3650 Tagen.", "The minimum age is between 0 and 3650 days."), nameof(ProfileInput.IncludeFolders));
            }

            folders.Add(folder with { Path = MachinePath.Normalize(path), Pattern = string.IsNullOrWhiteSpace(folder.Pattern) ? "*" : folder.Pattern.Trim() });
        }

        var patterns = input.ExcludePatterns.Select(pattern => pattern.Trim()).Where(pattern => pattern.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var schedule = input.Schedule;
        if (!Enum.IsDefined(schedule.Kind) || !Enum.IsDefined(schedule.Weekday))
        {
            throw new BusinessException(T("Diesen Zeitplan gibt es nicht.", "This schedule does not exist."), nameof(ProfileInput.Schedule));
        }

        return input with
        {
            Name = name,
            Description = description,
            SelectedCleanerIds = ids,
            IncludeFolders = folders,
            ExcludePatterns = patterns,
        };
    }
}
