using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// The steps the pages Registry and App-Reste share (find → choose → confirm → run → result with "Rückgängig machen"): the check box of a row,
/// the panel while something works, the card of the confirmation and of the result with its notes, and the picture of a page of the other
/// system on its demo computer. One code base for both pages; nothing static but the scene helper. <see cref="ShowInHistory"/> ("Im Verlauf
/// ansehen") serves the clean and overview pages too.
/// </summary>
internal static class ReviewSteps
{
    /// <summary>
    /// What a page says when its background work failed: the reason of the business layer as it is; anything else is logged and named, so the
    /// page never stays "busy".
    /// </summary>
    public static string MessageOf(Exception exception)
    {
        if (exception is BusinessException business)
        {
            return business.Message;
        }

        Log.Error("A step of the page Registry / App-Reste failed", exception);
        return F("Das hat nicht geklappt: {0}", "That did not work: {0}", exception.Message);
    }

    /// <summary>
    /// "Im Verlauf ansehen" – the same icon on every page. A result shows its actions in one order everywhere: the next step (Primary), "Im Verlauf
    /// ansehen", "Rückgängig machen".
    /// </summary>
    public static Button HistoryButton() => PageLayout.Button("list", T("Im Verlauf ansehen", "View in history"));

    /// <summary>"Rückgängig machen" of a result – the same icon on every page.</summary>
    public static Button UndoButton() => PageLayout.Button("restore", T("Rückgängig machen", "Undo"));

    /// <summary>"Ohne Sicherung fortfahren" – removes without a way back: the danger style on every page and in the confirmation of a clean.</summary>
    public static Button WithoutBackupButton() =>
        new Button { Content = new IconLabel { Icon = "alert", Text = T("Ohne Sicherung fortfahren", "Continue without backup") } }.Themed("MatButton.Danger");

    /// <summary>
    /// The note of a confirmation whose backup would exceed its limit or the free space of its drive (<see cref="Texts.DoesNotFit"/>): the choice
    /// "Ohne Sicherung fortfahren" only where the policy RequireBackup allows it (the button is hidden otherwise).
    /// </summary>
    public static string OverLimitNote(BackupPlan plan) => AccessGuard.CanRemoveWithoutBackup
        ? F("{0} Ohne Sicherung fortfahren oder die Auswahl verkleinern?", "{0} Continue without backup or make the selection smaller?", Texts.DoesNotFit(plan))
        : F("{0} Ein Administrator hat die Sicherung vorgeschrieben – bitte die Auswahl verkleinern.",
            "{0} An administrator has made the backup mandatory – please make the selection smaller.", Texts.DoesNotFit(plan));

    /// <summary>The title of <see cref="OverLimitNote"/>: the backup's limit is reached, or its drive has no room left.</summary>
    public static string OverLimitTitle(BackupPlan plan) => plan.IsShortOfSpace ? T("Laufwerk der Sicherung voll", "Backup drive full") : T("Sicherung voll", "Backup full");

    /// <summary>"Im Verlauf ansehen": the run of the page in its detail (without one the list of "Verlauf").</summary>
    public static void ShowInHistory(Control page, CleanRun? run)
    {
        if (Ui.WindowOf(page) is not MainWindow window)
        {
            return;
        }

        if (run is not null)
        {
            window.ShowRun(run.Id);
            return;
        }

        window.Show(Section.History);
    }

    /// <summary>The check box of a row (its words are the name for screen readers).</summary>
    public static CheckBox Check(bool isChecked, bool isEnabled, string name, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = isChecked, IsEnabled = isEnabled, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, name);
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    /// <summary>
    /// A cell of two lines that never wrap (a row stays one height): the first in the text colour (<paramref name="strong"/>: semi-bold), the second
    /// small and muted; an icon before the first when given. Both lines end in "…" when they are too long – the whole text is the tool tip.
    /// </summary>
    public static StackPanel TwoLines(string first, string second, string? icon = null, bool strong = true)
    {
        var panel = DataTable.TwoLines(first, second, icon, strong);
        ToolTip.SetTip(panel, second.Length > 0 ? $"{first}\n{second}" : first);
        return panel;
    }

    /// <summary>
    /// A long registry key or path, its middle left out ("HKLM\…\App Paths\OldTool.exe", "C:\Users\…\Programs\OldTool\OldTool.lnk"): the start
    /// says where, the end what. The 32-bit view stays visible (WOW6432Node).
    /// </summary>
    public static string Shorten(string path, int tail = 2)
    {
        var separator = path.Contains('\\') ? '\\' : '/';
        var parts = path.Split(separator);
        var head = parts.Length > 2 && parts[2].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? 3
            : parts.Length > 1 && parts[0].EndsWith(':') ? 2
            : 1;
        return parts.Length <= head + tail + 1 ? path : string.Join(separator, [.. parts[..head], "…", .. parts[^tail..]]);
    }

