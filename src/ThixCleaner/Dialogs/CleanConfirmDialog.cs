using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Dialogs;

/// <summary>What the person answered to the confirmation of a clean.</summary>
public enum CleanDecision
{
    Cancel,
    Clean,

    /// <summary>"Ohne Sicherung fortfahren": what does not fit into the backup goes without one.</summary>
    CleanWithoutBackup,
}

/// <summary>
/// The confirmation of a clean as a sheet over the page (docs/DESIGN.md › UI 2): how much goes, what goes into the backup until when, what is
/// "Endgültig", what asks for administrator rights and what is skipped (a running browser: with "Erneut prüfen" once it is closed), and – when the
/// backup would exceed its limit – "Ohne Sicherung fortfahren". Buttons in one line, positive to negative; Esc cancels. It lies in the page (the
/// pictures and the tests see it), not in a window of its own. Several pages may each show their own.
/// </summary>
public sealed class CleanConfirmSheet : Grid
{
    private readonly TaskCompletionSource<CleanDecision> _decision = new();
    private readonly Func<CleanPreview> _preview;
    private readonly Border _card = new() { Width = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private CleanConfirmSheet(Func<CleanPreview> preview)
    {
        _preview = preview;
        Focusable = true;
        this.Use(BackgroundProperty, "Mat.Overlay");
        _card.Themed("MatCard");
        _card.Padding = new Thickness(28, 24);
        _card.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        Children.Add(_card);
        Build(preview());
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Decide(CleanDecision.Cancel);
            }
        };
    }

    /// <summary>The preview shown now (tests).</summary>
    public CleanPreview Preview { get; private set; } = null!;

    /// <summary>The primary button ("Reinigen" or "Ohne Sicherung fortfahren"; tests).</summary>
    public Button? ConfirmButton { get; private set; }

    public Button CancelButton { get; private set; } = null!;

    /// <summary>The backup line with its icon (tests: "restore" only when something goes into the backup).</summary>
    public DockPanel BackupLine { get; private set; } = null!;

    /// <summary>"Erneut prüfen" while a browser that must be closed runs (null otherwise).</summary>
    public Button? RecheckButton { get; private set; }

    /// <summary>The sheet shown on a host now (null: none).</summary>
    public static CleanConfirmSheet? Current(Panel host) => host.Children.OfType<CleanConfirmSheet>().LastOrDefault();

    /// <summary>
    /// Shows the confirmation over <paramref name="host"/> and waits for the answer. <paramref name="preview"/> is asked again by "Erneut prüfen" (the
    /// page looks at the running programs again).
    /// </summary>
    public static Task<CleanDecision> ShowAsync(Panel host, Func<CleanPreview> preview)
    {
        var sheet = new CleanConfirmSheet(preview);
        host.Children.Add(sheet);
        sheet.Focus();
        (sheet.ConfirmButton ?? sheet.CancelButton).Focus();
        return sheet._decision.Task;
    }

    public void Decide(CleanDecision decision)
    {
        if (Parent is Panel host)
        {
            host.Children.Remove(this);
        }

        _decision.TrySetResult(decision);
    }

    private void Build(CleanPreview preview)
    {
        Preview = preview;
        var settings = SettingsService.Get();
        var (cookies, entries) = Texts.RowsOf(preview.Cleaned);
        var what = Texts.WhatOf(preview.Files, cookies, entries);
        var areas = Texts.Count(preview.Cleaned.Count, T("Bereich", "area"), T("Bereichen", "areas"));
        var title = new TextBlock
        {
            Text = preview.Bytes > 0 ? F("{0} bereinigen?", "Clean {0}?", Ui.FormatSize(preview.Bytes)) : T("Jetzt bereinigen?", "Clean now?"),
            FontSize = MatTokens.Type.FsXl,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        var subtitle = new TextBlock { Text = what.Length > 0 ? F("{0} – aus {1}.", "{0} – from {1}.", what, areas) : F("Aus {0}.", "From {0}.", areas), Margin = new Thickness(0, 4, 0, 18) }.Themed("MatText.Muted");
        var lines = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 0, 22) };
        // the green "restore" only when something really goes into the backup; when nothing does, the line itself says "endgültig"
        var backsUp = Texts.BacksUp(preview);
        BackupLine = Line(backsUp ? "restore" : "alert", backsUp ? "Mat.SuccessText" : "Mat.DangerText", Texts.BackupOf(preview));
        lines.Children.Add(BackupLine);
        if (preview.Final.Count > 0 && backsUp)
        {
            lines.Children.Add(Line("alert", "Mat.DangerText", F("Endgültig – lässt sich nicht zurückholen: {0}.", "Permanent – cannot be brought back: {0}.", Texts.NamesOf(preview.Final))));
        }

        if (preview.NeedsAdmin.Count > 0)
        {
            var system = Core.Machines.Machine.IsMacOS ? "macOS" : Core.Machines.Machine.IsLinux ? "Linux" : "Windows";
            lines.Children.Add(Line("shield", "Mat.InfoText", F("{0} fragt nach Administratorrechten für: {1}.", "{0} asks for administrator rights for: {1}.", system, Texts.NamesOf(preview.NeedsAdmin))));
        }

        var blocked = preview.Skipped.Where(finding => finding.State == FindingState.Blocked).ToList();
        foreach (var group in blocked.GroupBy(finding => finding.Cleaner.Group))
        {
            var names = string.Join(", ", group.Select(finding => finding.Cleaner.Name));
            var ask = settings.CloseBrowsers == BrowserCloseMode.Ask;
            lines.Children.Add(Line("pause", "Mat.WarningText", ask
                ? F("{0} läuft – bitte schließen, sonst wird Folgendes übersprungen: {1}.", "{0} is running – please close it, otherwise this is skipped: {1}.", group.Key, names)
                : F("{0} läuft – übersprungen wird: {1}.", "{0} is running – skipped: {1}.", group.Key, names)));
        }

        var unreadable = preview.Skipped.Where(finding => finding.State == FindingState.NoAccess).ToList();
        if (unreadable.Count > 0)
        {
            lines.Children.Add(Line("lock", "Mat.WarningText", F("Wird übersprungen (nicht lesbar): {0}.", "Skipped (unreadable): {0}.", Texts.NamesOf(unreadable))));
        }

        var decision = preview.Plan.NeedsDecision;
        if (decision)
        {
            lines.Children.Add(Line("alert", "Mat.WarningText", Pages.ReviewSteps.OverLimitNote(preview.Plan)));
        }

        var actions = new ActionBar();
        ConfirmButton = null;
        if (!decision)
        {
            ConfirmButton = PageLayout.Primary("broom", T("Reinigen", "Clean"));
            ConfirmButton.IsDefault = true;
            ConfirmButton.Click += (_, _) => Decide(CleanDecision.Clean);
            ConfirmButton.IsEnabled = preview.Cleaned.Count > 0;
            actions.Children.Add(ConfirmButton);
        }
        else if (AccessGuard.CanRemoveWithoutBackup)
        {
            ConfirmButton = Pages.ReviewSteps.WithoutBackupButton();
            ConfirmButton.Click += (_, _) => Decide(CleanDecision.CleanWithoutBackup);
            actions.Children.Add(ConfirmButton);
        }

        RecheckButton = null;
        if (blocked.Count > 0 && settings.CloseBrowsers == BrowserCloseMode.Ask)
        {
            RecheckButton = PageLayout.Button("refresh", T("Erneut prüfen", "Check again"));
            RecheckButton.Click += (_, _) => Build(_preview());
            actions.Children.Add(RecheckButton);
        }

        CancelButton = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        CancelButton.Click += (_, _) => Decide(CleanDecision.Cancel);
        actions.Children.Add(CancelButton);
        _card.Child = new StackPanel { Children = { title, subtitle, lines, actions } };
        AutomationProperties.SetName(this, title.Text);
    }

    /// <summary>One line of the sheet: an icon in a state colour and the sentence (the words say it, the colour only helps).</summary>
    private static DockPanel Line(string icon, string color, string text)
    {
        var mark = new MatIcon { Icon = icon, Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) }.Use(MatIcon.ForegroundProperty, color);
        DockPanel.SetDock(mark, Dock.Left);
        return new DockPanel { Children = { mark, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } } };
    }
}
