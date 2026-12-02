using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// What a clean did (the end of "Reinigen" and of "Alles bereinigen"): how much went, how long it lies in the backup, the counts, and what was
/// skipped or failed with the reason. The buttons ("Rückgängig machen", "Im Verlauf ansehen") belong to the page below it.
/// </summary>
public sealed class CleanResultView : Border
{
    public CleanResultView(CleanRun run, IReadOnlyList<RunItem> items)
    {
        Run = run;
        this.Themed("MatCard");
        Padding = new Thickness(28, 24);
        VerticalAlignment = VerticalAlignment.Top;
        var failed = items.Count(item => item.Outcome == RunItemOutcome.Failed);
        var cancelled = run.Outcome == RunOutcome.Cancelled;
        var mark = new MatIcon
        {
            Icon = failed > 0 || cancelled ? "alert" : "check-circle",
            Size = 34,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 18, 0),
        }.Use(MatIcon.ForegroundProperty, failed > 0 || cancelled ? "Mat.WarningText" : "Mat.SuccessText");
        Headline = new TextBlock
        {
            Text = cancelled ? "Abgebrochen" : run.RemovedBytes > 0 ? $"{Ui.FormatSize(run.RemovedBytes)} bereinigt" : items.Any(item => item.Outcome == RunItemOutcome.Removed) ? "Bereinigt" : "Nichts entfernt",
            FontSize = 26,
            FontWeight = FontWeight.SemiBold,
        };
        var backup = new TextBlock { Text = BackupSentence(run), Margin = new Thickness(0, 4, 0, 0) }.Themed("MatText.Muted");
        var head = new DockPanel { Children = { mark, new StackPanel { Children = { Headline, backup } } } };
        DockPanel.SetDock(mark, Dock.Left);

        var removed = items.Count(item => item.Outcome == RunItemOutcome.Removed);
        var skipped = items.Where(item => item.Outcome == RunItemOutcome.Skipped && item.Message != "Nichts zu entfernen.").ToList();
        var facts = new MatFacts
        {
            Facts =
            [
                new MatFact("Entfernt", Texts.Count(removed, "Element", "Elemente")),
                new MatFact("Übersprungen", skipped.Count == 0 ? "nichts" : Texts.Count(skipped.Count, "Element", "Elemente")),
                new MatFact("Fehlgeschlagen", failed == 0 ? "nichts" : Texts.Count(failed, "Element", "Elemente")),
                new MatFact("Profil", run.ProfileName.Length > 0 ? run.ProfileName : "Eigene Auswahl"),
                new MatFact("Gestartet", $"{Ui.FormatDateTime(run.StartedAt)} · {Texts.Of(run.Trigger)}"),
            ],
            Margin = new Thickness(52, 20, 0, 0),
            LabelWidth = 150,
        };

        var body = new StackPanel { Children = { head, facts } };
        var problems = items.Where(item => item.Outcome == RunItemOutcome.Failed).Concat(skipped).Take(6).ToList();
        if (problems.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "Nicht bereinigt", FontWeight = FontWeight.SemiBold, Margin = new Thickness(52, 22, 0, 8) });
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(52, 0, 0, 0) };
            foreach (var item in problems)
            {
                var line = new StackPanel { Spacing = 1 };
                line.Children.Add(new TextBlock { Text = ShortPlace(item.Location), TextTrimming = TextTrimming.CharacterEllipsis });
                line.Children.Add(new TextBlock { Text = item.Message, FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted"));
                ToolTip.SetTip(line, item.Location);
                list.Children.Add(line);
            }

            var more = failed + skipped.Count - problems.Count;
            if (more > 0)
            {
                list.Children.Add(new TextBlock { Text = $"… und {Texts.Count(more, "weiteres", "weitere")} – alle im Verlauf." }.Themed("MatText.Muted"));
            }

            body.Children.Add(list);
        }

        Child = body;
        AutomationProperties.SetName(this, $"{Headline.Text}. {backup.Text}");
    }

    public CleanRun Run { get; }

    public TextBlock Headline { get; }

    /// <summary>"1,8 GB liegen bis Mittwoch, 9.12. in der Sicherung – du kannst alles zurückholen." / "Ohne Sicherung …".</summary>
    private static string BackupSentence(CleanRun run)
    {
        if (run.HasBackup && run.BackupExpiresAt is { } expiry)
        {
            var date = expiry.ToLocalTime().ToString("dddd, d.M.", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
            return run.BackupState == BackupState.Backed
                ? $"Alles liegt bis {date} in der Sicherung – du kannst es zurückholen."
                : $"{Ui.FormatSize(run.BackedUpBytes)} liegen bis {date} in der Sicherung; der Rest (Caches, Befehle) war ohne Sicherung.";
        }

        return run.BackupState switch
        {
            BackupState.Restored => "Alles wurde wiederhergestellt.",
            BackupState.PartlyRestored => "Ein Teil wurde wiederhergestellt.",
            _ => "Ohne Sicherung – das lässt sich nicht zurückholen.",
        };
    }

    /// <summary>The end of a long path ("…\User Data\Default\Network\Cookies").</summary>
    private static string ShortPlace(string location)
    {
        var separator = location.Contains('\\') ? "\\" : "/";
        var parts = location.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 4 ? location : "…" + separator + string.Join(separator, parts[^3..]);
    }
}

/// <summary>An analysis or a clean in progress: what it does, a bar (determinate while the places are counted), the place and what it found so far.</summary>
public sealed class CleanProgressView : Border
{
    private readonly TextBlock _title = new() { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 14, 0, 10) };
    private readonly TextBlock _place = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _found = new();

    public CleanProgressView()
    {
        this.Themed("MatCard");
        Padding = new Thickness(28, 24);
        VerticalAlignment = VerticalAlignment.Top;
        _bar.Themed("MatProgress");
        _place.Themed("MatText.Muted");
        _place.TextWrapping = TextWrapping.NoWrap;
        _found.Themed("MatText.Muted");
        Child = new StackPanel { Children = { _title, _bar, _place, _found } };
    }

    public string Title => _title.Text ?? "";

    public void Start(string title)
    {
        _title.Text = title;
        _bar.IsIndeterminate = true;
        _place.Text = "";
        _found.Text = "";
        AutomationProperties.SetName(this, title);
    }

    /// <summary>The analysis: the cleaner and place, the files and bytes so far, the places done.</summary>
    public void Show(ScanProgress progress)
    {
        _bar.IsIndeterminate = progress.Total == 0;
        _bar.Value = progress.Total == 0 ? 0 : (double)progress.Done / progress.Total;
        _place.Text = progress.Cleaner.Length > 0 ? $"{progress.Cleaner} · {progress.Location}" : "";
        _found.Text = progress.Files > 0 ? $"{Texts.Count(progress.Files, "Datei", "Dateien")} · {Ui.FormatSize(progress.Bytes)} gefunden" : "";
    }

    /// <summary>The clean: the place and what went so far.</summary>
    public void Show(RunProgress progress)
    {
        _bar.IsIndeterminate = true;
        _place.Text = progress.Location;
        _found.Text = progress.Files > 0 ? $"{Texts.Count(progress.Files, "Datei", "Dateien")} · {Ui.FormatSize(progress.Bytes)}" : "";
    }
}
