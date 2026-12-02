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
        StartupSource.Run => entry.Scope == InstallScope.User ? "Registry (Benutzer)" : entry.Is32Bit ? "Registry (alle, 32 Bit)" : "Registry (alle)",
        StartupSource.RunOnce => entry.Scope == InstallScope.User ? "Einmalig (Benutzer)" : "Einmalig (alle)",
        StartupSource.StartupFolder => entry.Scope == InstallScope.User ? "Autostart-Ordner" : "Autostart-Ordner (alle)",
        StartupSource.ScheduledTask => "Geplante Aufgabe",
        StartupSource.PackagedApp => "App-Paket",
        StartupSource.LaunchAgent => entry.Scope == InstallScope.User ? "LaunchAgent" : "LaunchAgent (alle)",
        StartupSource.LaunchDaemon => "LaunchDaemon",
        _ => "Anmeldeobjekt",
    };

    /// <summary>
    /// The sentence a question about deleting backups adds on macOS when disabled startup entries live only in them: " 2 deaktivierte
    /// Autostart-Einträge verschwinden dann endgültig – „Aktivieren“ geht danach nicht mehr." (empty when there is none).
    /// </summary>
    public static string DisabledStartupLoss(int count) => count switch
    {
        0 => "",
        1 => " 1 deaktivierter Autostart-Eintrag verschwindet dann endgültig – „Aktivieren“ geht danach nicht mehr.",
        _ => $" {Ui.FormatCount(count)} deaktivierte Autostart-Einträge verschwinden dann endgültig – „Aktivieren“ geht danach nicht mehr.",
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

    public static string Of(StartupState state) => state == StartupState.Enabled ? "Aktiviert" : "Deaktiviert";

    /// <summary>The state of a packaged app's startup task as Windows keeps it.</summary>
    public static string Of(PackagedTaskState state) => state switch
    {
        PackagedTaskState.Enabled => "Aktiviert",
        PackagedTaskState.DisabledByUser => "Deaktiviert (vom Benutzer)",
        PackagedTaskState.DisabledByPolicy => "Deaktiviert durch eine Richtlinie",
        PackagedTaskState.EnabledByPolicy => "Aktiviert durch eine Richtlinie",
        _ => "Deaktiviert (wie die App es mitbringt oder selbst ausgeschaltet hat)",
    };

    public static string Of(StartupImpact impact) => impact switch
    {
        StartupImpact.High => "Hoch",
        StartupImpact.Medium => "Mittel",
        StartupImpact.Low => "Gering",
        _ => "Keine",
    };

    public static string Of(InstallScope scope) => scope == InstallScope.User ? "Nur für mich" : "Alle Benutzer";

    public static string Of(UpdateTool tool) => tool switch
    {
        UpdateTool.Winget => "winget",
        UpdateTool.Homebrew => "Homebrew",
        _ => "App Store",
    };

    /// <summary>The state of an entry as a word and its colour: "Programm fehlt" (amber) wins over "Aktiviert" (green); "Deaktiviert" is grey.</summary>
    public static (string Word, string Color) StateOf(StartupEntry entry) =>
        entry.IsEnabled && entry.IsProgramMissing ? ("Programm fehlt", "Mat.Warning")
        : entry.IsEnabled ? ("Aktiviert", "Mat.Success")
        : ("Deaktiviert", "Mat.TextFaint");

    /// <summary>"1 Eintrag", "12 Einträge".</summary>
    public static string Entries(int count) => Count(count, "Eintrag", "Einträge");
}
