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
            return T("gerade eben", "just now");
        }

        if (span.TotalMinutes < 60)
        {
            return F("vor {0} Min.", "{0} min ago", (int)span.TotalMinutes);
        }

        if (span.TotalHours < 48)
        {
            return F("vor {0} Std.", "{0} hr ago", (int)span.TotalHours);
        }

        return span.TotalDays < 60 ? F("vor {0} Tagen", "{0} days ago", (int)span.TotalDays) : F("am {0:d}", "on {0:d}", time.ToLocalTime());
    }

    /// <summary>
    /// What a run removed and how long its backup stays: "1,80 GB bereinigt · 1,80 GB in der Sicherung bis 7.12." – or "… · Sicherung abgelaufen",
    /// "… · ohne Sicherung", "… · auf Annas MacBook Pro".
    /// </summary>
    public static string BackupLine(CleanRun run)
    {
        var removed = run.RemovedBytes > 0 ? F("{0} bereinigt", "{0} cleaned", Ui.FormatSize(run.RemovedBytes)) : run.Summary;
        if (run.IsRemote)
        {
            return F("{0} · auf {1}", "{0} · on {1}", removed, run.DeviceName);
        }

        return run.BackupState switch
        {
            // a run of values (tweaks) has no size in the backup: "… · in der Sicherung bis 7.12.", never "0 B"
            BackupState.Backed or BackupState.Partial or BackupState.PartlyRestored when run.BackupExpiresAt is { } expiry =>
                F("{0} · {1}in der Sicherung bis {2}", "{0} · {1}in the backup until {2}",
                    removed, run.BackedUpBytes > 0 ? Ui.FormatSize(run.BackedUpBytes) + " " : "", Until(expiry)),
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
    public static string BackupSentence(CleanRun run, string? undo = null)
    {
        undo ??= T("Rückgängig machen", "Undo");
        var until = run.BackupExpiresAt is { } expiry ? F(" bis {0}", " until {0}", Until(expiry)) : "";
        string Back(string what) => undo.Length > 0 ? F(" – „{0}“ holt {1} zurück.", " – “{0}” brings it back.", undo, what) : ".";
        var part = run.BackedUpBytes > 0 ? F("{0} liegen", "{0} are", Ui.FormatSize(run.BackedUpBytes)) : T("Ein Teil liegt", "Part is");
        return run.BackupState switch
        {
            BackupState.Backed => F("Alles liegt{0} in der Sicherung{1}", "Everything is in the backup{0}{1}", until, Back("es")),
            BackupState.Partial => F("{0}{1} in der Sicherung{2} Der Rest ging ohne Sicherung.", "{0} in the backup{1}{2} The rest went without a backup.",
                part, until, Back("das")),
            BackupState.PartlyRestored => run.BackedUpBytes > 0
                ? F("Ein Teil ist wiederhergestellt; {0} liegen noch{1} in der Sicherung.", "Part is restored; {0} are still in the backup{1}.",
                    Ui.FormatSize(run.BackedUpBytes), until)
                : F("Ein Teil ist wiederhergestellt; der Rest liegt noch{0} in der Sicherung.", "Part is restored; the rest is still in the backup{0}.", until),
            BackupState.Restored => T("Alles, was gesichert war, ist wiederhergestellt.", "Everything that was backed up is restored."),
            BackupState.Expired => T("Die Sicherung ist abgelaufen – das lässt sich nicht mehr zurückholen.", "The backup has expired – this can no longer be brought back."),
            BackupState.Deleted => T("Die Sicherung ist gelöscht – das lässt sich nicht mehr zurückholen.", "The backup is deleted – this can no longer be brought back."),
            _ => T("Ohne Sicherung – das lässt sich nicht zurückholen.", "No backup – this cannot be brought back."),
        };
    }

    public static string Of(OsPlatform platform) => platform switch { OsPlatform.MacOS => "macOS", OsPlatform.Linux => "Linux", _ => "Windows" };

    public static string Of(Category category) => category switch
    {
        Category.System => T("System", "System"),
        Category.Browser => T("Browser", "Browsers"),
        Category.Application => T("Programme", "Programs"),
        Category.Developer => T("Entwickler", "Developer"),
        Category.Privacy => T("Datenschutz", "Privacy"),
        _ => T("Thix-Apps", "Thix apps"),
    };

    public static string Of(Risk risk) => risk == Risk.Caution ? T("Vorsicht", "Caution") : T("Sicher", "Safe");

    /// <summary>The badge before anything happens.</summary>
    public static string Of(Revertibility revertibility) => revertibility switch
    {
        Revertibility.Full => T("Rückgängig möglich", "Can be undone"),
        Revertibility.Partial => T("Teilweise", "Partial"),
        _ => T("Endgültig", "Permanent"),
    };

    public static string Of(CleanerAction action) => action switch
    {
        CleanerAction.Files => T("Dateien", "Files"),
        CleanerAction.RecycleBin => T("Papierkorb leeren", Machine.IsMacOS || Machine.IsLinux ? "Empty Trash" : "Empty Recycle Bin"),
        CleanerAction.BrowserCookies => T("Cookies", "Cookies"),
        CleanerAction.BrowserHistory => T("Verlauf", "History"),
        CleanerAction.FlushDns => T("DNS-Cache leeren", "Flush DNS cache"),
        CleanerAction.ClearClipboard => T("Zwischenablage leeren", "Clear clipboard"),
        _ => T("Registry-Werte", "Registry values"),
    };

    public static string Of(RunKind kind) => kind switch
    {
        RunKind.Clean => T("Reinigung", "Cleaning"),
        RunKind.Registry => T("Registry", "Registry"),
        RunKind.Leftovers => T("App-Reste", "App leftovers"),
        RunKind.Startup => T("Autostart", "Startup"),
        RunKind.Programs => T("Programme", "Programs"),
        RunKind.Duplicates => T("Duplikate", "Duplicates"),
        RunKind.Tweak => T("Tweaks", "Tweaks"),
        _ => T("Speicher", "Disk"),
    };

    public static string Of(RunTrigger trigger) => trigger switch
    {
        RunTrigger.Manual => T("Von Hand", "Manual"),
        RunTrigger.Schedule => T("Zeitplan", "Schedule"),
        RunTrigger.Tray => Machine.IsMacOS ? T("Menüleiste", "Menu bar") : T("Infobereich", "Notification area"),
        RunTrigger.CommandLine => T("Befehlszeile", "Command line"),
        _ => T("Zustandsprüfung", "Health check"),
    };

    public static string Of(BackupState state) => state switch
    {
        BackupState.Backed => T("Gesichert", "Backed up"),
        BackupState.Partial => T("Teilweise gesichert", "Partly backed up"),
        BackupState.None => T("Ohne Sicherung", "No backup"),
        BackupState.Expired => T("Sicherung abgelaufen", "Backup expired"),
        BackupState.Deleted => T("Sicherung gelöscht", "Backup deleted"),
        BackupState.Restored => T("Wiederhergestellt", "Restored"),
        _ => T("Teilweise wiederhergestellt", "Partly restored"),
    };

    public static string Of(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Running => T("Läuft", "Running"),
        RunOutcome.Completed => T("Abgeschlossen", "Completed"),
        RunOutcome.CompletedWithErrors => T("Mit Fehlern", "With errors"),
        _ => T("Abgebrochen", "Cancelled"),
    };

    public static string Of(RunItemKind kind) => kind switch
    {
        RunItemKind.File => T("Datei", "File"),
        RunItemKind.Folder => T("Ordner", "Folder"),
        RunItemKind.Files => T("Dateien", "Files"),
        RunItemKind.RegistryValue => T("Registry-Wert", "Registry value"),
        RunItemKind.RegistryKey => T("Registry-Schlüssel", "Registry key"),
        RunItemKind.StartupEntry => T("Autostart-Eintrag", "Startup entry"),
        RunItemKind.DatabaseRows => T("Datenbank-Einträge", "Database entries"),
        RunItemKind.Command => T("Befehl", "Command"),
        RunItemKind.Preference => T("Einstellung", "Setting"),
        _ => T("Programm", "Program"),
    };

    public static string Of(RunItemOutcome outcome) => outcome switch
    {
        RunItemOutcome.Removed => T("Entfernt", "Removed"),
        RunItemOutcome.Skipped => T("Übersprungen", "Skipped"),
        RunItemOutcome.Failed => T("Fehlgeschlagen", "Failed"),
        RunItemOutcome.Restored => T("Wiederhergestellt", "Restored"),
        _ => T("Nicht wiederhergestellt", "Not restored"),
    };

    public static string Of(BackupMode mode) => mode switch
    {
        BackupMode.All => T("Alles sichern", "Back up everything"),
        BackupMode.Important => T("Nur Wichtiges sichern", "Back up only what matters"),
        _ => T("Nichts sichern", "Back up nothing"),
    };

    /// <summary>The explanation of a backup mode (the settings).</summary>
    public static string Explain(BackupMode mode) => mode switch
    {
        BackupMode.All => T("Alles kommt zuerst in die Sicherung und lässt sich zurückholen.", "Everything goes into the backup first and can be brought back."),
        BackupMode.Important => T("Caches und temporäre Dateien entstehen von selbst neu und werden direkt entfernt; alles andere kommt in die Sicherung.",
            "Caches and temporary files are re-created on their own and are removed directly; everything else goes into the backup."),
        _ => T("Nichts kommt in die Sicherung – jede Reinigung ist endgültig.", "Nothing goes into the backup – every cleaning is permanent."),
    };

    public static string Of(BrowserCloseMode mode) => mode == BrowserCloseMode.Ask ? T("Nachfragen", "Ask") : T("Überspringen", "Skip");

    public static string Of(ExclusionKind kind) => kind switch
    {
        ExclusionKind.Folder => T("Ordner", "Folder"),
        ExclusionKind.File => T("Datei", "File"),
        _ => T("Muster", "Pattern"),
    };

    public static string Of(ScheduleKind kind) => kind switch
    {
        ScheduleKind.None => T("Kein Zeitplan", "No schedule"),
        ScheduleKind.AtLogin => T("Bei der Anmeldung", "At sign-in"),
        ScheduleKind.Daily => T("Täglich", "Daily"),
        _ => T("Wöchentlich", "Weekly"),
    };

    /// <summary>"Täglich um 07:00", "Sonntags um 10:00", "Bei der Anmeldung", "Kein Zeitplan".</summary>
    public static string Of(Schedule schedule) => schedule.Kind switch
    {
        ScheduleKind.Daily => F("Täglich um {0:t}", "Daily at {0:t}", schedule.Time),
        ScheduleKind.Weekly => F("{0}s um {1:t}", "{0}s at {1:t}", Of(schedule.Weekday), schedule.Time),
        _ => Of(schedule.Kind),
    };

    public static string Of(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => T("Montag", "Monday"),
        DayOfWeek.Tuesday => T("Dienstag", "Tuesday"),
        DayOfWeek.Wednesday => T("Mittwoch", "Wednesday"),
        DayOfWeek.Thursday => T("Donnerstag", "Thursday"),
        DayOfWeek.Friday => T("Freitag", "Friday"),
        DayOfWeek.Saturday => T("Samstag", "Saturday"),
        _ => T("Sonntag", "Sunday"),
    };

    public static string Of(RunSort sort) => sort switch
    {
        RunSort.Newest => T("Neueste zuerst", "Newest first"),
        RunSort.Oldest => T("Älteste zuerst", "Oldest first"),
        RunSort.Largest => T("Größte zuerst", "Largest first"),
        _ => T("Nach Art", "By kind"),
    };
}
