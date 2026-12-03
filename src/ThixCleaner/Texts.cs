using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>
/// The German words the pages show for the values of the models (one place, so every page says the same). A partial class: every area adds
/// its words in a file of its own (Texts.Clean.cs, Texts.History.cs …); this file has the words of the foundation (<c>Texts.Of(value)</c> for
/// every enum of the models) and the general helpers.
/// </summary>
internal static partial class Texts
{
    /// <summary>"1 Element", "12 Elemente" / "1 Datei", "3 Dateien" …</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    /// <summary>"vor 3 Minuten" / "vor 2 Stunden" / "vor 5 Tagen" / "am 12.11.2025".</summary>
    public static string Ago(DateTimeOffset time)
    {
        var span = Core.Infrastructure.AppClock.UtcNow - time.ToUniversalTime();
        if (span.TotalSeconds < 60)
        {
            return "gerade eben";
        }

        if (span.TotalMinutes < 60)
        {
            return $"vor {(int)span.TotalMinutes} Min.";
        }

        if (span.TotalHours < 48)
        {
            return $"vor {(int)span.TotalHours} Std.";
        }

        return span.TotalDays < 60 ? $"vor {(int)span.TotalDays} Tagen" : $"am {time.ToLocalTime():dd.MM.yyyy}";
    }

    /// <summary>
    /// What a run removed and how long its backup stays: "1,80 GB bereinigt · 1,80 GB in der Sicherung bis 7.12." – or "… · Sicherung abgelaufen",
    /// "… · ohne Sicherung", "… · auf Annas MacBook Pro".
    /// </summary>
    public static string BackupLine(CleanRun run)
    {
        var removed = run.RemovedBytes > 0 ? $"{Ui.FormatSize(run.RemovedBytes)} bereinigt" : run.Summary;
        if (run.IsRemote)
        {
            return $"{removed} · auf {run.DeviceName}";
        }

        return run.BackupState switch
        {
            // a run of values (tweaks) has no size in the backup: "… · in der Sicherung bis 7.12.", never "0 B"
            BackupState.Backed or BackupState.Partial or BackupState.PartlyRestored when run.BackupExpiresAt is { } expiry =>
                $"{removed} · {(run.BackedUpBytes > 0 ? Ui.FormatSize(run.BackedUpBytes) + " " : "")}in der Sicherung bis {Until(expiry)}",
            _ => $"{removed} · {Of(run.BackupState)}",
        };
    }

    /// <summary>
    /// The deadline of a backup, written the same way everywhere (DESIGN.md: "bis 9.12."): "7.12.", in another year "7.1.2027". Every "bis …"
    /// of a backup goes through here.
    /// </summary>
    public static string Until(DateTimeOffset expiry) => Core.Infrastructure.GermanText.Date(expiry);

    /// <summary>
    /// What lies in the backup of a run now – by its state, never more: "Alles liegt bis 7.12. in der Sicherung – „Rückgängig machen“ holt es
    /// zurück." (Backed), "1,20 GB liegen bis 7.12. in der Sicherung … Der Rest ging ohne Sicherung." (Partial), what came back (Restored,
    /// PartlyRestored), "Ohne Sicherung …". <paramref name="undo"/> names the button that brings it back (empty: no hint).
    /// </summary>
    public static string BackupSentence(CleanRun run, string undo = "Rückgängig machen")
    {
        var until = run.BackupExpiresAt is { } expiry ? $" bis {Until(expiry)}" : "";
        string Back(string what) => undo.Length > 0 ? $" – „{undo}“ holt {what} zurück." : ".";
        var part = run.BackedUpBytes > 0 ? $"{Ui.FormatSize(run.BackedUpBytes)} liegen" : "Ein Teil liegt";
        return run.BackupState switch
        {
            BackupState.Backed => $"Alles liegt{until} in der Sicherung{Back("es")}",
            BackupState.Partial => $"{part}{until} in der Sicherung{Back("das")} Der Rest ging ohne Sicherung.",
            BackupState.PartlyRestored => run.BackedUpBytes > 0
                ? $"Ein Teil ist wiederhergestellt; {Ui.FormatSize(run.BackedUpBytes)} liegen noch{until} in der Sicherung."
                : $"Ein Teil ist wiederhergestellt; der Rest liegt noch{until} in der Sicherung.",
            BackupState.Restored => "Alles, was gesichert war, ist wiederhergestellt.",
            BackupState.Expired => "Die Sicherung ist abgelaufen – das lässt sich nicht mehr zurückholen.",
            BackupState.Deleted => "Die Sicherung ist gelöscht – das lässt sich nicht mehr zurückholen.",
            _ => "Ohne Sicherung – das lässt sich nicht zurückholen.",
        };
    }

    public static string Of(OsPlatform platform) => platform == OsPlatform.MacOS ? "macOS" : "Windows";

    public static string Of(Category category) => category switch
    {
        Category.System => "System",
        Category.Browser => "Browser",
        Category.Application => "Programme",
        Category.Developer => "Entwickler",
        Category.Privacy => "Datenschutz",
        _ => "Thix-Apps",
    };

    public static string Of(Risk risk) => risk == Risk.Caution ? "Vorsicht" : "Sicher";

    /// <summary>The badge before anything happens.</summary>
    public static string Of(Revertibility revertibility) => revertibility switch
    {
        Revertibility.Full => "Rückgängig möglich",
        Revertibility.Partial => "Teilweise",
        _ => "Endgültig",
    };