    /// <summary>
    /// A card of a step: an icon in its state colour, the title, a muted line under it, then the content (facts, notes) – left in the space of the
    /// table, never wider than a line can be read.
    /// </summary>
    public static Border Card(string icon, string iconColor, string title, string subtitle, params Control[] content)
    {
        var mark = new Border
        {
            Width = 44,
            Height = 44,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new MatIcon { Icon = icon, Size = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, iconColor),
        }.Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var line = new TextBlock { Text = subtitle, TextWrapping = TextWrapping.Wrap, IsVisible = subtitle.Length > 0 }.Themed("MatText.Muted");
        var head = new DockPanel { Children = { mark, new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { heading, line } } } };
        DockPanel.SetDock(mark, Dock.Left);
        var column = new StackPanel { Spacing = 18, Children = { head } };
        column.Children.AddRange(content);
        var card = new Border { Child = column, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top }.Themed("MatCard");
        card.Padding = new Thickness(24, 22); // after the theme: a calm card, more room than a row
        AutomationProperties.SetName(card, title);
        return card;
    }

    /// <summary>A note of a card: an icon in its state colour and a sentence (never colour alone: the sentence says it).</summary>
    public static Control Note(string icon, string iconColor, string title, string text)
    {
        var mark = new MatIcon { Icon = icon, Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) }.Use(MatIcon.ForegroundProperty, iconColor);
        var words = new TextBlock { TextWrapping = TextWrapping.Wrap };
        words.Inlines!.Add(new Avalonia.Controls.Documents.Run(title + "  ") { FontWeight = FontWeight.SemiBold });
        words.Inlines.Add(new Avalonia.Controls.Documents.Run(text));
        var note = new DockPanel { Children = { mark, words } };
        DockPanel.SetDock(mark, Dock.Left);
        AutomationProperties.SetName(note, $"{title} {text}");
        return note;
    }

    /// <summary>The notes of a card, with a hairline above them.</summary>
    public static Control Notes(params Control[] notes)
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 2, 0, 0) };
        panel.Children.AddRange(notes);
        return new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 16, 0, 0), Child = panel }.Use(Border.BorderBrushProperty, "Mat.Border");
    }

    /// <summary>The facts of a card (what will be changed: label and value).</summary>
    public static MatFacts Facts(IEnumerable<MatFact> facts) => new() { Facts = [.. facts], LabelWidth = 320 };

    /// <summary>
    /// The picture of a page: on a computer of <paramref name="platform"/> as it is; on the other system the scene works on the demo computer of
    /// <paramref name="platform"/> (the menu stays the one of this system) and gives the machine back afterwards.
    /// </summary>
    public static SnapshotScene OnDemoOf(OsPlatform platform, string name, Action<MainWindow> show, Action<MainWindow>? leave = null)
    {
        MachineContext? previous = null;
        return new SnapshotScene(name, window =>
        {
            if (Machine.Platform != platform)
            {
                previous = Machine.Current;
                Machine.UseDemo(platform);
                window.ShowMachine();
            }

            show(window);
        })
        {
            Leave = window =>
            {
                leave?.Invoke(window);
                if (previous is not null)
                {
                    Machine.Use(previous);
                    previous = null;
                    window.ShowMachine();
                }
            },
        };
    }
}

/// <summary>What a page shows while it finds or changes something: its icon, what it does, the step it is at, a running bar.</summary>
internal sealed class ProgressPanel : StackPanel
{
    private readonly MatIcon _icon = new() { Size = 36, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _step = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public ProgressPanel()
    {
        Spacing = 12;
        Width = 380;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 0, 40);
        _icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _step.Themed("MatText.Muted");
        _step.TextWrapping = TextWrapping.NoWrap;
        var bar = new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 6, 0, 0) }.Themed("MatProgress");
        Children.Add(_icon);
        Children.Add(_title);
        Children.Add(_step);
        Children.Add(bar);
    }

    /// <summary>Shows what is being done.</summary>
    public void Show(string icon, string title, string step = "")
    {
        _icon.Icon = icon;
        _title.Text = title;
        Step = step;
    }

    public string Title => _title.Text ?? "";

    /// <summary>The step it is at ("Ungültige Programmpfade").</summary>
    public string Step
    {
        get => _step.Text ?? "";
        set => _step.Text = value;
    }
}
