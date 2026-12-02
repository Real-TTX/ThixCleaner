using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The permission checks of every change, whatever the UI shows or hides: the machine policies (<see cref="AccessPolicy"/>), administrator
/// rights, the backup mode (the policy RequireBackup fixes "All" and forbids every removal without a backup) and whether a run is this device's.
/// The UI asks the Can… properties to hide or explain what would be refused anyway.
/// </summary>
public static class AccessGuard
{
    /// <summary>The backup mode in force: the setting, or "All" when the policy RequireBackup is set.</summary>
    public static BackupMode EffectiveBackupMode => AccessPolicy.IsBackupRequired ? BackupMode.All : SettingsService.Get().BackupMode;

    /// <summary>The policy RequireBackup fixes the backup mode (the setting is shown, not changeable).</summary>
    public static bool IsBackupModeFixed => AccessPolicy.IsBackupRequired;

    /// <summary>Something may be removed without a backup at all ("Ohne Sicherung fortfahren").</summary>
    public static bool CanRemoveWithoutBackup => !AccessPolicy.IsBackupRequired;

    public static bool CanEditConfiguration => !AccessPolicy.IsConfigurationLocked;

    public static bool CanFixRegistry => Machine.IsWindows && !AccessPolicy.IsRegistryCleanerDisabled;

    public static bool CanUninstall => !AccessPolicy.IsUninstallDisabled;

    /// <summary>Tweaks may be applied, set back and taken over (policy DisableTweaks; the page only shows otherwise).</summary>
    public static bool CanApplyTweaks => !AccessPolicy.AreTweaksDisabled;

    /// <summary>Tweaks may be changed (policy DisableTweaks).</summary>
    public static void EnsureTweaksAllowed() => AccessPolicy.EnsureTweaksAllowed();

    /// <summary>Profiles, exclusions, cookies and the settings may be changed (policy LockConfiguration).</summary>
    public static void EnsureConfigurationEditable() => AccessPolicy.EnsureConfigurationEditable();

    /// <summary>A removal without a backup is allowed (not under the policy RequireBackup).</summary>
    public static void EnsureRemovalWithoutBackupAllowed()
    {
        if (AccessPolicy.IsBackupRequired)
        {
            throw new BusinessException("Ohne Sicherung darf nichts entfernt werden – ein Administrator hat die Sicherung vorgeschrieben (Richtlinie RequireBackup).");
        }
    }

    /// <summary>A registry fix is allowed: Windows, and not switched off by the policy DisableRegistryCleaner.</summary>
    public static void EnsureRegistryFixAllowed()
    {
        if (!Machine.IsWindows)
        {
            throw new BusinessException("Die Registry gibt es nur unter Windows.");
        }

        AccessPolicy.EnsureRegistryCleanerAllowed();
    }

    /// <summary>Programs may be uninstalled and their entries removed (policy DisableUninstall).</summary>
    public static void EnsureUninstallAllowed() => AccessPolicy.EnsureUninstallAllowed();

    /// <summary>The action needs the elevated helper run (it needs administrator rights and this process has none).</summary>
    public static bool NeedsElevation(bool requiresAdmin) => requiresAdmin && !Machine.IsElevated;

    /// <summary>The run is one of this device (a run of another device is only its summary).</summary>
    public static void EnsureLocalRun(CleanRun run)
    {
        if (run.IsRemote)
        {
            throw new BusinessException($"Dieser Lauf stammt von „{run.DeviceName}“ – er kann nur dort rückgängig gemacht oder gelöscht werden.");
        }
    }

    /// <summary>The run of this device still has its backup (it can be reverted, opened, deleted).</summary>
    public static void EnsureBackupAvailable(CleanRun run)
    {
        EnsureLocalRun(run);
        if (run.HasBackup)
        {
            return;
        }

        throw new BusinessException(run.BackupState switch
        {
            BackupState.Expired => "Die Sicherung dieses Laufs ist abgelaufen.",
            BackupState.Deleted => "Die Sicherung dieses Laufs wurde gelöscht.",
            BackupState.Restored => "Dieser Lauf wurde schon rückgängig gemacht.",
            _ => "Dieser Lauf hat keine Sicherung.",
        });
    }
}
