using System.Text;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// What "Verlauf" and the settings do with runs besides reading and reverting them: the protocol as lines (errors marked), "Protokoll
/// exportieren…" (a readable text file with the facts of the run and its protocol), and "Alle Sicherungen löschen". Every check is here: a run of
/// another device has no protocol and no backup on this one, an export is never written into a protected tree.
/// </summary>
public static class HistoryActions
{
    // the protocol (log.txt of a backup) is data and stays German in both languages: these are its words, not the UI's
    private static readonly string[] ErrorWords = ["Fehlgeschlagen:", "Nicht wiederhergestellt:"];

    /// <summary>Whether the run has a protocol on this device (a run of another device or one whose folder is gone has none).</summary>
    public static bool HasProtocol(Guid runId) => HistoryService.Protocol(runId).Length > 0;

    /// <summary>The protocol as lines; a line of a failure ("Fehlgeschlagen: …", "Nicht wiederhergestellt: …") is an error line.</summary>
    public static IReadOnlyList<LogLine> ProtocolLines(Guid runId)
    {
        var text = HistoryService.Protocol(runId);
        if (text.Length == 0)
        {
            return [];
        }

        return
        [
            .. text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n')
                .Select(line => new LogLine(null, line, IsErrorLine(line))),
        ];
    }

    /// <summary>"ThixCleaner-Protokoll-20261130-0900.txt": the name the save dialog suggests.</summary>
    public static string ExportFileName(CleanRun run) =>
        F("ThixCleaner-Protokoll-{0:yyyyMMdd-HHmm}.txt", "ThixCleaner-Log-{0:yyyyMMdd-HHmm}.txt", run.StartedAt.ToLocalTime());

    /// <summary>The text of an export: the facts of the run, then its protocol.</summary>
    public static string ExportText(Guid runId)
    {
        var run = HistoryService.Get(runId) ?? throw new BusinessException(T("Diesen Lauf gibt es nicht mehr.", "This run no longer exists."));
        AccessGuard.EnsureLocalRun(run);
        var protocol = HistoryService.Protocol(runId);
        if (protocol.Length == 0)
        {
            throw new BusinessException(T("Von diesem Lauf gibt es kein Protokoll mehr.", "There is no log of this run any more."));
        }

        var text = new StringBuilder();
        text.AppendLine(F("ThixCleaner – Protokoll: {0} vom {1}", "ThixCleaner – log: {0} of {1}", BackupService.KindWord(run.Kind), GermanText.Stamp(run.StartedAt)));
        text.AppendLine();
        if (run.ProfileName.Length > 0)
        {
            text.AppendLine(F("Profil:          {0}", "Profile:         {0}", run.ProfileName));
        }

        text.AppendLine(F("Gerät:           {0}", "Device:          {0}", run.DeviceName));
        text.AppendLine(F("Gestartet:       {0}", "Started:         {0}", GermanText.Stamp(run.StartedAt)));
        if (run.FinishedAt is { } finished)
        {
            text.AppendLine(F("Beendet:         {0}", "Finished:        {0}", GermanText.Stamp(finished)));
        }

        text.AppendLine(F("Ergebnis:        {0}", "Result:          {0}", run.Summary));
        text.AppendLine(F("Elemente:        {0} ({1} übersprungen, {2} fehlgeschlagen)", "Items:           {0} ({1} skipped, {2} failed)",
            GermanText.Count(run.ItemCount), GermanText.Count(run.SkippedCount), GermanText.Count(run.FailedCount)));
        text.AppendLine(F("Bereinigt:       {0}", "Cleaned:         {0}", GermanText.Size(run.RemovedBytes)));
        text.AppendLine(F("Sicherung:       {0}", "Backup:          {0}", BackupText(run)));
        text.AppendLine();
        text.AppendLine(new string('-', 100));
        text.AppendLine();
        text.Append(protocol.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        return text.ToString();
    }

    /// <summary>
    /// "Protokoll exportieren…": writes <see cref="ExportText"/> to <paramref name="path"/> (a file the person chose; an existing one is replaced –
    /// the save dialog asked). Never into a protected tree (the system, the programs, ThixCleaner's own data).
    /// </summary>
    public static string ExportProtocol(Guid runId, string path)
    {
        var target = path.Trim();
        if (!MachinePath.IsRooted(target) || MachinePath.HasRelativeSegments(target) || MachinePath.GetParent(target) is not { } folder)
        {
            throw new BusinessException(T("Bitte einen vollständigen Dateipfad angeben.", "Please enter a complete file path."));
        }

        if (SafetyGuard.CheckChosenFolder(folder) is { } refusal)
        {
            throw new BusinessException(F("Dorthin wird nichts geschrieben: {0}", "Nothing is written there: {0}", refusal));
        }

        var text = ExportText(runId);
        try
        {
            Machine.Files.WriteAllText(target, text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Das Protokoll konnte nicht gespeichert werden: {0}", "The log could not be saved: {0}", exception.Message.Trim()));
        }

        return target;
    }

    /// <summary>
    /// "Alle Sicherungen löschen": every backup of this device goes (the space is free at once; no run can be reverted any more). Never while a run or a
    /// revert of any ThixCleaner process is in progress (the lock of runs and reverts, taken once for all: <see cref="RunBusyException"/>). The number of
    /// runs and the bytes released.
    /// </summary>
    public static (int Runs, long Bytes) DeleteAllBackups()
    {
        using var work = BackupService.Exclusive("Sicherungen löschen");
        var runs = BackupService.LocalRuns().Where(RevertService.CanRevert).ToList();
        var bytes = 0L;
        var count = 0;
        foreach (var run in runs)
        {
            var deleted = BackupService.DeleteBackupHeld(run.Id);
            if (deleted.BackupState != BackupState.Deleted)
            {
                continue;
            }

            bytes += run.BackedUpBytes;
            count++;
        }

        return (count, bytes);
    }

    private static bool IsErrorLine(string line)
    {
        // "30.11.2026 09:00:00  Fehlgeschlagen: …": the words follow the time stamp
        var text = line.Length > 21 && line[19] == ' ' && line[20] == ' ' ? line[21..] : line;
        return ErrorWords.Any(word => text.StartsWith(word, StringComparison.Ordinal));
    }

    private static string BackupText(CleanRun run) => run.BackupState switch
    {
        BackupState.Backed => F("gesichert, {0} bis {1}", "backed up, {0} until {1}", GermanText.Size(run.BackedUpBytes), Expiry(run)),
        BackupState.Partial => F("teilweise gesichert, {0} bis {1}", "partly backed up, {0} until {1}", GermanText.Size(run.BackedUpBytes), Expiry(run)),
        BackupState.PartlyRestored => F("teilweise wiederhergestellt, {0} bis {1}", "partly restored, {0} until {1}", GermanText.Size(run.BackedUpBytes), Expiry(run)),
        BackupState.Restored => T("wiederhergestellt", "restored"),
        BackupState.Expired => T("abgelaufen", "expired"),
        BackupState.Deleted => T("gelöscht", "deleted"),
        _ => T("ohne Sicherung", "without backup"),
    };

    private static string Expiry(CleanRun run) => run.BackupExpiresAt is { } expiry ? GermanText.Stamp(expiry) : "–";
}
