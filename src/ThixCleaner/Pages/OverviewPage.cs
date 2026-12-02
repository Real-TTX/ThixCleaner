using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Übersicht" (docs/DESIGN.md › UI 1): the health check – one prominent "Zustand prüfen", then the four tiles Datenschutz, Speicherplatz,
/// Geschwindigkeit and Sicherheit with what was found and a link into the section that deals with it, "Alles bereinigen" (the safe part of this
/// device's profile, with the confirmation over the page), the last run and the backups with "Sicherungen freigeben". Nothing is checked before the
/// person asks; the business layer (HealthCheckService, CleanService, HistoryService) does the work.
/// </summary>
public sealed class OverviewPage : UserControl, IPage
{
    public const string Heading = "Übersicht";

    public const string Intro = "Die Zustandsprüfung zeigt auf einen Blick, was sich bereinigen lässt: Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit.";

    private readonly Panel _root = new();
    private readonly InfoBar _message = new();
    private readonly TextBlock _heroTitle = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _heroText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DockPanel _heroFinal = new() { Margin = new Thickness(0, 8, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
    private readonly ProgressBar _heroBar = new() { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 14, 0, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _check = PageLayout.Primary("activity", "Zustand prüfen");
    private readonly Button _cleanAll = PageLayout.Primary("broom", "Alles bereinigen");
    private readonly Button _recheck = PageLayout.Button("refresh", "Erneut prüfen");
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _cancel = PageLayout.Button("x", "Abbrechen");
    private readonly HealthTile _privacy;
    private readonly HealthTile _space;
    private readonly HealthTile _speed;
    private readonly HealthTile _security;
    private readonly TextBlock _lastValue = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _lastDetail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _lastBackup = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _lastLink = Link("Im Verlauf ansehen");
    private readonly TextBlock _backupValue = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _backupDetail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _release = PageLayout.Delete("Sicherungen freigeben");
    private HealthReport? _report;
    private CleanRun? _cleaned;
    private CancellationTokenSource? _work;
    private bool _busy;

    public OverviewPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _privacy = new HealthTile(HealthArea.Privacy, "eye-off", "Spuren ansehen", ShowPrivacy);
        _space = new HealthTile(HealthArea.Space, "hard-drive", "Zur Reinigung", ShowSpace);
        _speed = new HealthTile(HealthArea.Speed, "rocket", "Zum Autostart", () => Navigate(Section.Startup));
        _security = new HealthTile(HealthArea.Security, "shield", "Zu den Software-Updates", () => Navigate(Section.SoftwareUpdates));

        _heroText.Themed("MatText.Muted");
        _heroText.FontSize = MatTokens.Type.FsMd;
        _heroBar.Themed("MatProgress");
        _check.Click += async (_, _) => await CheckAsync();
        _recheck.Click += async (_, _) => await CheckAsync();
        _cleanAll.Click += async (_, _) => await CleanAllAsync();
        _cancel.Click += (_, _) => _work?.Cancel();
        _undo.Click += async (_, _) => await UndoAsync();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _cleaned);
        _lastLink.Click += (_, _) => ReviewSteps.ShowInHistory(this, HistoryService.LastRun());
        _release.Click += async (_, _) => await ReleaseAsync();
        foreach (var button in new[] { _check, _cleanAll })
        {
            button.MinHeight = 38;
            button.Padding = new Thickness(18, 0);
        }

        var heroButtons = new ActionBar { Margin = new Thickness(0, 18, 0, 0), Children = { _check, _cleanAll, _recheck, _history, _undo, _cancel } };
        var finalMark = new MatIcon { Icon = "alert", Size = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 8, 0) }
            .Use(MatIcon.ForegroundProperty, "Mat.DangerText");
        DockPanel.SetDock(finalMark, Dock.Left);
        _heroFinal.Children.Add(finalMark);
        _heroFinal.Children.Add(new TextBlock { Text = "Endgültig – nichts davon lässt sich zurückholen.", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }
            .Use(TextBlock.ForegroundProperty, "Mat.DangerText"));
        var heroBody = new StackPanel { Children = { _heroTitle, _heroText, _heroFinal, _heroBar, heroButtons } };
        var heroCircle = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(30),
            Margin = new Thickness(0, 0, 22, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new MatIcon { Icon = "sparkles", Size = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
        }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        DockPanel.SetDock(heroCircle, Dock.Left);
        var hero = new Border { Padding = new Thickness(28, 26), Child = new DockPanel { Children = { heroCircle, heroBody } } }.Themed("MatCard");

        var tiles = new TilePanel { MinTileWidth = 220, Spacing = 16, Children = { _privacy, _space, _speed, _security } };

        _lastDetail.Themed("MatText.Muted");
        _lastBackup.Themed("MatText.Muted");
        _backupDetail.Themed("MatText.Muted");
        var last = Card("clock", "Letzter Lauf", new StackPanel { Spacing = 4, Children = { _lastValue, _lastDetail, _lastBackup } }, _lastLink);
        var backups = Card("archive", "Sicherungen", new StackPanel { Spacing = 4, Children = { _backupValue, _backupDetail } }, _release);
        var bottom = new TilePanel { MinTileWidth = 340, Spacing = 16, Children = { last, backups } };

        var page = new StackPanel { Margin = PageLayout.PageMargin, Spacing = 0 };
        page.Children.Add(new TextBlock { Text = Heading, Margin = new Thickness(0, 0, 0, 4) }.Themed("MatText.PageTitle"));
        page.Children.Add(new TextBlock { Text = Intro, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18) }
            .Themed("MatText.Muted"));
        page.Children.Add(_message);
        page.Children.Add(hero);
        page.Children.Add(new Panel { Height = 16 });
        page.Children.Add(tiles);
        page.Children.Add(new Panel { Height = 16 });
        page.Children.Add(bottom);
        _root.Children.Add(new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = _root;
        ShowStart();
        LoadFoot();
    }

    /// <summary>The picture: the overview after a check of the demo computer (where somebody searched for updates before).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-overview", window =>
        {
            window.Show(Section.Overview);
            SoftwareUpdateService.CheckAsync().GetAwaiter().GetResult();
            window.OverviewPage.ShowReport(HealthCheckService.Check());
        }),
    ];

    /// <summary>The check shown (null before one).</summary>
    public HealthReport? Report => _report;

    public Button CheckButton => _check;

    public Button CleanAllButton => _cleanAll;

    public Button ReleaseButton => _release;

    public string HeroTitle => _heroTitle.Text ?? "";

    /// <summary>The sentence under the hero's title (tests).</summary>
    public string HeroText => _heroText.Text ?? "";

    /// <summary>The "Endgültig" line under it is shown (nothing of "Alles bereinigen" goes into the backup).</summary>
    public bool HeroSaysFinal => _heroFinal.IsVisible;

    public Button UndoButton => _undo;

    public InfoBar Message => _message;

    /// <summary>The tiles in their order (tests).</summary>
    public IReadOnlyList<Border> Tiles => [_privacy, _space, _speed, _security];

    /// <summary>The panel the confirmation lies on.</summary>
    public Panel Host => _root;

    public void Refresh()
    {
        if (!_busy)
        {
            LoadFoot();
        }
    }

    public void Leave()
    {
        if (_busy && _cleaned is null && _report is null)
        {
            _work?.Cancel();
        }
    }

    /// <summary>"Zustand prüfen" (also from the tray).</summary>
    public void StartCheck() => _ = CheckAsync();

    public async Task CheckAsync()
    {
        if (_busy)
        {
            return;
        }

        _message.Hide();
        _work = new CancellationTokenSource();
        SetBusy("Prüfe den Zustand …", "Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit – verändert wird dabei nichts.");
        var progress = new Progress<ScanProgress>(report =>
        {
            _heroBar.IsIndeterminate = report.Total == 0;
            _heroBar.Value = report.Total == 0 ? 0 : (double)report.Done / report.Total;
            if (report.Cleaner.Length > 0)
            {
                _heroText.Text = $"{report.Cleaner} …";
            }
        });
        try
        {
            var report = await HealthCheckService.CheckAsync(progress, _work.Token);
            _busy = false;
            ShowReport(report);
        }
        catch (BusinessException exception)
        {
            _busy = false;
            _message.Show(exception.Message, InfoSeverity.Error);
            ShowStart();
        }
    }

    /// <summary>Shows a check: the hero with what "Alles bereinigen" frees, the four tiles.</summary>
    public void ShowReport(HealthReport report)
    {
        _report = report;
        _cleaned = null;
        _busy = false;
        var safe = report.SafePart.TotalBytes;
        _heroTitle.Text = safe > 0 ? $"{Ui.FormatSize(safe)} lassen sich sicher bereinigen" : "Alles in Ordnung";
        // the backup clause follows the plan of "Alles bereinigen" (the mode, re-creatable caches, the limit): with the confirmation switched off
        // this is the only text the person sees before the clean
        var preview = safe > 0 && !report.Scan.Cancelled ? CleanService.Preview(report.SafePart) : null;
        var final = preview is not null && !Texts.BacksUp(preview);
        _heroText.Text = report.Scan.Cancelled
            ? "Die Prüfung wurde abgebrochen – das Ergebnis ist unvollständig."
            : preview is not null
                ? $"Geprüft {Ui.FormatDateTimeInline(report.CheckedAt)} · „Alles bereinigen“ nimmt nur Sicheres aus dem Profil „{report.ProfileName}“ – {Texts.BackupPromise(preview)}"
                : $"Geprüft {Ui.FormatDateTimeInline(report.CheckedAt)} · Es gibt nichts, was sich sicher bereinigen ließe.";
        _heroFinal.IsVisible = final;
        _heroBar.IsVisible = false;
        Buttons(check: false, cleanAll: safe > 0, recheck: true);
        _privacy.Show(report.Privacy);
        _space.Show(report.Space);
        _speed.Show(report.Speed);
        _security.Show(report.Security);
        LoadFoot();
    }

    /// <summary>"Alles bereinigen": the safe part of the profile, with the confirmation over the page.</summary>
    public async Task CleanAllAsync()
    {
        if (_report is null || _busy)
        {
            return;
        }

        var report = _report;
        var decision = CleanDecision.Clean;
        if (SettingsService.Get().ConfirmBeforeCleaning)
        {
            decision = await CleanConfirmSheet.ShowAsync(_root, () => CleanService.Preview(report.SafePart));
        }

        if (decision == CleanDecision.Cancel)
        {
            return;
        }

        var preview = CleanService.Preview(report.SafePart);
        _work = new CancellationTokenSource();
        SetBusy("Bereinige …", "");
        var progress = new Progress<RunProgress>(step => _heroText.Text = step.Files > 0 ? $"{Texts.Count(step.Files, "Datei", "Dateien")} · {Ui.FormatSize(step.Bytes)}" : step.Location);
        try
        {
            var result = await HealthCheckService.CleanAllAsync(report, new CleanOptions
            {
                Plan = preview.Plan,
                AllowWithoutBackup = decision == CleanDecision.CleanWithoutBackup,
                Progress = progress,
            }, _work.Token);
            ShowCleaned(result.Run);
        }
        catch (BusinessException exception)
        {
            _busy = false;
            _message.Show(exception.Message, InfoSeverity.Error);
            ShowReport(report);
        }
    }

    /// <summary>After "Alles bereinigen" (and after its "Rückgängig machen"): what went and what lies in the backup now – by the run's backup state.</summary>
    public void ShowCleaned(CleanRun run)
    {
        _cleaned = run;
        _busy = false;
        var restored = run.BackupState is BackupState.Restored or BackupState.PartlyRestored;
        _heroTitle.Text = restored ? "Wiederhergestellt"
            : run.RemovedBytes > 0 ? $"{Ui.FormatSize(run.RemovedBytes)} bereinigt" : "Nichts entfernt";
        _heroText.Text = run.HasBackup || restored
            ? Texts.BackupSentence(run) +
              (run.SkippedCount > 0 && !restored ? $" {Texts.Count(run.SkippedCount, "Element wurde", "Elemente wurden")} übersprungen – Einzelheiten im Verlauf." : "")
            : run.Summary;
        _heroFinal.IsVisible = false;
        _heroBar.IsVisible = false;
        Buttons(check: false, cleanAll: false, recheck: true, done: true);
        _undo.IsEnabled = RevertService.CanRevert(run);
        _space.Show(restored
            ? new HealthSection(HealthArea.Space, HealthState.NotChecked, "Wiederhergestellt", "Erneut prüfen für den neuen Stand.")
            : new HealthSection(HealthArea.Space, HealthState.Good, "Bereinigt", $"{Ui.FormatSize(run.RemovedBytes)} frei – erneut prüfen für den neuen Stand."));
        LoadFoot();
    }

    /// <summary>"Rückgängig machen" of "Alles bereinigen": the run goes back, what needs administrator rights through the helper (as on "Reinigung").</summary>
    public async Task UndoAsync()
    {
        if (_cleaned is null)
        {
            return;
        }

        var id = _cleaned.Id;
        try
        {
            var result = RevertService.RevertRun(id);
            if (result.NeedsAdmin.Count > 0)
            {
                result = await RevertService.RevertElevatedAsync(id, result.NeedsAdmin);
            }

            _message.Show(result.Failed == 0
                ? $"Wiederhergestellt: {Texts.Count(result.Restored, "Element", "Elemente")}."
                : $"{Texts.Count(result.Restored, "Element", "Elemente")} wiederhergestellt, {Texts.Count(result.Failed, "Element", "Elemente")} nicht – Einzelheiten im Verlauf.",
                result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
            ShowCleaned(HistoryService.Get(id) ?? result.Run);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task ReleaseAsync()
    {
        var totals = HistoryService.Totals();
        if (totals.BackupBytes <= 0)
        {
            return;
        }

        var confirmed = await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Sicherungen freigeben?", ReleaseQuestion(totals), "Freigeben", isDestructive: true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            var released = CleanService.ReleaseBackups();
            _message.Show($"{Ui.FormatSize(released)} freigegeben.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        LoadFoot();
    }

    /// <summary>The question of "Sicherungen freigeben": what goes, that the runs can no longer be reverted, and (macOS) the disabled startup entries that go with it.</summary>
    internal static string ReleaseQuestion(HistoryTotals totals) =>
        $"{Ui.FormatSize(totals.BackupBytes)} in {Texts.Count(totals.RevertibleRuns, "Sicherung", "Sicherungen")} werden sofort gelöscht – der Platz ist frei, " +
        "aber diese Läufe lassen sich danach nicht mehr rückgängig machen. Die Protokolle bleiben im Verlauf." +
        Texts.DisabledStartupLoss(StartupService.DisabledInBackupCount());

    /// <summary>Before the first check: the one button, the tiles waiting.</summary>
    private void ShowStart()
    {
        _heroTitle.Text = "Wie geht es diesem Computer?";
        _heroText.Text = "Die Zustandsprüfung sucht nach Spuren beim Surfen, nach Platz, der sich sicher freigeben lässt, nach Programmen, die den Start bremsen, " +
                         "und nach veralteten Programmen. Verändert wird dabei nichts.";
        _heroBar.IsVisible = false;
        Buttons(check: true, cleanAll: false, recheck: false);
        foreach (var tile in new[] { _privacy, _space, _speed, _security })
        {
            tile.ShowWaiting();
        }
    }

    private void SetBusy(string title, string text)
    {
        _busy = true;
        _heroTitle.Text = title;
        _heroText.Text = text;
        _heroBar.IsVisible = true;
        _heroBar.IsIndeterminate = true;
        Buttons(check: false, cleanAll: false, recheck: false, cancel: true);
    }

    private void Buttons(bool check, bool cleanAll, bool recheck, bool done = false, bool cancel = false)
    {
        _check.IsVisible = check;
        _cleanAll.IsVisible = cleanAll;
        _recheck.IsVisible = recheck;
        _undo.IsVisible = done;
        _history.IsVisible = done;
        _cancel.IsVisible = cancel;
    }

    /// <summary>The last run and the backups.</summary>
    private void LoadFoot()
    {
        var last = HistoryService.LastRun();
        _lastValue.Text = last is null ? "Noch keine" : Ui.FormatDateTime(last.StartedAt);
        _lastDetail.Text = last is null
            ? "Hier steht, wann zuletzt etwas bereinigt oder geändert wurde und was."
            : string.Join(" · ", new[] { Texts.Of(last.Kind), last.ProfileName.Length > 0 ? $"Profil „{last.ProfileName}“" : "", Texts.Of(last.Trigger) }.Where(part => part.Length > 0));
        _lastBackup.Text = last is null ? "" : Texts.BackupLine(last);
        _lastLink.IsVisible = last is not null;

        var totals = HistoryService.Totals();
        _backupValue.Text = Ui.FormatSize(totals.BackupBytes);
        _backupDetail.Text = totals.RevertibleRuns == 0
            ? "Keine Sicherung belegt Platz."
            : $"{Texts.Count(totals.RevertibleRuns, "Lauf lässt", "Läufe lassen")} sich rückgängig machen" +
              (totals.NextExpiry is { } expiry ? $" · die nächste Sicherung läuft am {Texts.Until(expiry)} ab." : ".");
        _release.IsEnabled = totals.BackupBytes > 0;
    }

    private void ShowPrivacy()
    {
        if (Ui.WindowOf(this) is not MainWindow window)
        {
            return;
        }

        window.Show(Section.Clean);
        if (_report is { } report)
        {
            var privacy = report.Scan.Findings.Where(finding => HealthCheckService.IsPrivacy(finding.Cleaner)).Select(finding => finding.Cleaner.Id).ToList();
            window.CleanPage.Choose(privacy);
            window.CleanPage.ShowScan(report.Scan.Only(privacy));
        }
    }

    private void ShowSpace()
    {
        if (Ui.WindowOf(this) is not MainWindow window)
        {
            return;
        }

        window.Show(Section.Clean);
        if (_report is { } report && _cleaned is null)
        {
            window.CleanPage.Choose(report.SafeCleanerIds);
            window.CleanPage.ShowScan(report.SafePart);
        }
    }

    private void Navigate(Section section) => (Ui.WindowOf(this) as MainWindow)?.Show(section);

    private static Button Link(string text)
    {
        var button = new Button { Content = new IconLabel { Icon = "chevron-right", Text = text, IconSize = 13 } }.Themed("MatButton.Link");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    /// <summary>A card of the foot: icon and label, its content, one action below.</summary>
    private static Border Card(string icon, string label, Control content, Control action)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new MatIcon { Icon = icon, Size = 15, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"));
        header.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        action.Margin = new Thickness(0, 14, 0, 0);
        action.HorizontalAlignment = HorizontalAlignment.Left;
        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(action, Dock.Bottom);
        body.Children.Add(header);
        body.Children.Add(action);
        body.Children.Add(content);
        return new Border { Padding = new Thickness(22, 20), Child = body }.Themed("MatCard");
    }

    /// <summary>A tile of the health check: the area with its icon and state (a word and a dot), the headline, what was found, the link into its section.</summary>
    private sealed class HealthTile : Border
    {
        private readonly HealthArea _area;
        private readonly StatePill _state = new();
        private readonly TextBlock _headline = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 54 };
        private readonly Button _link;

        public HealthTile(HealthArea area, string icon, string link, Action open)
        {
            _area = area;
            this.Themed("MatCard");
            Padding = new Thickness(20, 18);
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(new MatIcon { Icon = icon, Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"));
            title.Children.Add(new TextBlock { Text = Texts.Of(area), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            _detail.Themed("MatText.Muted");
            _detail.TextWrapping = TextWrapping.Wrap;
            _link = Link(link);
            _link.Click += (_, _) => open();
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { title, new Panel { Height = 4 }, _headline, _detail, _state, _link },
            };
            _state.Margin = new Thickness(0, 4, 0, 2);
        }

        public string Headline => _headline.Text ?? "";

        public void ShowWaiting()
        {
            _headline.Text = "–";
            _detail.Text = _area switch
            {
                HealthArea.Privacy => "Cookies, Verlauf und zuletzt benutzte Dokumente.",
                HealthArea.Space => "Temporäre Dateien, Caches und der Papierkorb.",
                HealthArea.Speed => "Programme, die mit dem Computer starten.",
                _ => "Programme, für die es Updates gibt.",
            };
            _state.Show("Noch nicht geprüft", "Mat.TextFaint");
            _state.IsVisible = true;
            NameIt(_detail.Text);
        }

        public void Show(HealthSection section)
        {
            _headline.Text = section.Headline;
            _detail.Text = section.State == HealthState.NotChecked && section.Detail.Length == 0
                ? $"Wird mit „{(_area == HealthArea.Speed ? "Autostart" : "Software-Updates")}“ geprüft."
                : section.Detail;
            ToolTip.SetTip(_detail, section.Lines.Count > 0 ? string.Join(Environment.NewLine, section.Lines) : null);
            _state.Show(Texts.StateOf(section), Texts.ColorOf(section.State));
            // "Nicht geprüft" stands as the headline already
            _state.IsVisible = section.State != HealthState.NotChecked;
            NameIt(_detail.Text);
        }

        private void NameIt(string detail) => AutomationProperties.SetName(this, $"{Texts.Of(_area)}: {_headline.Text}. {detail} {_state.Word}");
    }
}
