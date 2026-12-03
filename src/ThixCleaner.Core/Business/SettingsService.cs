using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, tray, pages) what is new.
/// </summary>
public static class SettingsService
{
    public const int MinRetentionDays = 1;

    public const int MaxRetentionDays = 90;

    public const long MinBackupBytes = 256L * 1024 * 1024;

    public const long MaxBackupBytes = 2048 * AppSettings.GigaByte;

    public const int MinSmartCleaningMegabytes = 50;

    public const int MaxSmartCleaningMegabytes = 1_000_000;

    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes general settings (not the cloud connection: <see cref="SyncService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var next = change(current) with { Cloud = current.Cloud, LastSmartCleaningCheck = current.LastSmartCleaningCheck };
        Validate(next, current);
        return Save(_ => next);
    }

    /// <summary>The modes of the main window that are remembered (MatDesktop's MatWindowMode): never minimised.</summary>
    private static readonly HashSet<string> WindowModes = new(StringComparer.Ordinal) { "Normal", "Maximized", "FullScreen" };

    /// <summary>Things the app remembers by itself (window place, size and mode, menu, the last smart cleaning check): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            WindowMode = WindowModes.Contains(next.WindowMode) ? next.WindowMode : "Normal",
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            LastSmartCleaningCheck = next.LastSmartCleaningCheck,
        });
    }

    /// <summary>The cloud part (only <see cref="SyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>The profile of this device was deleted: "Standard" again (bookkeeping of the business layer, no configuration lock).</summary>
    internal static void ForgetDefaultProfile(Guid profileId)
    {
        if (SettingsStore.Read().DefaultProfileId == profileId)
        {
            Save(settings => settings with { DefaultProfileId = null });
        }
    }

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings, AppSettings current)
    {
        if (!Enum.IsDefined(settings.Theme))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.", nameof(AppSettings.Theme));
        }

        if (!Enum.IsDefined(settings.BackupMode))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.", nameof(AppSettings.BackupMode));
        }

        if (AccessPolicy.IsBackupRequired && settings.BackupMode != current.BackupMode && settings.BackupMode != BackupMode.All)
        {
            throw new BusinessException("Ein Administrator hat die Sicherung vorgeschrieben (Richtlinie RequireBackup): es wird immer alles gesichert.",
                nameof(AppSettings.BackupMode));
        }

        if (settings.BackupRetentionDays is < MinRetentionDays or > MaxRetentionDays)
        {
            throw new BusinessException($"Die Sicherung bleibt {MinRetentionDays} bis {MaxRetentionDays} Tage.", nameof(AppSettings.BackupRetentionDays));
        }

        if (settings.BackupMaxBytes is < MinBackupBytes or > MaxBackupBytes)
        {
            throw new BusinessException($"Die Sicherung darf zwischen {GermanText.Size(MinBackupBytes)} und {GermanText.Size(MaxBackupBytes)} groß werden.",
                nameof(AppSettings.BackupMaxBytes));
        }

        if (!Enum.IsDefined(settings.CloseBrowsers))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.", nameof(AppSettings.CloseBrowsers));
        }

        if (settings.SmartCleaningThresholdMegabytes is < MinSmartCleaningMegabytes or > MaxSmartCleaningMegabytes)
        {
            throw new BusinessException($"Die Schwelle liegt zwischen {MinSmartCleaningMegabytes} MB und {GermanText.Count(MaxSmartCleaningMegabytes)} MB.",
                nameof(AppSettings.SmartCleaningThresholdMegabytes));
        }

        if (settings.DefaultProfileId is { } profileId && settings.DefaultProfileId != current.DefaultProfileId && ProfileService.Get(profileId) is null)
        {
            throw new BusinessException("Dieses Profil gibt es nicht mehr.", nameof(AppSettings.DefaultProfileId));
        }
    }
}
