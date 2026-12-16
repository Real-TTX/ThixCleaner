using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// One installed program (the detail of "Programme"): the facts of its uninstall entry (Windows) or of its bundle (macOS, with the tab "Reste": what
/// lies in ~/Library under its bundle id and goes with it) and the actions in one line – Im Ordner zeigen, Zurück, &lt;gap&gt; Deinstallieren,
/// Eintrag entfernen (only for an orphaned entry). The page does the work; the view raises the requests.
/// </summary>
public sealed class ProgramDetailView : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly Border _badge = DataTable.Badge("");
    private readonly MatFacts _facts = new() { LabelWidth = 190 };
    private readonly TabControl _tabs = new();
    private readonly TabItem _leftoverTab;
    private readonly TabItem _overviewTab = new() { Header = T("Übersicht", "Overview") };
    private readonly ScrollViewer _overview;
    private readonly ContentControl _body = new();
    private readonly DataTable _leftovers;
    private readonly TextBlock _leftoverSum = new() { Margin = new Thickness(0, 12, 0, 10) };
    private readonly Button _reveal = PageLayout.Button("folder-open", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _back = PageLayout.Back();
    private readonly Button _uninstall = PageLayout.Delete(T("Deinstallieren", "Uninstall"));
    private readonly Button _removeEntry = PageLayout.Delete(T("Eintrag entfernen", "Remove entry"));

    public ProgramDetailView()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        var icon = new MatIcon { Icon = "box", Size = 22, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _title.Themed("MatText.PageTitle");
        _badge.VerticalAlignment = VerticalAlignment.Center;
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { icon, _title, _badge } };
        _subtitle.Themed("MatText.Muted");
        var header = new StackPanel { Spacing = 4, Children = { titleLine, _subtitle } };

        var card = new Border
        {
            Child = _facts,
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(20, 6),
            Margin = new Thickness(0, 12, 0, 0),
        }.Themed("MatCard");
        _leftovers = new DataTable(
        [
            new TableColumn(T("Rest", "Leftover"), new GridLength(1, GridUnitType.Star), row => DataTable.TwoLines(((ProgramLeftover)row).Name, ((ProgramLeftover)row).Root,
                ((ProgramLeftover)row).IsFolder ? "folder" : "file")),
            new TableColumn(T("Größe", "Size"), new GridLength(110), row => DataTable.Text(Ui.FormatSize(((ProgramLeftover)row).Bytes)), HorizontalAlignment.Right),
        ], T("Reste", "Leftovers"), pageSize: 50)
        {
            KeyOf = row => ((ProgramLeftover)row).Path,
            EmptyText = T("Keine Reste in ~/Library.", "No leftovers in ~/Library."),
        };
        _leftoverSum.Themed("MatText.Muted");
        var leftoverPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        leftoverPanel.Children.Add(_leftoverSum);
        Grid.SetRow(_leftovers, 1);
        leftoverPanel.Children.Add(_leftovers);
        _leftoverTab = PageLayout.Tab(T("Reste", "Leftovers"), leftoverPanel, scroll: false);
        _overview = new ScrollViewer { Content = card, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _tabs.Items.Add(_overviewTab);
        _tabs.Items.Add(_leftoverTab);

        ActionBar.SetSeparated(_removeEntry, false);
        ((IconLabel)_removeEntry.Content!).Icon = "x";
        _reveal.Click += (_, _) => RevealRequested?.Invoke(this, EventArgs.Empty);
        _back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _uninstall.Click += (_, _) => UninstallRequested?.Invoke(this, EventArgs.Empty);
        _removeEntry.Click += (_, _) => RemoveEntryRequested?.Invoke(this, EventArgs.Empty);
        Content = PageLayout.Form(header, Message, _body, new ActionBar { Children = { _reveal, _back, _uninstall, _removeEntry } });
    }

    public event EventHandler? RevealRequested;

    public event EventHandler? BackRequested;

    public event EventHandler? UninstallRequested;

    public event EventHandler? RemoveEntryRequested;

    public InfoBar Message { get; } = new();

    public InstalledProgram? Program { get; private set; }

    public MatFacts Facts => _facts;

    public Button UninstallButton => _uninstall;

    public Button RemoveEntryButton => _removeEntry;

    /// <summary>Shows the program (its leftovers on macOS); <paramref name="busy"/> while an action runs.</summary>
    public void Show(InstalledProgram program, bool busy)
    {
        var changed = Program?.Id != program.Id;
        Program = program;
        _title.Text = program.Name;
        var badge = program.IsOrphaned ? T("Verwaist", "Orphaned") : program.IsProtected ? T("Geschützt", "Protected") : "";
        ((TextBlock)_badge.Child!).Text = badge;
        _badge.IsVisible = badge.Length > 0;
        _subtitle.Text = string.Join(" · ", new[] { program.Publisher, program.Version.Length > 0 ? F("Version {0}", "Version {0}", program.Version) : "" }.Where(part => part.Length > 0));
        _facts.Facts = FactsOf(program);

        var leftovers = Machine.IsMacOS ? ProgramService.LeftoversOf(program) : [];
        ArrangeBody(Machine.IsMacOS);
        _leftoverTab.Header = leftovers.Count > 0 ? F("Reste ({0})", "Leftovers ({0})", leftovers.Count) : T("Reste", "Leftovers");
        _leftovers.Items = [.. leftovers];
        _leftoverSum.Text = leftovers.Count == 0
            ? T("In ~/Library liegt nichts unter der Bundle-ID dieser App.", "Nothing in ~/Library lies under the bundle ID of this app.")
            : F("{0} mit {1} – sie gehen beim Deinstallieren mit in die Sicherung.", "{0} with {1} – they go into the backup along with the app when you uninstall it.",
                Texts.Count(leftovers.Count, T("Rest", "leftover"), T("Reste", "leftovers")), Ui.FormatSize(leftovers.Sum(leftover => leftover.Bytes)));
        if (changed)
        {
            _tabs.SelectedIndex = 0;
            Message.Hide();
        }

        var allowed = AccessGuard.CanUninstall;
        _uninstall.IsVisible = program.CanUninstall;
        _removeEntry.IsVisible = program.CanRemoveEntry;
        _uninstall.IsEnabled = _removeEntry.IsEnabled = !busy && allowed;
        _reveal.IsEnabled = !busy && ProgramService.RevealPathOf(program) is not null;
        if (!changed)
        {
            return;
        }

        if (!allowed)
        {
            Message.Show(T("Das Deinstallieren hat ein Administrator abgeschaltet (Richtlinie DisableUninstall).",
                "An administrator has turned off uninstalling (policy DisableUninstall)."), InfoSeverity.Info);
        }
        else if (program.IsProtected)
        {
            Message.Show(program.ProtectedReason, InfoSeverity.Info);
        }
        else if (program.IsOrphaned)
        {
            Message.Show(T("Das Programm ist nicht mehr da – sein Ordner und sein Deinstallationsprogramm fehlen. „Eintrag entfernen“ räumt den Eintrag weg.",
                    "The program is gone – its folder and its uninstaller are missing. “Remove entry” clears the entry away."),
                InfoSeverity.Warning);
        }
        else if (Machine.IsWindows && !program.CanUninstall)
        {
            Message.Show(T("Das Deinstallationsprogramm des Herstellers fehlt.", "The vendor’s uninstaller is missing."), InfoSeverity.Warning);
        }
    }

    /// <summary>macOS has two areas (Übersicht, Reste) and so tabs; Windows has only the facts – without a tab of its own.</summary>
    private void ArrangeBody(bool withTabs)
    {
        if (withTabs == (_body.Content == _tabs) && _body.Content is not null)
        {
            return;
        }

        _body.Content = null;
        _overviewTab.Content = null;
        if (withTabs)
        {
            _overviewTab.Content = _overview;
            _body.Content = _tabs;
        }
        else
        {
            _body.Content = _overview;
        }
    }

    private static List<MatFact> FactsOf(InstalledProgram program)
    {
        var facts = new List<MatFact>
        {
            new(T("Herausgeber", "Publisher"), program.Publisher.Length > 0 ? program.Publisher : T("Unbekannt", "Unknown")),
            new(T("Version", "Version"), program.Version.Length > 0 ? program.Version : T("Unbekannt", "Unknown")),
            new(Machine.IsMacOS ? T("Hinzugefügt am", "Added on") : T("Installiert am", "Installed on"), program.InstallDate is { } date ? Ui.FormatDate(date) : T("Unbekannt", "Unknown")),
            new(T("Größe", "Size"), program.SizeBytes is { } size ? Ui.FormatSize(size) : T("Unbekannt", "Unknown")),
            new(T("Für", "For"), Texts.Of(program.Scope)),
        };

        if (Machine.IsMacOS)
        {
            facts.Add(new MatFact(T("Bundle-ID", "Bundle ID"), program.BundleId.Length > 0 ? program.BundleId : "–", IsMono: true));
            facts.Add(new MatFact(T("Ort", "Location"), program.BundlePath, IsMono: true));
            return facts;
        }

        facts.Add(new MatFact(T("Programmordner", "Program folder"), program.InstallLocation.Length == 0 ? T("Nicht angegeben", "Not stated")
            : program.InstallLocationExists == false ? F("{0} (fehlt)", "{0} (missing)", program.InstallLocation) : program.InstallLocation, IsMono: program.InstallLocation.Length > 0));
        facts.Add(new MatFact(T("Deinstallieren mit", "Uninstall with"), program.UninstallCommand.Length > 0 ? program.UninstallCommand : "–", IsMono: true));
        if (program.QuietUninstallCommand.Length > 0)
        {
            facts.Add(new MatFact(T("Ohne Rückfragen", "Without questions"), program.QuietUninstallCommand, IsMono: true));
        }

        facts.Add(new MatFact(T("Deinstallationsprogramm", "Uninstaller"), program.UninstallerExists switch
        {
            true => T("Vorhanden", "Present"),
            false => T("Fehlt", "Missing"),
            _ => T("Ein Programm von Windows (MsiExec)", "A program of Windows (MsiExec)"),
        }));
        facts.Add(new MatFact(T("Eintrag", "Entry"), program.RegistryKey, IsMono: true));
        if (program.Is32Bit)
        {
            facts.Add(new MatFact(T("Ansicht", "View"), T("32 Bit (WOW6432Node)", "32-bit (WOW6432Node)")));
        }

        return facts;
    }
}
