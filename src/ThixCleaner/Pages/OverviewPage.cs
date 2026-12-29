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
    public static string Heading => T("Übersicht", "Overview");

    public static string Intro => Core.Machines.Machine.IsLinux
        ? T("Die Zustandsprüfung zeigt auf einen Blick, was sich bereinigen lässt: Datenschutz und Speicherplatz.",
            "The health check shows at a glance what can be cleaned: privacy and disk space.")
        : T("Die Zustandsprüfung zeigt auf einen Blick, was sich bereinigen lässt: Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit.",
            "The health check shows at a glance what can be cleaned: privacy, disk space, speed and security.");

    private readonly Panel _root = new();
    private readonly InfoBar _message = new();
    private readonly TextBlock _heroTitle = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _heroText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DockPanel _heroFinal = new() { Margin = new Thickness(0, 8, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
    private readonly ProgressBar _heroBar = new() { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 14, 0, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _check = PageLayout.Primary("activity", T("Zustand prüfen", "Check health"));
    private readonly Button _cleanAll = PageLayout.Primary("broom", T("Alles bereinigen", "Clean all"));
    private readonly Button _recheck = PageLayout.Button("refresh", T("Erneut prüfen", "Check again"));
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private readonly HealthTile _privacy;
    private readonly HealthTile _space;
    private readonly HealthTile _speed;
    private readonly HealthTile _security;
    private readonly TextBlock _lastValue = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _lastDetail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _lastBackup = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _lastLink = Link(T("Im Verlauf ansehen", "View in history"));
    private readonly TextBlock _backupValue = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _backupDetail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _release = PageLayout.Delete(T("Sicherungen freigeben", "Release backups"));
    private HealthReport? _report;
    private CleanRun? _cleaned;
    private CancellationTokenSource? _work;
    private bool _busy;

    public OverviewPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _privacy = new HealthTile(HealthArea.Privacy, "eye-off", T("Spuren ansehen", "View traces"), ShowPrivacy);
        _space = new HealthTile(HealthArea.Space, "hard-drive", T("Zur Reinigung", "Go to cleaning"), ShowSpace);
        _speed = new HealthTile(HealthArea.Speed, "rocket", T("Zum Autostart", "Go to startup"), () => Navigate(Section.Startup));
        _security = new HealthTile(HealthArea.Security, "shield", T("Zu den Software-Updates", "Go to software updates"), () => Navigate(Section.SoftwareUpdates));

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
        _heroFinal.Children.Add(new TextBlock { Text = T("Endgültig – nichts davon lässt sich zurückholen.", "Permanent – none of it can be brought back."), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }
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

        _speed.IsVisible = _security.IsVisible = !Core.Machines.Machine.IsLinux; // startup programs and updates belong to the desktop and the package manager there
        var tiles = new TilePanel { MinTileWidth = 220, Spacing = 16, Children = { _privacy, _space, _speed, _security } };

        _lastDetail.Themed("MatText.Muted");
        _lastBackup.Themed("MatText.Muted");
        _backupDetail.Themed("MatText.Muted");
        var last = Card("clock", T("Letzter Lauf", "Last run"), new StackPanel { Spacing = 4, Children = { _lastValue, _lastDetail, _lastBackup } }, _lastLink);
        var backups = Card("archive", T("Sicherungen", "Backups"), new StackPanel { Spacing = 4, Children = { _backupValue, _backupDetail } }, _release);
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
        SetBusy(T("Prüfe den Zustand …", "Checking health …"), Core.Machines.Machine.IsLinux
            ? T("Datenschutz und Speicherplatz – verändert wird dabei nichts.", "Privacy and disk space – nothing is changed.")
            : T("Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit – verändert wird dabei nichts.", "Privacy, disk space, speed and security – nothing is changed."));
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
            _message.Show(exception);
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
        _heroTitle.Text = safe > 0 ? F("{0} lassen sich sicher bereinigen", "{0} can be cleaned safely", Ui.FormatSize(safe)) : T("Alles in Ordnung", "All good");
        // the backup clause follows the plan of "Alles bereinigen" (the mode, re-creatable caches, the limit): with the confirmation switched off
        // this is the only text the person sees before the clean
        var preview = safe > 0 && !report.Scan.Cancelled ? CleanService.Preview(report.SafePart) : null;
        var final = preview is not null && !Texts.BacksUp(preview);
        _heroText.Text = report.Scan.Cancelled
            ? T("Die Prüfung wurde abgebrochen – das Ergebnis ist unvollständig.", "The check was cancelled – the result is incomplete.")
            : preview is not null
                ? F("Geprüft {0} · „Alles bereinigen“ nimmt nur Sicheres aus dem Profil „{1}“ – {2}", "Checked {0} · “Clean all” takes only what is safe from the profile “{1}” – {2}",
                    Ui.FormatDateTimeInline(report.CheckedAt), report.ProfileName, Texts.BackupPromise(preview))
                : F("Geprüft {0} · Es gibt nichts, was sich sicher bereinigen ließe.", "Checked {0} · There is nothing that could be cleaned safely.", Ui.FormatDateTimeInline(report.CheckedAt));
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
        SetBusy(T("Bereinige …", "Cleaning …"), "");
        var progress = new Progress<RunProgress>(step => _heroText.Text = step.Files > 0 ? $"{Texts.Count(step.Files, T("Datei", "file"), T("Dateien", "files"))} · {Ui.FormatSize(step.Bytes)}" : step.Location);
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
            _message.Show(exception);
            ShowReport(report);
        }
    }

    /// <summary>After "Alles bereinigen" (and after its "Rückgängig machen"): what went and what lies in the backup now – by the run's backup state.</summary>
    public void ShowCleaned(CleanRun run)
    {
        _cleaned = run;
        _busy = false;
        var restored = run.BackupState is BackupState.Restored or BackupState.PartlyRestored;
        _heroTitle.Text = restored ? T("Wiederhergestellt", "Restored")
            : run.RemovedBytes > 0 ? F("{0} bereinigt", "{0} cleaned", Ui.FormatSize(run.RemovedBytes)) : T("Nichts entfernt", "Nothing removed");
        _heroText.Text = run.HasBackup || restored
            ? Texts.BackupSentence(run) +
              (run.SkippedCount > 0 && !restored
                  ? F(" {0} übersprungen – Einzelheiten im Verlauf.", " {0} skipped – details in History.", Texts.Count(run.SkippedCount, T("Element wurde", "item was"), T("Elemente wurden", "items were")))
                  : "")
            : run.Summary;
        _heroFinal.IsVisible = false;
        _heroBar.IsVisible = false;
        Buttons(check: false, cleanAll: false, recheck: true, done: true);
        _undo.IsEnabled = RevertService.CanRevert(run);
        _space.Show(restored
            ? new HealthSection(HealthArea.Space, HealthState.NotChecked, T("Wiederhergestellt", "Restored"), T("Erneut prüfen für den neuen Stand.", "Check again for the new state."))
            : new HealthSection(HealthArea.Space, HealthState.Good, T("Bereinigt", "Cleaned"), F("{0} frei – erneut prüfen für den neuen Stand.", "{0} free – check again for the new state.", Ui.FormatSize(run.RemovedBytes))));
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
            // as the user, what needs administrator rights through the helper (the system asks) – the result counts both
            var result = await RunRevert.AllAsync(id);
            _message.Show(result.Failed == 0
                ? F("Wiederhergestellt: {0}.", "Restored: {0}.", Texts.Count(result.Restored, T("Element", "item"), T("Elemente", "items")))
                : F("{0} wiederhergestellt, {1} nicht – Einzelheiten im Verlauf.", "{0} restored, {1} not – details in History.",
                    Texts.Count(result.Restored, T("Element", "item"), T("Elemente", "items")), Texts.Count(result.Failed, T("Element", "item"), T("Elemente", "items"))),
                result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
            ShowCleaned(HistoryService.Get(id) ?? result.Run);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    private async Task ReleaseAsync()
    {
        var totals = HistoryService.Totals();
        if (totals.BackupBytes <= 0)
        {
            return;
        }

        var confirmed = await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Sicherungen freigeben?", "Release backups?"), ReleaseQuestion(totals), T("Freigeben", "Release"), isDestructive: true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            var released = CleanService.ReleaseBackups();
            _message.Show(F("{0} freigegeben.", "{0} released.", Ui.FormatSize(released)), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }

        LoadFoot();
    }

    /// <summary>The question of "Sicherungen freigeben": what goes, that the runs can no longer be reverted, and (macOS) the disabled startup entries that go with it.</summary>
    internal static string ReleaseQuestion(HistoryTotals totals) =>
        F("{0} in {1} werden sofort gelöscht – der Platz ist frei, aber diese Läufe lassen sich danach nicht mehr rückgängig machen. Die Protokolle bleiben im Verlauf.",
            "{0} in {1} are deleted at once – the space is free, but these runs can no longer be undone afterwards. The logs stay in History.",
            Ui.FormatSize(totals.BackupBytes), Texts.Count(totals.RevertibleRuns, T("Sicherung", "backup"), T("Sicherungen", "backups"))) +
        Texts.DisabledStartupLoss(StartupService.DisabledInBackupCount());

    /// <summary>Before the first check: the one button, the tiles waiting.</summary>
    private void ShowStart()
    {
        _heroTitle.Text = T("Wie geht es diesem Computer?", "How is this computer doing?");
        _heroText.Text = Core.Machines.Machine.IsLinux
            ? T("Die Zustandsprüfung sucht nach Spuren beim Surfen und nach Platz, der sich sicher freigeben lässt. Verändert wird dabei nichts.",
                "The health check looks for traces of browsing and for space that can be freed safely. Nothing is changed.")
            : T("Die Zustandsprüfung sucht nach Spuren beim Surfen, nach Platz, der sich sicher freigeben lässt, nach Programmen, die den Start bremsen, " +
                "und nach veralteten Programmen. Verändert wird dabei nichts.",
                "The health check looks for traces of browsing, for space that can be freed safely, for programs that slow down the start " +
                "and for outdated programs. Nothing is changed.");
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
        _lastValue.Text = last is null ? T("Noch keine", "None yet") : Ui.FormatDateTime(last.StartedAt);
        _lastDetail.Text = last is null
            ? T("Hier steht, wann zuletzt etwas bereinigt oder geändert wurde und was.", "Here you see when something was last cleaned or changed, and what.")
            : string.Join(" · ", new[] { Texts.Of(last.Kind), last.ProfileName.Length > 0 ? F("Profil „{0}“", "Profile “{0}”", last.ProfileName) : "", Texts.Of(last.Trigger) }.Where(part => part.Length > 0));
        _lastBackup.Text = last is null ? "" : Texts.BackupLine(last);
        _lastLink.IsVisible = last is not null;

        var totals = HistoryService.Totals();
        _backupValue.Text = Ui.FormatSize(totals.BackupBytes);
        _backupDetail.Text = totals.RevertibleRuns == 0
            ? T("Keine Sicherung belegt Platz.", "No backup takes up space.")
            : F("{0} sich rückgängig machen{1}.", "{0} be undone{1}.", Texts.Count(totals.RevertibleRuns, T("Lauf lässt", "run can"), T("Läufe lassen", "runs can")), Texts.NextExpiry(totals));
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
                HealthArea.Privacy => T("Cookies, Verlauf und zuletzt benutzte Dokumente.", "Cookies, history and recently used documents."),
                HealthArea.Space => T("Temporäre Dateien, Caches und der Papierkorb.",
                    Core.Machines.Machine.IsWindows ? "Temporary files, caches and the Recycle Bin." : "Temporary files, caches and the Trash."),
                HealthArea.Speed => T("Programme, die mit dem Computer starten.", "Programs that start with the computer."),
                _ => T("Programme, für die es Updates gibt.", "Programs that have updates."),
            };
            _state.Show(T("Noch nicht geprüft", "Not checked yet"), "Mat.TextFaint");
            _state.IsVisible = true;
            NameIt(_detail.Text);
        }

        public void Show(HealthSection section)
        {
            _headline.Text = section.Headline;
            _detail.Text = section.State == HealthState.NotChecked && section.Detail.Length == 0
                ? F("Wird mit „{0}“ geprüft.", "Checked with “{0}”.", _area == HealthArea.Speed ? T("Autostart", "Startup") : T("Software-Updates", "Software updates"))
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
