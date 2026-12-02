using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Controls;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>The generic controls of the scaffolding: the action bar's names of icon-only buttons, the log with carriage returns, the empty state.</summary>
public sealed class ControlTests
{
    [AvaloniaFact]
    public void A_button_with_only_its_icon_is_named_by_its_current_words_and_a_tooltip_of_its_own_stays()
    {
        using var data = new TestData();
        var toggle = PageLayout.Button("play", "Starten");
        var own = PageLayout.Button("upload", "Bereitstellen");
        ToolTip.SetTip(own, "Stellt die Sicherung bereit");
        var bar = new ActionBar
        {
            Children =
            {
                PageLayout.Button("eye", "Öffnen mit langem Text"), PageLayout.Button("copy", "Duplizieren mit langem Text"), toggle, own,
            },
        };
        var window = new Window { Width = 220, Height = 200, Content = bar };
        window.Show();
        Settle(window);
        Assert.True(bar.CompactCount >= 2);
        Assert.False(((IconLabel)toggle.Content!).IsTextVisible);
        Assert.Equal("Starten", ToolTip.GetTip(toggle));
        Assert.Equal("Starten", AutomationProperties.GetName(toggle));
        Assert.Equal("Stellt die Sicherung bereit", ToolTip.GetTip(own));
        Assert.Equal("Bereitstellen", AutomationProperties.GetName(own));

        // the words change (Starten → Stoppen) while the button shows only its icon
        toggle.Content = new IconLabel { Icon = "stop", Text = "Stoppen" };
        Settle(window);
        Assert.False(((IconLabel)toggle.Content!).IsTextVisible);
        Assert.Equal("Stoppen", ToolTip.GetTip(toggle));
        Assert.Equal("Stoppen", AutomationProperties.GetName(toggle));

        // wide again: the words are back, the bar takes back what it gave, the page's tooltip stays
        window.Width = 1600;
        Settle(window);
        Assert.Equal(0, bar.CompactCount);
        Assert.Null(ToolTip.GetTip(toggle));
        Assert.Null(AutomationProperties.GetName(toggle));
        Assert.Equal("Stellt die Sicherung bereit", ToolTip.GetTip(own));
        Assert.Null(AutomationProperties.GetName(own));
        window.Close();
    }

    [AvaloniaFact]
    public void A_log_line_with_carriage_returns_is_one_line_and_the_error_lines_stay_in_place()
    {
        using var data = new TestData();
        var log = new LogView("Logs");
        var window = new Window { Width = 600, Height = 400, Content = log };
        window.Show();
        log.Append(
        [
            new LogLine(null, "start", false),
            new LogLine(null, "10%\r50%\r100%", false),
            new LogLine(null, "fehler eins", true),
            new LogLine(null, "zwei\nZeilen\r", false),
            new LogLine(null, "fehler zwei", true),
        ]);
        Assert.Equal(6, log.LineCount);
        Assert.Equal(log.LineCount, log.Editor.Document.LineCount);
        Assert.Equal("start\n100%\nfehler eins\nzwei\nZeilen\nfehler zwei", log.Text);
        Assert.Equal([false, false, true, false, false, true], Enumerable.Range(1, 6).Select(log.IsErrorLine));

        // the oldest lines go: the document keeps exactly MaxLines
        log.MaxLines = 4;
        log.Append([new LogLine(null, "a\rb", true)]);
        Assert.Equal(4, log.LineCount);
        Assert.Equal(4, log.Editor.Document.LineCount);
        Assert.Equal("zwei\nZeilen\nfehler zwei\nb", log.Text);
        Assert.Equal([false, false, true, true], Enumerable.Range(1, 4).Select(log.IsErrorLine));
        window.Close();
    }

    [AvaloniaFact]
    public void The_name_of_a_two_line_cell_ends_in_an_ellipsis_inside_its_column_and_never_runs_into_the_next()
    {
        using var data = new TestData();
        const string key = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs\C:\Program Files\OldTool\Shared\OldTool.Core.dll";
        var cell = DataTable.TwoLines(key, @"C:\Program Files\OldTool\Shared", "registry");
        var listed = Pages.TableCells.TwoLines(key, "kurz", "folder");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("160,160,*") };
        Grid.SetColumn(listed, 1);
        grid.Children.Add(cell);
        grid.Children.Add(listed);
        var window = new Window { Width = 600, Height = 200, Content = grid };
        window.Show();
        Settle(window);

        // the name gets the width of its column (a horizontal StackPanel would give it its whole text width)
        foreach (var twoLines in new[] { cell, listed })
        {
            var title = DataTable.TitleOf(twoLines);
            Assert.True(title.Bounds.Right <= 160.5, $"the name ends at {title.Bounds.Right}");
            Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, title.TextTrimming);
            Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, title.TextWrapping);
        }

        // the table cells of Verlauf and the settings give a long name its whole text as tool tip
        Assert.Equal(key, ToolTip.GetTip(DataTable.TitleOf(listed)));

        // a badge sits right after a short name ("Eingebaut")
        var named = DataTable.TwoLines("Standard", "", "star");
        var badge = new Border { Child = new TextBlock { Text = "Eingebaut" } };
        DataTable.AddBadge(named, badge);
        window.Content = new Grid { ColumnDefinitions = new ColumnDefinitions("400"), Children = { named } };
        Settle(window);
        Assert.True(badge.Bounds.X < 200, $"the badge stands at {badge.Bounds.X}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_empty_state_shows_its_icon_and_its_line()
    {
        using var data = new TestData();
        var empty = PageLayout.EmptyState("broom", "Noch keine Analyse.");
        var window = new Window { Width = 600, Height = 400, Content = empty };
        window.Show();
        Settle(window);
        Assert.Equal("broom", Assert.IsType<MatDesktop.MatIcon>(empty.Children[0]).Icon);
        Assert.Equal("Noch keine Analyse.", Assert.IsType<TextBlock>(empty.Children[1]).Text);
        window.Close();
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
