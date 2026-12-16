using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// ThixCleaner in English (MatDesign docs/LANGUAGES.md, section 6): every picture of the snapshots – every page of both systems with the samples and the
/// demo history, its confirmations, results, details and tabs, the settings, the setup and the notification – and the settings tabs and forms that have no
/// picture show no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears:
/// the text of a text block, the content and header of a control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint
/// of MatDesktop's rows and fields. What the demo computer and the samples hold (file and folder names, programs, the profiles, the runs of the demo history
/// with their summaries and messages) is data and stays as it is: <see cref="IsData"/>.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose, with the reason.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "Deutsch", // the name of a language in itself (the setting Language)
    };

    /// <summary>Names of files and folders of the demo computer that a page shows (DemoMachine.Disk: the duplicates of Anna's documents).</summary>
    private static readonly string[] DemoNames = ["Präsentation Q3.pptx"];

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|wurde|alle|Alle|Datei|Dateien|Ordner|Sicherung|Sicherungen|Lauf|Läufe|Verlauf|Reinigung|Bereinigen|bereinigt|Profil|Ausnahme|Ausnahmen|Zeitplan|Gerät|Geräte|Einstellungen|Speichern|Zurück|Abbrechen|Papierkorb|Suche|Suchen|Programme|Eintrag|Einträge|Speicher|Duplikate|Analysieren|Anwenden|Geändert|Empfohlen|Verwaltet|Neu|Strg|Uhr|Anmelden|Trennen|Verbindungen?|Zustand|Werte?|Elemente?|Fehler|Heute|Gestern|Tage|Stunden|Minuten)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_picture_of_the_snapshots_speaks_english()
    {
        // a result kept once per process (an earlier test made it in German) is made again in English
        App.ApplyLanguage("en");
        Assert.False(MatLanguage.IsGerman);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        HashSet<string>? data = null;
        Snapshot.ThemesForTests = ["light"];
        Snapshot.InspectForTests = (picture, topLevel) =>
        {
            // the samples and the demo history exist once the pictures begin (the snapshot makes them on the demo computer)
            data ??= DataTexts();
            Collect(picture, topLevel, data, found);
        };
        try
        {
            Snapshot.Render(Path.Combine(_data.Folder, "pictures"));
        }
        finally
        {
            Snapshot.InspectForTests = null;
            Snapshot.ThemesForTests = null;
        }

        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_settings_tabs_without_a_picture_speak_english()
    {
        App.ApplyLanguage("en");
        SampleData.Create();
        var data = DataTexts();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = new MainWindow();
        window.ShowFromTray();
        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.BackupTab, SettingsPage.ExclusionsTab, SettingsPage.CookiesTab, SettingsPage.ScheduleTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
        {
            window.ShowSettings(tab);
            Settle(window);
            Collect($"Settings, {tab}", window, data, found);
        }

        window.ShowAbout();
        Settle(window);
        Collect("About", window, data, found);
        window.IsExiting = true;
        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        App.ApplyLanguage("en");
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    private static void Collect(string where, TopLevel topLevel, HashSet<string> data, SortedSet<string> found)
    {
        foreach (var text in TextsOf(topLevel))
        {
            if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
            {
                found.Add($"{where}: {text}");
            }
        }
    }

    private static void Settle(TopLevel topLevel)
    {
        for (var round = 0; round < 8; round++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            topLevel.UpdateLayout();
        }
    }

    /// <summary>The words of the samples and the demo history (profiles, exclusions, cookies, the runs with their items): data, not texts of the program.</summary>
    private static HashSet<string> DataTexts()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            words.Add(part);
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', ',', '(', ')', '„', '“', '"'))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        foreach (var name in DemoNames)
        {
            Add(name);
        }

        foreach (var profile in ProfileService.List())
        {
            Add(profile.Name);
            Add(profile.Description);
        }

        foreach (var rule in ExclusionService.List())
        {
            Add(rule.Value);
            Add(rule.Note);
        }

        foreach (var keep in CookieKeepService.List())
        {
            Add(keep.Domain);
            Add(keep.Note);
        }

        foreach (var run in HistoryService.Runs(new RunQuery { PageSize = 1000 }).Runs)
        {
            Add(run.ProfileName);
            Add(run.DeviceName);
            Add(run.Summary);
            foreach (var item in HistoryService.Items(run.Id))
            {
                Add(item.Location);
                Add(item.Message);
            }
        }

        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(TopLevel window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
