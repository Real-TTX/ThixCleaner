using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The two areas of "Zustand prüfen" that other features know: Geschwindigkeit (the startup entries of <see cref="StartupService"/>) and Sicherheit
/// (the outdated programs of the last search of <see cref="SoftwareUpdateService"/>). Both only read: the startup entries are listed, the software
/// updates are those of the last "Nach Updates suchen" – the health check never starts winget, Homebrew or mas itself (that takes long and is the
/// page's job), so a machine that was never searched shows "Nicht geprüft" with the way to the page.
/// </summary>
public static partial class HealthCheckService
{
    /// <summary>How many names the line under a headline shows before "und n weitere".</summary>
    private const int NamesShown = 3;

    static partial void AddSpeed(HealthReport report, CancellationToken cancellationToken)
    {
        if (Machine.IsLinux)
        {
            return; // the desktop and the package manager look after it
        }

        StartupList list;
        try
        {
            list = StartupService.ListAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Warning($"The health check could not read the startup entries: {exception.Message}");
            report.Speed = new HealthSection(HealthArea.Speed, HealthState.NotChecked, T("Nicht geprüft", "Not checked"),
                T("Die Autostart-Einträge ließen sich nicht lesen.", "The startup entries could not be read."));
            return;
        }

        report.Speed = SpeedOf(list);
    }

    static partial void AddSecurity(HealthReport report, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Machine.IsLinux)
        {
            return; // the desktop and the package manager look after it
        }

        report.Security = SecurityOf(SoftwareUpdateService.LastCheck(), SoftwareUpdateService.Tools());
    }

    /// <summary>"Geschwindigkeit": what starts with the computer; worth a look when something heavy starts or an entry's program is gone.</summary>
    public static HealthSection SpeedOf(StartupList list)
    {
        var summary = StartupService.Summary(list.Entries);
        var heavy = list.Entries.Where(entry => entry is { IsEnabled: true, Impact: StartupImpact.High }).Select(entry => entry.Name).ToList();
        var missing = list.Entries.Where(entry => entry.IsProgramMissing).Select(entry => entry.Name).ToList();
        var detail = new List<string> { F("starten mit {0}", "start with {0}", Machine.IsWindows ? "Windows" : T("dem Mac", "the Mac")) };
        if (summary.HighImpact > 0)
        {
            detail.Add(F("{0} mit hoher Auswirkung", "{0} with high impact", GermanText.Count(summary.HighImpact)));
        }

        if (summary.MissingProgram > 0)
        {
            detail.Add(F("{0} ohne Programm", "{0} without a program", GermanText.Count(summary.MissingProgram)));
        }

        var lines = new List<string>();
        if (heavy.Count > 0)
        {
            lines.Add(F("Hohe Auswirkung: {0}", "High impact: {0}", Names(heavy)));
        }

        if (missing.Count > 0)
        {
            lines.Add(F("Programm fehlt: {0}", "Program missing: {0}", Names(missing)));
        }

        lines.AddRange(list.Notes);
        var state = summary.HighImpact > 0 || summary.MissingProgram > 0 ? HealthState.Attention : HealthState.Good;
        return new HealthSection(HealthArea.Speed, state, GermanText.Count(summary.Enabled, T("Programm", "program"), T("Programme", "programs")), string.Join(" · ", detail))
        {
            Count = summary.Enabled,
            Lines = lines,
        };
    }

    /// <summary>
    /// "Sicherheit": the outdated programs of the last search (null: never searched). Without the tool of this system (winget, Homebrew) there is
    /// nothing to search with.
    /// </summary>
    public static HealthSection SecurityOf(UpdateCheck? check, IReadOnlyList<UpdateToolState> tools)
    {
        if (check is null)
        {
            var missing = tools.Where(tool => tool is { IsOptional: false, IsAvailable: false }).ToList();
            return missing.Count > 0
                ? new HealthSection(HealthArea.Security, HealthState.NotChecked, T("Nicht verfügbar", "Not available"),
                    F("{0} ist nicht installiert – damit sucht ThixCleaner nach Updates.", "{0} is not installed – ThixCleaner searches for updates with it.",
                        string.Join(", ", missing.Select(tool => SoftwareUpdateService.Of(tool.Tool)))))
                : new HealthSection(HealthArea.Security, HealthState.NotChecked, T("Nicht geprüft", "Not checked"),
                    T("Noch nie nach Updates gesucht – das geht unter „Software-Updates“.", "Never searched for updates – you can do that under “Software updates”."));
        }

        // the date first: long program names must not hide when the list is from
        var outdated = check.Programs;
        var searched = F("Gesucht am {0}", "Searched on {0}", GermanText.Date(check.CheckedAt));
        var failed = check.Tools.Where(tool => tool.Failed).Select(tool => $"{SoftwareUpdateService.Of(tool.Tool)}: {tool.Note}").ToList();
        if (outdated.Count == 0)
        {
            return new HealthSection(HealthArea.Security, HealthState.Good, T("Aktuell", "Up to date"), F("{0}: keine veralteten Programme", "{0}: no outdated programs", searched))
            {
                Lines = failed,
            };
        }

        return new HealthSection(HealthArea.Security, HealthState.Attention, GermanText.Count(outdated.Count, "Update", "Updates"),
            $"{searched}: {Names([.. outdated.Select(program => program.Name)], shown: 2)}")
        {
            Count = outdated.Count,
            Lines = [.. outdated.Select(program => $"{program.Name}: {program.InstalledVersion} → {program.AvailableVersion}"), .. failed],
        };
    }

    /// <summary>"Teams, Discord, Steam und 2 weitere".</summary>
    private static string Names(IReadOnlyList<string> names, int shown = NamesShown) => names.Count <= shown
        ? string.Join(", ", names)
        : F("{0} und {1} weitere", "{0} and {1} more", string.Join(", ", names.Take(shown)), GermanText.Count(names.Count - shown));
}
