using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// "Registry" (Windows only, docs/DESIGN.md › UI 3): "Nach Problemen suchen" reads the registry and the shortcuts (RegistryScanService, nothing is
/// changed), the problems stand in a table grouped by their kind with check boxes (the safe ones chosen, "Vorsicht" not), with the toolbar above
/// (search, kind, risk, sort) and the actions below ("Ausgewählte beheben", "Alle auswählen", "Keine auswählen", "Erneut suchen"). The
/// confirmation tells how many, what goes into the backup and whether Windows will ask for administrator rights; the result offers
/// "Rückgängig machen" and "Im Verlauf ansehen". Every change goes through RegistryFixService (one run, backup, policies).
/// </summary>
public sealed class RegistryPage : UserControl, IPage
{
    public const string Heading = "Registry";

    public const string Intro = "Verwaiste Einträge finden und beheben: fehlende DLLs, ungültige Programmpfade, alte Deinstallations- und Autostart-Einträge, " +
                                "ungenutzte Dateiendungen und defekte Verknüpfungen. Bevor etwas geändert wird, kommt es – wie unter „Reinigung & Sicherung“ " +
                                "eingestellt – in die Sicherung (Schnappschuss und registry.reg); im Verlauf lässt sich das rückgängig machen, solange " +
                                "die Sicherung da ist.";

    public const string EmptyText = "Noch keine Prüfung. „Nach Problemen suchen“ liest die Registry und die Verknüpfungen – geändert wird dabei nichts.";

    public const string NothingFoundText = "Keine Probleme gefunden – die Registry ist in Ordnung.";

    private static readonly string[] RiskFilters = ["Jedes Risiko", "Nur sichere", "Nur Vorsicht"];

    private static readonly string[] Sorts = ["Name A–Z", "Ort A–Z", "Vorsicht zuerst"];

    private readonly ListToolbar _toolbar;
    private readonly ComboBox _riskFilter = new() { MinWidth = 150, ItemsSource = RiskFilters, SelectedIndex = 0 };
    private readonly TextBlock _count = new();
    private readonly InfoBar _message = new();
    private readonly DataTable _table;
    private readonly Control _empty = PageLayout.EmptyState("registry", EmptyText);
    private readonly Control _nothing = PageLayout.EmptyState("check-circle", NothingFoundText);
    private readonly ProgressPanel _progress = new();
    private readonly ScrollViewer _cardHost = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly ActionBar _actions = new();
    private readonly Dictionary<string, CheckBox> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _scan = PageLayout.Primary("search", "Nach Problemen suchen");
    private readonly Button _cancel = PageLayout.Button("x", "Abbrechen");
    private readonly Button _fix = PageLayout.Primary("wrench", "Ausgewählte beheben");
    private readonly Button _selectAll = PageLayout.Button("check-square", "Alle auswählen");
    private readonly Button _selectNone = PageLayout.Button("minus", "Keine auswählen");
    private readonly Button _rescan = PageLayout.Button("refresh", "Erneut suchen");
    private readonly Button _confirm = PageLayout.Primary("wrench", "Jetzt beheben");
    private readonly Button _withoutBackup = ReviewSteps.WithoutBackupButton();
    private readonly Button _back = PageLayout.Back();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();

    private IReadOnlyList<RegistryIssue> _issues = [];
    private Step _step = Step.Start;
    private CancellationTokenSource? _work;
    private BackupPlan? _plan;
    private CleanRun? _run;

    public RegistryPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _toolbar = new ListToolbar("Name, Ort oder Grund suchen", ["Alle Bereiche", .. RegistryScanService.Types.Select(Texts.PluralOf)], Sorts);
        AutomationProperties.SetName(_riskFilter, "Risiko");
        ToolTip.SetTip(_riskFilter, "Risiko");
        _toolbar.AddExtra(_riskFilter);
        // the two filters side by side, the sort after them
        _toolbar.Children.Remove(_riskFilter);
        _toolbar.Children.Insert(_toolbar.Children.IndexOf(_toolbar.Filter!) + 1, _riskFilter);
        _riskFilter.SelectionChanged += (_, _) => _toolbar.RaiseChanged();
        _toolbar.Changed += (_, _) => Fill();

