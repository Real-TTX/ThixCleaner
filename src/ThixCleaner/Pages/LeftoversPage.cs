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
/// "App-Reste" (macOS only, docs/DESIGN.md › UI 3): "Nach App-Resten suchen" finds the folders and files of apps that are no longer installed
/// (LeftoverService: Application Support, Caches, Preferences, Containers … – never com.apple.*, never anything of an installed app); the table
/// groups them by app (name, bundle id, size, how many places) with a check box per place, the toolbar above (search, place, sort), the actions
/// below ("Ausgewählte entfernen", "Alle auswählen", "Keine auswählen", "Erneut suchen"). The confirmation shows the apps, the sizes and the
/// backup; the result offers "Rückgängig machen" and "Im Verlauf ansehen". Removing is one run into the backup (LeftoverService).
/// </summary>
public sealed class LeftoversPage : UserControl, IPage
{
    public static string Heading => T("App-Reste", "App leftovers");

    public static string Intro => T("Ordner und Einstellungen von Apps, die nicht mehr installiert sind – in der Library unter Application Support, Caches, " +
                                    "Preferences, Containers und weiteren Orten. Apps von Apple und alles von installierten Apps bleibt unberührt; was " +
                                    "entfernt wird, kommt – wie unter „Reinigung & Sicherung“ eingestellt – zuerst in die Sicherung.",
        "Folders and settings of apps that are no longer installed – in the Library under Application Support, Caches, Preferences, Containers and " +
        "other places. Apps by Apple and everything of installed apps stay untouched; whatever is removed first goes into the backup, as set under " +
        "“Cleaning & backup”.");

    public static string EmptyText => T("Noch keine Suche. „Nach App-Resten suchen“ prüft die Library – entfernt wird dabei nichts.",
        "No search yet. “Search for app leftovers” checks the Library – nothing is removed.");

    public static string NothingFoundText => T("Keine App-Reste gefunden – jede App in der Library ist noch installiert.",
        "No app leftovers found – every app in the Library is still installed.");

    private static string[] Sorts => [T("Größte zuerst", "Largest first"), T("Name A–Z", "Name A–Z"), T("Am längsten unbenutzt", "Unused the longest")];

    private readonly ListToolbar _toolbar;
    private readonly TextBlock _count = new();
    private readonly InfoBar _message = new();
    private readonly DataTable _table;
    private readonly Control _empty = PageLayout.EmptyState("archive", EmptyText);
    private readonly Control _nothing = PageLayout.EmptyState("check-circle", NothingFoundText);
    private readonly ProgressPanel _progress = new();
    private readonly ScrollViewer _cardHost = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly ActionBar _actions = new();
    private readonly Dictionary<string, CheckBox> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _scan = PageLayout.Primary("search", T("Nach App-Resten suchen", "Search for app leftovers"));
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private readonly Button _remove = PageLayout.Primary("trash", T("Ausgewählte entfernen", "Remove selected"));
    private readonly Button _selectAll = PageLayout.Button("check-square", T("Alle auswählen", "Select all"));
    private readonly Button _selectNone = PageLayout.Button("minus", T("Keine auswählen", "Select none"));
    private readonly Button _rescan = PageLayout.Button("refresh", T("Erneut suchen", "Search again"));
    private readonly Button _confirm = PageLayout.Primary("trash", T("Jetzt entfernen", "Remove now"));
    private readonly Button _withoutBackup = ReviewSteps.WithoutBackupButton();
    private readonly Button _back = PageLayout.Back();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();

    private IReadOnlyList<LeftoverGroup> _groups = [];
    private Step _step = Step.Start;
    private CancellationTokenSource? _work;
    private BackupPlan? _plan;
    private CleanRun? _run;

    public LeftoversPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _toolbar = new ListToolbar(T("App, Bundle-ID oder Pfad suchen", "Search app, bundle ID or path"), [T("Alle Orte", "All places"), .. LeftoverService.Areas.Select(Texts.Of)], Sorts);
        _toolbar.Changed += (_, _) => Fill();
        _table = new DataTable(
        [
            new TableColumn("", new GridLength(34), item => CheckOf((Row)item)),
            new TableColumn(T("Ort", "Place"), new GridLength(1.6, GridUnitType.Star), item => AreaCell((Row)item)),
            new TableColumn(T("Pfad", "Path"), new GridLength(3, GridUnitType.Star), item => PathCell((Row)item)),
            new TableColumn(T("Größe", "Size"), new GridLength(100), item => DataTable.Text(Ui.FormatSize(((Row)item).Item.Bytes)), HorizontalAlignment.Right),
            new TableColumn(T("Zuletzt geändert", "Last modified"), new GridLength(140), item => DataTable.Text(Ui.FormatDate(((Row)item).Item.LastWritten), muted: true)),
        ], T("App-Reste", "App leftovers"))
        {
            KeyOf = item => item is Row row ? row.Item.Path : item,
            EmptyText = T("Nichts passt zur Suche oder zum Filter.", "Nothing matches the search or the filter."),
        };
        _table.RowActivated += (_, item) =>
        {
            if (item is Row row && _checks.TryGetValue(row.Item.Path, out var box))
            {
                box.IsChecked = box.IsChecked != true;
            }
        };

