namespace ThixCleaner.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>
/// The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them (and checks them: ranges, the policy
/// RequireBackup).
/// </summary>
public sealed record AppSettings
{
    public const long GigaByte = 1024L * 1024 * 1024;

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: null = the system, "de" or "en" (MatDesign docs/LANGUAGES.md; takes effect after a restart).</summary>
    public string? Language { get; init; }

    // ---- Cleaning and backup (docs/DESIGN.md › The golden rule) ---------------------------------------------------

    /// <summary>What goes into the backup first (the policy RequireBackup fixes "All": <see cref="Business.AccessGuard.EffectiveBackupMode"/>).</summary>
    public BackupMode BackupMode { get; init; } = BackupMode.All;

    /// <summary>Backups expire after these days.</summary>
    public int BackupRetentionDays { get; init; } = 7;

    /// <summary>All backups together stay below this (oldest first are released).</summary>
    public long BackupMaxBytes { get; init; } = 10 * GigaByte;

    /// <summary>Every clean asks before it starts (the confirmation with sizes and the backup).</summary>
    public bool ConfirmBeforeCleaning { get; init; } = true;

    /// <summary>What happens when a browser runs whose cookies or history should be cleaned.</summary>
    public BrowserCloseMode CloseBrowsers { get; init; } = BrowserCloseMode.Ask;

    /// <summary>The profile of "Jetzt reinigen" (tray), "Alles bereinigen" and the smart cleaning on this device (null: "Standard").</summary>
    public Guid? DefaultProfileId { get; init; }

    /// <summary>Smart cleaning: a quick scan at most daily, a notification above <see cref="SmartCleaningThresholdMegabytes"/>.</summary>
    public bool SmartCleaning { get; init; } = true;

    public int SmartCleaningThresholdMegabytes { get; init; } = 1024;

    /// <summary>When the smart cleaning last scanned (remembered, not a setting).</summary>
    public DateTimeOffset? LastSmartCleaningCheck { get; init; }

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixCleaner and a start
    /// in the background shows the window. On by default (decided 13.12.2026): the schedule and the smart cleaning run in ThixCleaner's own
    /// process, so they go on in the tray after the window closed (and from the sign-in with the autostart); an installation without a stored
    /// value keeps running in the tray. Off, they run only while the window is open.
    /// </summary>
    public bool MinimizeToTray { get; init; } = true;

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1360;

    public double WindowHeight { get; init; } = 860;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The tweak offers of other devices the person hid ("Ausblenden"): the set and the state of it that was hidden (local only).</summary>
    public Dictionary<Guid, DateTimeOffset> HiddenTweakOffers { get; init; } = [];

    public CloudSettings Cloud { get; init; } = new();
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
