using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Zustand prüfen" (the overview): one analysis of the privacy cleaners (cookies, history, recent documents) and of the safe part of this device's
/// profile, read as four areas – Datenschutz (the traces found), Speicherplatz (what the safe part frees), Geschwindigkeit (the startup entries) and
/// Sicherheit (the outdated programs of the last search for updates; "Nicht geprüft" when there was none) – the last two in
/// HealthCheckService.Checks.cs. Nothing is changed. "Alles bereinigen" (<see cref="CleanAllAsync"/>) cleans the safe part: the cleaners
/// of the profile that are safe and can be reverted.
/// </summary>
public static partial class HealthCheckService
{
    /// <summary>The check in the background.</summary>
    public static Task<HealthReport> CheckAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Check(progress, cancellationToken));

    /// <summary>The check (read only).</summary>
    public static HealthReport Check(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var profile = ProfileService.ForThisDevice();
        var safe = ProfileService.CleanersOf(profile).Where(IsSafe).ToList();
        var privacy = CleanerCatalog.ForThisMachine().Where(IsPrivacy).ToList();
        var request = new ScanRequest
        {
            Cleaners = [.. safe.Concat(privacy).DistinctBy(cleaner => cleaner.Id)],
            ExcludePatterns = profile.ExcludePatterns,
            ProfileName = profile.Name,
        };
        var scan = ScanService.Scan(request, progress, cancellationToken);
        var report = new HealthReport
        {
            CheckedAt = AppClock.Now,
            Scan = scan,
            ProfileName = profile.Name,
            SafeCleanerIds = [.. safe.Select(cleaner => cleaner.Id)],
        };
        report.Privacy = PrivacyOf(scan.Only(privacy.Select(cleaner => cleaner.Id)));
        report.Space = SpaceOf(report.SafePart);
        AddSpeed(report, cancellationToken);
        AddSecurity(report, cancellationToken);
        return report;
    }

    /// <summary>"Alles bereinigen": the safe part of the profile, through one run (trigger "Zustandsprüfung").</summary>
    public static Task<CleanResult> CleanAllAsync(HealthReport report, CleanOptions? options = null, CancellationToken cancellationToken = default) =>
        CleanService.CleanAsync(report.SafePart, (options ?? new CleanOptions()) with { Trigger = RunTrigger.HealthCheck }, cancellationToken);

    /// <summary>"Geschwindigkeit": the startup entries (HealthCheckService.Checks.cs).</summary>
    static partial void AddSpeed(HealthReport report, CancellationToken cancellationToken);

    /// <summary>"Sicherheit": the outdated programs of the last search for updates (HealthCheckService.Checks.cs).</summary>
    static partial void AddSecurity(HealthReport report, CancellationToken cancellationToken);

    /// <summary>A cleaner of "Alles bereinigen": safe, revertible, files or the recycle bin.</summary>
    public static bool IsSafe(CleanerDefinition cleaner) =>
        cleaner.Risk == Risk.Safe && cleaner.Revertibility != Revertibility.None && cleaner.Action is CleanerAction.Files or CleanerAction.RecycleBin;

    /// <summary>A cleaner of the privacy area: cookies, history, recent documents.</summary>
    public static bool IsPrivacy(CleanerDefinition cleaner) =>
        cleaner.Action is CleanerAction.BrowserCookies or CleanerAction.BrowserHistory
        || cleaner.Category == Category.Privacy && cleaner.Action == CleanerAction.Files;

    private static HealthSection PrivacyOf(ScanResult scan)
    {
        int cookies = 0, history = 0, recent = 0, kept = 0;
        var lines = new List<string>();
        var running = new List<string>();
        foreach (var group in scan.Findings.GroupBy(finding => finding.Cleaner.Group))
        {
            var groupCookies = group.Where(finding => finding.Cleaner.Action == CleanerAction.BrowserCookies).Sum(finding => finding.Entries);
            var groupHistory = group.Where(finding => finding.Cleaner.Action == CleanerAction.BrowserHistory).Sum(finding => finding.Entries);
            var groupRecent = group.Where(finding => finding.Cleaner.Action == CleanerAction.Files).Sum(finding => finding.Files);
            cookies += groupCookies;
            history += groupHistory;
            recent += groupRecent;
            kept += group.Where(finding => finding.Cleaner.Action == CleanerAction.BrowserCookies).Sum(finding => finding.Kept);
            if (group.FirstOrDefault(finding => finding.State == FindingState.Blocked) is { } blocked && groupCookies + groupHistory == 0)
            {
                running.Add(blocked.Cleaner.Group);
            }

            var parts = new List<string>();
            if (groupCookies > 0)
            {
                parts.Add(GermanText.Count(groupCookies, "Cookie", "Cookies"));
            }

            if (groupHistory > 0)
            {
                parts.Add(GermanText.Count(groupHistory, "Eintrag", "Einträge") + " im Verlauf");
            }

            if (groupRecent > 0)
            {
                parts.Add(GermanText.Count(groupRecent, "zuletzt benutztes Objekt", "zuletzt benutzte Objekte"));
            }

            if (parts.Count > 0)
            {
                lines.Add($"{group.Key}: {string.Join(", ", parts)}");
            }
        }

        lines.AddRange(running.Select(name => $"{name} läuft – nicht gezählt"));
        var total = cookies + history + recent;
        var detail = new List<string>();
        if (cookies > 0)
        {
            detail.Add(GermanText.Count(cookies, "Cookie", "Cookies") + (kept > 0 ? $" ({GermanText.Count(kept)} behalten)" : ""));
        }

        if (history > 0)
        {
            detail.Add(GermanText.Count(history, "Eintrag", "Einträge") + " im Verlauf");
        }

        if (recent > 0)
        {
            detail.Add(GermanText.Count(recent, "zuletzt benutztes Objekt", "zuletzt benutzte Objekte"));
        }

        return new HealthSection(HealthArea.Privacy, total > 0 ? HealthState.Attention : HealthState.Good,
            total > 0 ? GermanText.Count(total, "Spur", "Spuren") : "Keine Spuren",
            detail.Count > 0 ? string.Join(" · ", detail) : running.Count > 0 ? $"{string.Join(", ", running)} läuft – nicht gezählt" : "Cookies, Verlauf und zuletzt benutzte Dokumente sind leer.")
        {
            Count = total,
            Lines = lines,
        };
    }

    private static HealthSection SpaceOf(ScanResult scan)
    {
        var bytes = scan.TotalBytes;
        var threshold = SettingsService.Get().SmartCleaningThresholdMegabytes * 1024L * 1024;
        var largest = scan.Findings.Where(finding => finding.Bytes > 0).OrderByDescending(finding => finding.Bytes).ToList();
        var names = largest.Take(3).Select(finding => finding.Cleaner.Group == "Windows" || finding.Cleaner.Group == "macOS" ? finding.Cleaner.Name : finding.Cleaner.Group)
            .Distinct().ToList();
        var detail = largest.Count == 0 ? "Nichts, was sich sicher entfernen ließe."
            : largest.Count > names.Count ? $"{string.Join(", ", names)} und {GermanText.Count(largest.Count - names.Count, "weiterer Bereich", "weitere Bereiche")}"
            : string.Join(", ", names);
        return new HealthSection(HealthArea.Space, bytes >= threshold ? HealthState.Attention : HealthState.Good, GermanText.Size(bytes), detail)
        {
            Bytes = bytes,
            Count = scan.TotalFiles,
            Lines = [.. largest.Select(finding => $"{finding.Cleaner.Group} – {finding.Cleaner.Name}: {GermanText.Size(finding.Bytes)}")],
        };
    }
}