    public static string Of(CleanerAction action) => action switch
    {
        CleanerAction.Files => "Dateien",
        CleanerAction.RecycleBin => "Papierkorb leeren",
        CleanerAction.BrowserCookies => "Cookies",
        CleanerAction.BrowserHistory => "Verlauf",
        CleanerAction.FlushDns => "DNS-Cache leeren",
        CleanerAction.ClearClipboard => "Zwischenablage leeren",
        _ => "Registry-Werte",
    };

    public static string Of(RunKind kind) => kind switch
    {
        RunKind.Clean => "Reinigung",
        RunKind.Registry => "Registry",
        RunKind.Leftovers => "App-Reste",
        RunKind.Startup => "Autostart",
        RunKind.Programs => "Programme",
        RunKind.Duplicates => "Duplikate",
        RunKind.Tweak => "Tweaks",
        _ => "Speicher",
    };

    public static string Of(RunTrigger trigger) => trigger switch
    {
        RunTrigger.Manual => "Von Hand",
        RunTrigger.Schedule => "Zeitplan",
        RunTrigger.Tray => Machine.IsMacOS ? "Menüleiste" : "Infobereich",
        RunTrigger.CommandLine => "Befehlszeile",
        _ => "Zustandsprüfung",
    };

    public static string Of(BackupState state) => state switch
    {
        BackupState.Backed => "Gesichert",
        BackupState.Partial => "Teilweise gesichert",
        BackupState.None => "Ohne Sicherung",
        BackupState.Expired => "Sicherung abgelaufen",
        BackupState.Deleted => "Sicherung gelöscht",
        BackupState.Restored => "Wiederhergestellt",
        _ => "Teilweise wiederhergestellt",
    };

    public static string Of(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Running => "Läuft",
        RunOutcome.Completed => "Abgeschlossen",
        RunOutcome.CompletedWithErrors => "Mit Fehlern",
        _ => "Abgebrochen",
    };

    public static string Of(RunItemKind kind) => kind switch
    {
        RunItemKind.File => "Datei",
        RunItemKind.Folder => "Ordner",
        RunItemKind.Files => "Dateien",
        RunItemKind.RegistryValue => "Registry-Wert",
        RunItemKind.RegistryKey => "Registry-Schlüssel",
        RunItemKind.StartupEntry => "Autostart-Eintrag",
        RunItemKind.DatabaseRows => "Datenbank-Einträge",
        RunItemKind.Command => "Befehl",
        RunItemKind.Preference => "Einstellung",
        _ => "Programm",
    };

    public static string Of(RunItemOutcome outcome) => outcome switch
    {
        RunItemOutcome.Removed => "Entfernt",
        RunItemOutcome.Skipped => "Übersprungen",
        RunItemOutcome.Failed => "Fehlgeschlagen",
        RunItemOutcome.Restored => "Wiederhergestellt",
        _ => "Nicht wiederhergestellt",
    };

    public static string Of(BackupMode mode) => mode switch
    {
        BackupMode.All => "Alles sichern",
        BackupMode.Important => "Nur Wichtiges sichern",
        _ => "Nichts sichern",
    };

    /// <summary>The explanation of a backup mode (the settings).</summary>
    public static string Explain(BackupMode mode) => mode switch
    {
        BackupMode.All => "Alles kommt zuerst in die Sicherung und lässt sich zurückholen.",
        BackupMode.Important => "Caches und temporäre Dateien entstehen von selbst neu und werden direkt entfernt; alles andere kommt in die Sicherung.",
        _ => "Nichts kommt in die Sicherung – jede Reinigung ist endgültig.",
    };

    public static string Of(BrowserCloseMode mode) => mode == BrowserCloseMode.Ask ? "Nachfragen" : "Überspringen";

    public static string Of(ExclusionKind kind) => kind switch
    {
        ExclusionKind.Folder => "Ordner",
        ExclusionKind.File => "Datei",
        _ => "Muster",
    };

    public static string Of(ScheduleKind kind) => kind switch
    {
        ScheduleKind.None => "Kein Zeitplan",
        ScheduleKind.AtLogin => "Bei der Anmeldung",
        ScheduleKind.Daily => "Täglich",
        _ => "Wöchentlich",
    };

    /// <summary>"Täglich um 07:00", "Sonntags um 10:00", "Bei der Anmeldung", "Kein Zeitplan".</summary>
    public static string Of(Schedule schedule) => schedule.Kind switch
    {
        ScheduleKind.Daily => $"Täglich um {schedule.Time:HH\\:mm}",
        ScheduleKind.Weekly => $"{Of(schedule.Weekday)}s um {schedule.Time:HH\\:mm}",
        _ => Of(schedule.Kind),
    };

    public static string Of(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Montag",
        DayOfWeek.Tuesday => "Dienstag",
        DayOfWeek.Wednesday => "Mittwoch",
        DayOfWeek.Thursday => "Donnerstag",
        DayOfWeek.Friday => "Freitag",
        DayOfWeek.Saturday => "Samstag",
        _ => "Sonntag",
    };

    public static string Of(RunSort sort) => sort switch
    {
        RunSort.Newest => "Neueste zuerst",
        RunSort.Oldest => "Älteste zuerst",
        RunSort.Largest => "Größte zuerst",
        _ => "Nach Art",
    };
}