        _table = new DataTable(
        [
            new TableColumn("", new GridLength(34), item => CheckOf((RegistryIssue)item)),
            new TableColumn("Problem", new GridLength(2.2, GridUnitType.Star), item => ProblemCell((RegistryIssue)item)),
            new TableColumn("Ort", new GridLength(3, GridUnitType.Star), item => PlaceCell((RegistryIssue)item)),
            new TableColumn("Risiko", new GridLength(110), item => RiskCell((RegistryIssue)item)),
            new TableColumn("Rechte", new GridLength(130), item => RightsCell((RegistryIssue)item)),
        ], "Probleme der Registry")
        {
            KeyOf = item => item is RegistryIssue issue ? issue.Id : item,
            EmptyText = "Nichts passt zur Suche oder zum Filter.",
        };
        _table.RowActivated += (_, item) =>
        {
            if (item is RegistryIssue issue && _checks.TryGetValue(issue.Id, out var box) && box.IsEnabled)
            {
                box.IsChecked = box.IsChecked != true;
            }
        };

        _scan.Click += (_, _) => _ = ScanAsync();
        _rescan.Click += (_, _) => _ = ScanAsync();
        _cancel.Click += (_, _) => _work?.Cancel();
        _fix.Click += (_, _) => ShowConfirmation();
        _selectAll.Click += (_, _) => Choose(all: true);
        _selectNone.Click += (_, _) => Choose(all: false);
        _confirm.Click += (_, _) => _ = FixAsync(allowWithoutBackup: false);
        _withoutBackup.Click += (_, _) => _ = FixAsync(allowWithoutBackup: true);
        _back.Click += (_, _) => Show(Step.Results);
        _undo.Click += (_, _) => _ = UndoAsync();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _run);
        _actions.Children.AddRange([_scan, _fix, _selectAll, _selectNone, _confirm, _withoutBackup, _back, _rescan, _history, _undo, _cancel]);

        var body = new Grid { Children = { _empty, _nothing, _progress, _table, _cardHost } };
        Content = PageLayout.List(Heading, Intro, _toolbar, _message, body, _actions, _count);
        Show(Step.Start);
        ShowPolicy();
    }

    private enum Step
    {
        Start,
        Scanning,
        Results,
        Confirm,
        Fixing,
        Done,
    }

    /// <summary>The problems of the last scan (tests).</summary>
    public IReadOnlyList<RegistryIssue> Issues => _issues;

    /// <summary>The ids of the chosen problems (tests).</summary>
    public IReadOnlyCollection<string> Chosen => _chosen;

    /// <summary>The run of the last fix (tests).</summary>
    public CleanRun? LastRun => _run;

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public Button ScanButton => _scan;

    public Button FixButton => _fix;

    public Button ConfirmButton => _confirm;

    public Button UndoButton => _undo;

    /// <summary>Whether a scan or a fix is running (tests wait for it).</summary>
    public bool IsBusy => _step is Step.Scanning or Step.Fixing || _work is not null;

    /// <summary>The pictures: the problems of the demo computer, and the confirmation of the chosen ones (on a Mac: the Windows demo computer).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-registry", window =>
        {
            window.Show(Section.Registry);
            window.RegistryPage.ShowResults(RegistryScanService.Scan());
        }),
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-registry-confirm", window =>
        {
            window.Show(Section.Registry);
            window.RegistryPage.ShowResults(RegistryScanService.Scan());
            window.RegistryPage.ShowConfirmation();
        }, leave: window => window.RegistryPage.Show(Step.Results)),
    ];

    /// <summary>The page is shown (again): the policies and the backup mode of now; the problems stay until the next scan.</summary>
    public void Refresh()
    {
        ShowPolicy();
        Show(_step);
        if (_step == Step.Results)
        {
            Fill();
        }
    }

    /// <summary>Shows the problems of a scan: the ones known from before keep their choice, new safe ones are chosen, "Vorsicht" is not.</summary>
    internal void ShowResults(IReadOnlyList<RegistryIssue> issues)
    {
        _issues = issues;
        var ids = issues.Select(issue => issue.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _chosen.IntersectWith(ids);
        foreach (var issue in issues)
        {
            if (_known.Add(issue.Id) && issue.Risk == Risk.Safe)
            {
                _chosen.Add(issue.Id);
            }
        }

        Show(Step.Results);
        Fill();
    }

    /// <summary>"Ausgewählte beheben": the confirmation with what will change, the backup and the prompt for administrator rights.</summary>
    internal void ShowConfirmation()
    {
        var chosen = ChosenIssues();
        if (chosen.Count == 0)
        {
            _message.Show("Bitte zuerst die Probleme auswählen, die behoben werden sollen.", InfoSeverity.Info);
            return;
        }

        _plan = RegistryFixService.Plan(chosen);
        var facts = chosen.GroupBy(issue => issue.Type).OrderBy(group => group.Key)
            .Select(group => new MatFact(Texts.PluralOf(group.Key), Texts.Count(group.Count(), "Eintrag", "Einträge")));
        var notes = new List<Control> { BackupNote(_plan) };
        var elevated = RegistryFixService.NeedingElevation(chosen);
        if (elevated > 0)
        {
            notes.Add(ReviewSteps.Note("lock", "Mat.AccentText", "Administratorrechte",
                $"{Texts.Count(elevated, "Eintrag liegt", "Einträge liegen")} in HKEY_LOCAL_MACHINE oder im Startmenü aller Benutzer – Windows fragt gleich einmal nach."));
        }

        var careful = chosen.Count(issue => issue.Risk == Risk.Caution);
        if (careful > 0)
        {
            notes.Add(ReviewSteps.Note("alert", "Mat.WarningText", "Vorsicht",
                $"{Texts.Count(careful, "ausgewählter Eintrag ist", "ausgewählte Einträge sind")} als „Vorsicht“ markiert – nur beheben, wenn das Programm wirklich weg ist."));
        }

        _cardHost.Content = ReviewSteps.Card("wrench", "Mat.AccentText", $"{Texts.Problems(chosen.Count)} beheben",
            "Diese Einträge werden entfernt. Nichts davon gehört zu einem Programm, das noch da ist.",
            ReviewSteps.Facts(facts), ReviewSteps.Notes([.. notes]));
        Show(Step.Confirm);
    }

    private static Control BackupNote(BackupPlan plan)
    {
        var until = AppClock.Now.AddDays(SettingsService.Get().BackupRetentionDays);
        if (plan.IsFinal)
        {
            return ReviewSteps.Note("alert", "Mat.WarningText", "Endgültig",
                "„Nichts sichern“ ist eingestellt – was jetzt entfernt wird, lässt sich nicht zurückholen.");
        }

        if (plan.NeedsDecision)
        {
            return ReviewSteps.Note("alert", "Mat.WarningText", ReviewSteps.OverLimitTitle(plan),
                ReviewSteps.OverLimitNote(plan));
        }

        return ReviewSteps.Note("shield", "Mat.SuccessText", "Sicherung",
            $"Jeder Wert und Schlüssel kommt vorher als Schnappschuss und in registry.reg in die Sicherung, jede Verknüpfung als Datei – bis {Texts.Until(until)} " +
            "lässt sich alles rückgängig machen.");
    }

    private async Task ScanAsync()
    {
        if (_work is not null)
        {
            return;
        }

        _work = new CancellationTokenSource();
        var token = _work.Token;
        _message.Hide();
        _progress.Show("registry", "Suche nach Problemen …", "");
        Show(Step.Scanning);
        var progress = new Progress<RegistryIssueType>(type => _progress.Step = Texts.PluralOf(type));
        try
        {
            var issues = await Task.Run(() => RegistryScanService.Scan(progress, token), token);
            _work = null;
            ShowResults(issues);
            if (issues.Count == 0)
            {
                _message.Show(NothingFoundText, InfoSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            _work = null;
            Show(_issues.Count > 0 ? Step.Results : Step.Start);
        }
        catch (Exception exception)
        {
            _work = null;
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Start);
        }
    }

    private async Task FixAsync(bool allowWithoutBackup)
    {
        var chosen = ChosenIssues();
        if (_work is not null || chosen.Count == 0)
        {
            return;
        }

        _work = new CancellationTokenSource();
        var plan = _plan;
        _progress.Show("wrench", $"Behebe {Texts.Problems(chosen.Count)} …", plan is { IsFinal: true } ? "Endgültig – ohne Sicherung." : "Erst in die Sicherung, dann entfernen.");
        Show(Step.Fixing);
        try
        {
            _run = await Task.Run(() => RegistryFixService.FixAsync(chosen, plan, allowWithoutBackup));
            _work = null;
            ShowDone(_run);
        }
        catch (Exception exception)
        {
            _work = null;
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Results);
        }
    }

    private void ShowDone(CleanRun run)
    {
        var items = HistoryService.Items(run.Id);
        var fixedCount = items.Count(item => item.Outcome == RunItemOutcome.Removed);
        var skipped = items.Where(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed).ToList();
        var title = fixedCount == 0 ? "Nichts behoben" : $"{Texts.Problems(fixedCount)} behoben";
        // by the run's backup state: "Alles" only when all of it is in the backup
        var subtitle = run.BackupState == BackupState.Backed && run.BackupExpiresAt is { } expiry
            ? $"Alles liegt in der Sicherung bis {Texts.Until(expiry)} – „Rückgängig machen“ stellt jeden Wert, Schlüssel und jede Verknüpfung wieder her."
            : run.HasBackup ? Texts.BackupSentence(run)
            : fixedCount > 0 ? "Ohne Sicherung entfernt – das lässt sich nicht rückgängig machen." : "Es wurde nichts geändert.";
        var content = new List<Control>();
        if (skipped.Count > 0)
        {
            var lines = skipped.Take(5).Select(item => ReviewSteps.Note("info", "Mat.TextMuted", ShortPlace(item.Location), item.Message)).ToList();
            if (skipped.Count > 5)
            {
                lines.Add(new TextBlock { Text = $"… und {skipped.Count - 5} weitere (im Verlauf)." }.Themed("MatText.Muted"));
            }

            content.Add(ReviewSteps.Notes([new TextBlock { Text = $"{Texts.Count(skipped.Count, "Eintrag", "Einträge")} übersprungen", FontWeight = Avalonia.Media.FontWeight.SemiBold }, .. lines]));
        }

        _cardHost.Content = ReviewSteps.Card(fixedCount > 0 ? "check-circle" : "info", fixedCount > 0 ? "Mat.SuccessText" : "Mat.TextMuted", title, subtitle, [.. content]);
        _undo.IsVisible = run.HasBackup;
        Show(Step.Done);
    }

    private async Task UndoAsync()
    {
        if (_run is not { } run || _work is not null)
        {
            return;
        }

        _work = new CancellationTokenSource();
        _progress.Show("restore", "Stelle wieder her …", "Werte, Schlüssel und Verknüpfungen kommen zurück.");
        Show(Step.Fixing);
        try
        {
            var result = await RegistryFixService.RevertAsync(run.Id);
            _work = null;
            _run = null;
            await ScanAsync();
            _message.Show(result.Failed == 0
                    ? $"{Texts.Count(result.Restored, "Eintrag", "Einträge")} wiederhergestellt."
                    : $"{Texts.Count(result.Restored, "Eintrag", "Einträge")} wiederhergestellt, {result.Failed} nicht – die Gründe stehen im Verlauf.",
                result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (Exception exception)
        {
            _work = null;
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Done);
        }
    }

    /// <summary>The table again: the problems that match the toolbar, grouped by their kind.</summary>
    private void Fill()
    {
        var typeIndex = _toolbar.FilterIndex;
        var risk = _riskFilter.SelectedIndex;
        var shown = _issues
            .Where(issue => typeIndex == 0 || issue.Type == RegistryScanService.Types[typeIndex - 1])
            .Where(issue => risk == 0 || (risk == 1 ? issue.Risk == Risk.Safe : issue.Risk == Risk.Caution))
            .Where(issue => _toolbar.Matches(issue.Name, issue.Location, issue.Target, issue.Reason))
            .ToList();
        IEnumerable<RegistryIssue> Sorted(IEnumerable<RegistryIssue> group) => _toolbar.SortIndex switch
        {
            1 => group.OrderBy(issue => issue.Location, StringComparer.OrdinalIgnoreCase),
            2 => group.OrderByDescending(issue => issue.Risk).ThenBy(issue => issue.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => group.OrderBy(issue => issue.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        var rows = new List<object>();
        foreach (var group in shown.GroupBy(issue => issue.Type).OrderBy(group => group.Key))
        {
            var admin = group.Any(issue => issue.RequiresAdmin) ? " · Administratorrechte" : "";
            rows.Add(new TableGroup(group.Key.ToString(), Texts.PluralOf(group.Key), $"{Texts.Count(group.Count(), "Eintrag", "Einträge")}{admin}", Texts.IconOf(group.Key)));
            rows.AddRange(Sorted(group));
        }

        _checks.Clear();
        _table.Items = rows;
        UpdateCount();
    }

    private void Choose(bool all)
    {
        foreach (var issue in _table.Items.OfType<RegistryIssue>())
        {
            if (all)
            {
                _chosen.Add(issue.Id);
            }
            else
            {
                _chosen.Remove(issue.Id);
            }
        }

        Fill();
    }

    private List<RegistryIssue> ChosenIssues() => [.. _issues.Where(issue => _chosen.Contains(issue.Id))];

    private void UpdateCount()
    {
        _count.Text = _issues.Count == 0 ? "" : $"{Texts.Problems(_issues.Count)} · {Ui.FormatCount(_chosen.Count)} ausgewählt";
        _fix.IsEnabled = _chosen.Count > 0;
    }

    private void Show(Step step)
    {
        _step = step;
        var canFix = AccessGuard.CanFixRegistry;
        var hasIssues = _issues.Count > 0;
        _toolbar.IsVisible = step == Step.Results && hasIssues;
        _count.IsVisible = step == Step.Results;
        _empty.IsVisible = step == Step.Start;
        _nothing.IsVisible = step == Step.Results && !hasIssues;
        _progress.IsVisible = step is Step.Scanning or Step.Fixing;
        _table.IsVisible = step == Step.Results && hasIssues;
        _cardHost.IsVisible = step is Step.Confirm or Step.Done;
        _scan.IsVisible = step == Step.Start;
        _cancel.IsVisible = step == Step.Scanning;
        _fix.IsVisible = _selectAll.IsVisible = _selectNone.IsVisible = step == Step.Results && hasIssues && canFix;
        _rescan.IsVisible = step is Step.Results or Step.Done;
        _confirm.IsVisible = step == Step.Confirm && _plan is { NeedsDecision: false };
        _withoutBackup.IsVisible = step == Step.Confirm && _plan is { NeedsDecision: true } && AccessGuard.CanRemoveWithoutBackup;
        _back.IsVisible = step == Step.Confirm;
        ((IconLabel)_back.Content!).Text = _plan is { NeedsDecision: true } ? "Abbrechen" : "Zurück";
        _undo.IsVisible = step == Step.Done && _run is { HasBackup: true };
        _history.IsVisible = step == Step.Done;
        if (step == Step.Results)
        {
            UpdateCount();
        }
    }

    private void ShowPolicy()
    {
        if (!Machine.IsWindows)
        {
            _message.Show("Die Registry gibt es nur unter Windows.", InfoSeverity.Info);
            _scan.IsEnabled = false;
            return;
        }

        _scan.IsEnabled = true;
        if (!AccessGuard.CanFixRegistry)
        {
            _message.Show("Ein Administrator hat die Registry-Reinigung abgeschaltet (Richtlinie DisableRegistryCleaner) – die Suche zeigt nur, was sie findet.",
                InfoSeverity.Warning);
        }
        else if (AccessGuard.EffectiveBackupMode == BackupMode.None)
        {
            _message.Show("„Nichts sichern“ ist eingestellt: was hier behoben wird, ist endgültig.", InfoSeverity.Warning);
        }
    }

    // ---- Cells ----------------------------------------------------------------------------------------------------

    private CheckBox CheckOf(RegistryIssue issue)
    {
        var box = ReviewSteps.Check(_chosen.Contains(issue.Id), AccessGuard.CanFixRegistry, $"{issue.Name} auswählen", isChecked =>
        {
            if (isChecked)
            {
                _chosen.Add(issue.Id);
            }
            else
            {
                _chosen.Remove(issue.Id);
            }

            UpdateCount();
        });
        _checks[issue.Id] = box;
        return box;
    }

    private static Control ProblemCell(RegistryIssue issue)
    {
        var cell = ReviewSteps.TwoLines(issue.Name, issue.Reason);
        ToolTip.SetTip(cell, $"{Texts.Of(issue.Type)} – {issue.Name}\n{issue.Reason}");
        return cell;
    }

    /// <summary>Where it is (the key, the value when it is a name, the file – the middle of a long one left out) and what it points to.</summary>
    private static Control PlaceCell(RegistryIssue issue)
    {
        var place = issue.Fix switch
        {
            RegistryFix.RemoveFile => ReviewSteps.Shorten(issue.Path, tail: 3),
            RegistryFix.RemoveValue when issue.ValueName.Length > 0 && !issue.ValueName.Contains('\\') => $"{ReviewSteps.Shorten(issue.Key)} › {issue.ValueName}",
            _ => ReviewSteps.Shorten(issue.Key),
        };
        var cell = ReviewSteps.TwoLines(place, issue.Target.Length > 0 ? $"→ {issue.Target}" : "", strong: false);
        ToolTip.SetTip(cell, issue.Target.Length > 0 ? $"{issue.Location}\n→ {issue.Target}" : issue.Location);
        return cell;
    }

    private static Control RiskCell(RegistryIssue issue) => issue.Risk == Risk.Caution
        ? new StatePill().Show(Texts.Of(Risk.Caution), "Mat.Warning")
        : new StatePill().Show(Texts.Of(Risk.Safe), "Mat.Success");

    private static Control RightsCell(RegistryIssue issue)
    {
        if (!issue.RequiresAdmin)
        {
            return new TextBlock { Text = "Benutzer" }.Themed("MatText.Muted");
        }

        var label = new IconLabel { Icon = "lock", Text = "Administrator", IconSize = 14, Spacing = 6 };
        ToolTip.SetTip(label, "Windows fragt beim Beheben nach Administratorrechten.");
        return label;
    }

    /// <summary>The end of a long registry path or file path ("…\App Paths\gone.exe").</summary>
    private static string ShortPlace(string location)
    {
        var parts = location.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 3 ? location : "…\\" + string.Join('\\', parts[^2..]);
    }
}
