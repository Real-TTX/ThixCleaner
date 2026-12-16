using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Autostart", "Programme" and "Software-Updates".</summary>
internal static partial class Texts
{
    /// <summary>
    /// Where an entry comes from, short: "Registry (Benutzer)", "Autostart-Ordner (alle)", "Geplante Aufgabe", "App-Paket", "LaunchAgent",
    /// "Anmeldeobjekt".
    /// </summary>
    public static string SourceOf(StartupEntry entry) => entry.Source switch
    {
        StartupSource.Run => entry.Scope == InstallScope.User ? T("Registry (Benutzer)", "Registry (user)")
            : entry.Is32Bit ? T("Registry (alle, 32 Bit)", "Registry (all users, 32-bit)") : T("Registry (alle)", "Registry (all users)"),
        StartupSource.RunOnce => entry.Scope == InstallScope.User ? T("Einmalig (Benutzer)", "Run once (user)") : T("Einmalig (alle)", "Run once (all users)"),
        StartupSource.StartupFolder => entry.Scope == InstallScope.User ? T("Autostart-Ordner", "Startup folder") : T("Autostart-Ordner (alle)", "Startup folder (all users)"),
        StartupSource.ScheduledTask => T("Geplante Aufgabe", "Scheduled task"),
        StartupSource.PackagedApp => T("App-Paket", "App package"),
        StartupSource.LaunchAgent => entry.Scope == InstallScope.User ? "LaunchAgent" : T("LaunchAgent (alle)", "LaunchAgent (all users)"),
        StartupSource.LaunchDaemon => "LaunchDaemon",
        _ => T("Anmeldeobjekt", "Login item"),
    };

    /// <summary>
    /// The sentence a question about deleting backups adds on macOS when disabled startup entries live only in them: " 2 deaktivierte
    /// Autostart-Einträge verschwinden dann endgültig – „Aktivieren“ geht danach nicht mehr." (empty when there is none).
    /// </summary>
    public static string DisabledStartupLoss(int count) => count switch
    {
        0 => "",
        1 => T(" 1 deaktivierter Autostart-Eintrag verschwindet dann endgültig – „Aktivieren“ geht danach nicht mehr.",
            " 1 disabled startup entry then disappears for good – “Enable” no longer works after that."),
        _ => F(" {0} deaktivierte Autostart-Einträge verschwinden dann endgültig – „Aktivieren“ geht danach nicht mehr.",
            " {0} disabled startup entries then disappear for good – “Enable” no longer works after that.", Ui.FormatCount(count)),
    };

    /// <summary>The icon of a source.</summary>
    public static string IconOf(StartupSource source) => source switch
    {
        StartupSource.Run or StartupSource.RunOnce => "registry",
        StartupSource.StartupFolder => "folder",
        StartupSource.ScheduledTask => "clock",
        StartupSource.PackagedApp => "box",
        StartupSource.LaunchAgent => "rocket",
        StartupSource.LaunchDaemon => "server",
        _ => "login",
    };

    public static string Of(StartupState state) => state == StartupState.Enabled ? T("Aktiviert", "Enabled") : T("Deaktiviert", "Disabled");

    /// <summary>The state of a packaged app's startup task as Windows keeps it.</summary>
    public static string Of(PackagedTaskState state) => state switch
    {
        PackagedTaskState.Enabled => T("Aktiviert", "Enabled"),
        PackagedTaskState.DisabledByUser => T("Deaktiviert (vom Benutzer)", "Disabled (by the user)"),
        PackagedTaskState.DisabledByPolicy => T("Deaktiviert durch eine Richtlinie", "Disabled by a policy"),
        PackagedTaskState.EnabledByPolicy => T("Aktiviert durch eine Richtlinie", "Enabled by a policy"),
        _ => T("Deaktiviert (wie die App es mitbringt oder selbst ausgeschaltet hat)", "Disabled (as the app ships it or turned it off itself)"),
    };

    public static string Of(StartupImpact impact) => impact switch
    {
        StartupImpact.High => T("Hoch", "High"),
        StartupImpact.Medium => T("Mittel", "Medium"),
        StartupImpact.Low => T("Gering", "Low"),
        _ => T("Keine", "None"),
    };

    public static string Of(InstallScope scope) => scope == InstallScope.User ? T("Nur für mich", "Just me") : T("Alle Benutzer", "All users");

    public static string Of(UpdateTool tool) => tool switch
    {
        UpdateTool.Winget => "winget",
        UpdateTool.Homebrew => "Homebrew",
        _ => "App Store",
    };

    /// <summary>The state of an entry as a word and its colour: "Programm fehlt" (amber) wins over "Aktiviert" (green); "Deaktiviert" is grey.</summary>
    public static (string Word, string Color) StateOf(StartupEntry entry) =>
        entry.IsEnabled && entry.IsProgramMissing ? (T("Programm fehlt", "Program missing"), "Mat.Warning")
        : entry.IsEnabled ? (T("Aktiviert", "Enabled"), "Mat.Success")
        : (T("Deaktiviert", "Disabled"), "Mat.TextFaint");

    /// <summary>"1 Eintrag", "12 Einträge".</summary>
    public static string Entries(int count) => Count(count, T("Eintrag", "entry"), T("Einträge", "entries"));
}