        _scan.Click += (_, _) => _ = ScanAsync();
        _rescan.Click += (_, _) => _ = ScanAsync();
        _cancel.Click += (_, _) => _work?.Cancel();
        _remove.Click += (_, _) => ShowConfirmation();
        _selectAll.Click += (_, _) => Choose(all: true);
        _selectNone.Click += (_, _) => Choose(all: false);
        _confirm.Click += (_, _) => _ = RemoveAsync(allowWithoutBackup: false);
        _withoutBackup.Click += (_, _) => _ = RemoveAsync(allowWithoutBackup: true);
        _back.Click += (_, _) => Show(Step.Results);
        _undo.Click += (_, _) => _ = UndoAsync();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _run);
        _actions.Children.AddRange([_scan, _remove, _selectAll, _selectNone, _confirm, _withoutBackup, _back, _rescan, _history, _undo, _cancel]);

        var body = new Grid { Children = { _empty, _nothing, _progress, _table, _cardHost } };
        Content = PageLayout.List(Heading, Intro, _toolbar, _message, body, _actions, _count);
        Show(Step.Start);
        ShowPlatform();
    }

    private enum Step
    {
        Start,
        Scanning,
        Results,
        Confirm,
        Removing,
        Done,
    }

    /// <summary>The apps of the last search (tests).</summary>
    public IReadOnlyList<LeftoverGroup> Groups => _groups;

    /// <summary>The paths of the chosen places (tests).</summary>
    public IReadOnlyCollection<string> Chosen => _chosen;

    public CleanRun? LastRun => _run;

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public Button ScanButton => _scan;

    public Button RemoveButton => _remove;

    public Button SelectNoneButton => _selectNone;

    public Button ConfirmButton => _confirm;

    public Button UndoButton => _undo;

    /// <summary>"Ohne Sicherung fortfahren" of a confirmation over the limit (hidden under the policy RequireBackup; tests).</summary>
    public Button WithoutBackupButton => _withoutBackup;

    public bool IsBusy => _step is Step.Scanning or Step.Removing || _work is not null;

    /// <summary>The pictures: the leftovers of the Mac demo and their confirmation (on Windows the scenes work on the Mac demo computer).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        ReviewSteps.OnDemoOf(OsPlatform.MacOS, "main-leftovers", window =>
        {
            window.Show(Section.Leftovers);
            window.LeftoversPage.ShowResults(LeftoverService.ScanAsync().GetAwaiter().GetResult());
        }),
        ReviewSteps.OnDemoOf(OsPlatform.MacOS, "main-leftovers-confirm", window =>
        {
            window.Show(Section.Leftovers);
            window.LeftoversPage.ShowResults(LeftoverService.ScanAsync().GetAwaiter().GetResult());
            window.LeftoversPage.ShowConfirmation();
        }, leave: window => window.LeftoversPage.Show(Step.Results)),
    ];

    /// <summary>The page is shown (again): the system and the backup mode of now; the leftovers stay until the next search.</summary>
    public void Refresh()
    {
        ShowPlatform();
        Show(_step);
        if (_step == Step.Results)
        {
            Fill();
        }
    }

    /// <summary>Shows the leftovers of a search: places known from before keep their choice, new ones are chosen.</summary>
    internal void ShowResults(IReadOnlyList<LeftoverGroup> groups)
    {
        _groups = groups;
        var paths = groups.SelectMany(group => group.Items).Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _chosen.IntersectWith(paths);
        foreach (var path in paths)
        {
            if (_known.Add(path))
            {
                _chosen.Add(path);
            }
        }

        Show(Step.Results);
        Fill();
    }

    /// <summary>"Ausgewählte entfernen": the confirmation with the apps, their sizes and the backup.</summary>
    internal void ShowConfirmation()
    {
        var chosen = ChosenGroups();
        if (chosen.Count == 0)
        {
            _message.Show(T("Bitte zuerst die App-Reste auswählen, die entfernt werden sollen.", "First select the app leftovers you want to remove."), InfoSeverity.Info);
            return;
        }

        _plan = LeftoverService.Plan(chosen);
        var bytes = chosen.Sum(group => group.Bytes);
        var facts = chosen.OrderByDescending(group => group.Bytes)
            .Select(group => new MatFact($"{group.Name}  ·  {group.BundleId}", $"{Ui.FormatSize(group.Bytes)} in {Texts.Count(group.Items.Count, T("Ort", "place"), T("Orten", "places"))}"));
        var caution = ReviewSteps.Note("alert", "Mat.WarningText", T("Vorsicht", "Caution"),
            T("App-Reste sind Einstellungen und Daten der Apps. Wer eine dieser Apps wieder installiert, beginnt ohne sie.",
                "App leftovers are the settings and data of the apps. If you install one of these apps again, it starts without them."));
        _cardHost.Content = ReviewSteps.Card("trash", "Mat.AccentText", F("App-Reste von {0} entfernen", "Remove the leftovers of {0}", Texts.Count(chosen.Count, T("App", "app"), T("Apps", "apps"))),
            F("{0} in der Library – keine dieser Apps ist noch installiert.", "{0} in the Library – none of these apps is still installed.", Ui.FormatSize(bytes)),
            ReviewSteps.Facts(facts), ReviewSteps.Notes(BackupNote(_plan), caution));
        Show(Step.Confirm);
    }

    private static Control BackupNote(BackupPlan plan)
    {
        var until = AppClock.Now.AddDays(SettingsService.Get().BackupRetentionDays);
        if (plan.IsFinal)
        {
            return ReviewSteps.Note("alert", "Mat.WarningText", T("Endgültig", "Permanent"),
                T("„Nichts sichern“ ist eingestellt – was jetzt entfernt wird, lässt sich nicht zurückholen.",
                    "“Back up nothing” is set – whatever is removed now cannot be brought back."));
        }

        if (plan.NeedsDecision)
        {
            return ReviewSteps.Note("alert", "Mat.WarningText", ReviewSteps.OverLimitTitle(plan),
                ReviewSteps.OverLimitNote(plan));
        }

        var released = plan.ReleasedBytes > 0
            ? F(" Dafür werden {0} älterer Sicherungen freigegeben.", " To make room, {0} of older backups are released.", Ui.FormatSize(plan.ReleasedBytes))
            : "";
        return ReviewSteps.Note("shield", "Mat.SuccessText", T("Sicherung", "Backup"),
            F("{0} kommen in die Sicherung – bis {1} lässt sich alles rückgängig machen; der Platz ist danach frei.{2}",
                "{0} goes into the backup – until {1}, everything can be undone; after that, the space is free.{2}",
                Ui.FormatSize(plan.BackupBytes), Texts.Until(until), released));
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
        _progress.Show("archive", T("Suche nach App-Resten …", "Searching for app leftovers…"), T("Library und Programme werden geprüft.", "Checking the Library and the apps."));
        Show(Step.Scanning);
        try
        {
            var groups = await Task.Run(() => LeftoverService.ScanAsync(token), token);
            _work = null;
            ShowResults(groups);
        }
        catch (OperationCanceledException)
        {
            _work = null;
            Show(_groups.Count > 0 ? Step.Results : Step.Start);
        }
        catch (Exception exception)
        {
            _work = null;
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Start);
        }
    }

    private async Task RemoveAsync(bool allowWithoutBackup)
    {
        var chosen = ChosenGroups();
        if (_work is not null || chosen.Count == 0)
        {
            return;
        }

        _work = new CancellationTokenSource();
        var plan = _plan;
        _progress.Show("trash", F("Entferne die App-Reste von {0} …", "Removing the leftovers of {0}…", Texts.Count(chosen.Count, T("App", "app"), T("Apps", "apps"))),
            plan is { IsFinal: true } ? T("Endgültig – ohne Sicherung.", "Permanent – without a backup.") : T("Erst in die Sicherung, dann entfernen.", "Into the backup first, then removed."));
        Show(Step.Removing);
        try
        {
            _run = await Task.Run(() => LeftoverService.Remove(chosen, plan, allowWithoutBackup));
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
        var removed = items.Count(item => item.Outcome == RunItemOutcome.Removed);
        var skipped = items.Where(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed).ToList();
        var title = removed == 0 ? T("Nichts entfernt", "Nothing removed") : F("{0} App-Reste entfernt", "{0} of app leftovers removed", Ui.FormatSize(run.RemovedBytes));
        var subtitle = removed == 0 ? T("Es wurde nichts geändert.", "Nothing was changed.")
            : run.BackupState == BackupState.Backed && run.BackupExpiresAt is { } expiry
                ? F("{0} liegen in der Sicherung bis {1} – erst dann ist der Platz frei. „Rückgängig machen“ legt alles zurück.",
                    "{0} stays in the backup until {1} – only then is the space free. “Undo” puts everything back.", Ui.FormatSize(run.BackedUpBytes), Texts.Until(expiry))
                : run.HasBackup ? Texts.BackupSentence(run)
                : T("Ohne Sicherung entfernt – das lässt sich nicht rückgängig machen.", "Removed without a backup – this cannot be undone.");
        var content = new List<Control>();
        if (skipped.Count > 0)
        {
            var lines = skipped.Take(5).Select(item => ReviewSteps.Note("info", "Mat.TextMuted", MachinePath.GetFileName(item.Location), item.Message)).ToList();
            if (skipped.Count > 5)
            {
                lines.Add(new TextBlock { Text = F("… und {0} weitere (im Verlauf).", "… and {0} more (in History).", skipped.Count - 5) }.Themed("MatText.Muted"));
            }

            content.Add(ReviewSteps.Notes([new TextBlock { Text = F("{0} übersprungen", "{0} skipped", Texts.Count(skipped.Count, T("Ort", "place"), T("Orte", "places"))), FontWeight = Avalonia.Media.FontWeight.SemiBold }, .. lines]));
        }

        _cardHost.Content = ReviewSteps.Card(removed > 0 ? "check-circle" : "info", removed > 0 ? "Mat.SuccessText" : "Mat.TextMuted", title, subtitle, [.. content]);
        Show(Step.Done);
    }

    private async Task UndoAsync()
    {
        if (_run is not { } run || _work is not null)
        {
            return;
        }

        _work = new CancellationTokenSource();
        _progress.Show("restore", T("Stelle wieder her …", "Restoring…"), T("Die Ordner und Dateien kommen zurück in die Library.", "The folders and files go back into the Library."));
        Show(Step.Removing);
        try
        {
            var result = await Task.Run(() => LeftoverService.RevertAsync(run.Id));
            _work = null;
            _run = null;
            await ScanAsync();
            _message.Show(result.Failed == 0
                    ? F("{0} wiederhergestellt.", "{0} restored.", Texts.Count(result.Restored, T("Ort", "place"), T("Orte", "places")))
                    : F("{0} wiederhergestellt, {1} nicht – die Gründe stehen im Verlauf.", "{0} restored, {1} not – the reasons are in History.",
                        Texts.Count(result.Restored, T("Ort", "place"), T("Orte", "places")), result.Failed),
                result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (Exception exception)
        {
            _work = null;
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Done);
        }
    }

    /// <summary>The table again: the apps whose places match the toolbar, each with its places.</summary>
    private void Fill()
    {
        var areaIndex = _toolbar.FilterIndex;
        var shown = _groups
            .Select(group => (Group: group, Items: group.Items
                .Where(item => areaIndex == 0 || item.Area == LeftoverService.Areas[areaIndex - 1])
                .Where(item => _toolbar.Matches(group.Name, group.BundleId, item.Path, Texts.Of(item.Area)))
                .ToList()))
            .Where(entry => entry.Items.Count > 0);
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(entry => entry.Group.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => shown.OrderBy(entry => entry.Group.LastWritten),
            _ => shown.OrderByDescending(entry => entry.Group.Bytes),
        };

        var rows = new List<object>();
        foreach (var (group, items) in shown)
        {
            var detail = $"{group.BundleId} · {Ui.FormatSize(group.Bytes)} · {Texts.Count(group.Items.Count, T("Ort", "place"), T("Orte", "places"))}";
            rows.Add(new TableGroup(group.BundleId, group.Name, detail, "archive"));
            rows.AddRange(items.Select(item => new Row(group, item)));
        }

        _checks.Clear();
        _table.Items = rows;
        UpdateCount();
    }

    private void Choose(bool all)
    {
        foreach (var row in _table.Items.OfType<Row>())
        {
            if (all)
            {
                _chosen.Add(row.Item.Path);
            }
            else
            {
                _chosen.Remove(row.Item.Path);
            }
        }

        Fill();
    }

    /// <summary>Chooses one place or leaves it (as its check box does).</summary>
    internal void Choose(string path, bool isChosen = true)
    {
        if (_checks.TryGetValue(path, out var box))
        {
            box.IsChecked = isChosen;
            return;
        }

        if (isChosen)
        {
            _chosen.Add(path);
        }
        else
        {
            _chosen.Remove(path);
        }

        UpdateCount();
    }

    /// <summary>The chosen places, as the groups of their apps.</summary>
    private List<LeftoverGroup> ChosenGroups() =>
    [
        .. _groups
            .Select(group => group with { Items = [.. group.Items.Where(item => _chosen.Contains(item.Path))] })
            .Where(group => group.Items.Count > 0),
    ];

    private void UpdateCount()
    {
        var chosen = ChosenGroups();
        _count.Text = _groups.Count == 0 ? ""
            : F("{0} · {1} · {2} ausgewählt", "{0} · {1} · {2} selected",
                Texts.Count(_groups.Count, T("App", "app"), T("Apps", "apps")), Ui.FormatSize(_groups.Sum(group => group.Bytes)), Ui.FormatSize(chosen.Sum(group => group.Bytes)));
        _remove.IsEnabled = chosen.Count > 0;
    }

    private void Show(Step step)
    {
        _step = step;
        var hasGroups = _groups.Count > 0;
        _toolbar.IsVisible = step == Step.Results && hasGroups;
        _count.IsVisible = step == Step.Results;
        _empty.IsVisible = step == Step.Start;
        _nothing.IsVisible = step == Step.Results && !hasGroups;
        _progress.IsVisible = step is Step.Scanning or Step.Removing;
        _table.IsVisible = step == Step.Results && hasGroups;
        _cardHost.IsVisible = step is Step.Confirm or Step.Done;
        _scan.IsVisible = step == Step.Start;
        _cancel.IsVisible = step == Step.Scanning;
        _remove.IsVisible = _selectAll.IsVisible = _selectNone.IsVisible = step == Step.Results && hasGroups;
        _rescan.IsVisible = step is Step.Results or Step.Done;
        _confirm.IsVisible = step == Step.Confirm && _plan is { NeedsDecision: false };
        _withoutBackup.IsVisible = step == Step.Confirm && _plan is { NeedsDecision: true } && AccessGuard.CanRemoveWithoutBackup;
        _back.IsVisible = step == Step.Confirm;
        ((IconLabel)_back.Content!).Text = _plan is { NeedsDecision: true } ? T("Abbrechen", "Cancel") : T("Zurück", "Back");
        _undo.IsVisible = step == Step.Done && _run is { HasBackup: true };
        _history.IsVisible = step == Step.Done;
        if (step == Step.Results)
        {
            UpdateCount();
        }
    }

    private void ShowPlatform()
    {
        _scan.IsEnabled = Machine.IsMacOS;
        if (!Machine.IsMacOS)
        {
            _message.Show(T("App-Reste gibt es nur unter macOS.", "App leftovers exist only on macOS."), InfoSeverity.Info);
        }
        else if (AccessGuard.EffectiveBackupMode == BackupMode.None)
        {
            _message.Show(T("„Nichts sichern“ ist eingestellt: was hier entfernt wird, ist endgültig.", "“Back up nothing” is set: whatever is removed here is permanent."), InfoSeverity.Warning);
        }
    }

    // ---- Cells ----------------------------------------------------------------------------------------------------

    private CheckBox CheckOf(Row row)
    {
        var box = ReviewSteps.Check(_chosen.Contains(row.Item.Path), isEnabled: true, F("{0}: {1} auswählen", "{0}: select {1}", row.Group.Name, Texts.Of(row.Item.Area)), isChecked =>
        {
            if (isChecked)
            {
                _chosen.Add(row.Item.Path);
            }
            else
            {
                _chosen.Remove(row.Item.Path);
            }

            UpdateCount();
        });
        _checks[row.Item.Path] = box;
        return box;
    }

    private static Control AreaCell(Row row) => ReviewSteps.TwoLines(Texts.Of(row.Item.Area), Texts.ExplainOf(row.Item.Area), Texts.IconOf(row.Item.Area), strong: false);

    private static Control PathCell(Row row)
    {
        var home = Machine.Paths[KnownFolder.Home];
        var path = home is not null && MachinePath.IsInside(row.Item.Path, home) ? "~/" + MachinePath.Relative(row.Item.Path, home) : row.Item.Path;
        var cell = DataTable.Text(path);
        ToolTip.SetTip(cell, row.Item.Path);
        return cell;
    }

    /// <summary>A row of the table: one place of an app.</summary>
    private sealed record Row(LeftoverGroup Group, LeftoverItem Item);
}
