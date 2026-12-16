using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// One tweak (the detail of "Tweaks", docs/DESIGN.md › Tweaks): its state and badges in the header, the tabs Übersicht (what it does, what to know,
/// the facts) | Änderungen (every value with its place, now, applied and standard) | Verlauf (the runs that changed it) and the actions in one line –
/// Anwenden, Im Verlauf ansehen (on the tab Verlauf), Zurück, &lt;gap&gt; Auf Standard zurücksetzen. What does not apply is hidden (a managed tweak,
/// the policy DisableTweaks, a tweak already applied or at its standard). The page does the work; the view raises the requests.
/// </summary>
public sealed class TweakDetailView : UserControl
{
    public const string OverviewTab = "Übersicht";

    public const string ChangesTab = "Änderungen";

    public const string HistoryTab = "Verlauf";

    // the tabs' keys above stay constants (SelectTab's switch, the pictures, the tests); their headers are the words of the language
    private static string OverviewHeader => T("Übersicht", "Overview");

    private static string ChangesHeader => T("Änderungen", "Changes");

    private static string HistoryHeader => T("Verlauf", "History");

    private readonly MatIcon _icon = new() { Size = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly StatePill _state = new();
    private readonly StackPanel _badges = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _description = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsLg };
    private readonly StackPanel _notes = new() { Spacing = 12 };
    private readonly Control _notesBlock;
    private readonly MatFacts _facts = new() { LabelWidth = 190 };
    private readonly TabControl _tabs = new();
    private readonly TabItem _overviewTab;
    private readonly TabItem _changesTab;
    private readonly TabItem _historyTab;
    private readonly DataTable _changes;
    private readonly TextBlock _changesIntro = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 12), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DataTable _history;
    private readonly Button _apply = PageLayout.Primary("check", T("Anwenden", "Apply"));
    private readonly Button _openRun = ReviewSteps.HistoryButton();
    private readonly Button _back = PageLayout.Back();
    private readonly Button _reset = TweaksPage.ResetButton();
    private bool _busy;

    public TweakDetailView()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _title.Themed("MatText.PageTitle");
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _state.VerticalAlignment = VerticalAlignment.Center;
        var titleLine = new DockPanel();
        foreach (var part in new Control[] { _icon, _state, _badges })
        {
            part.Margin = new Thickness(part == _icon ? 0 : 14, 0, part == _icon ? 12 : 0, 0);
            DockPanel.SetDock(part, part == _icon ? Dock.Left : Dock.Right);
        }

        // the icon at the left, the title, then the state and the badges right after it (a long title ends in "…" before them)
        titleLine.HorizontalAlignment = HorizontalAlignment.Left;
        titleLine.Children.Add(_icon);
        titleLine.Children.Add(_badges);
        titleLine.Children.Add(_state);
        titleLine.Children.Add(_title);
        _subtitle.Themed("MatText.Muted");
        _subtitle.TextWrapping = TextWrapping.Wrap;
        var header = new StackPanel { Spacing = 4, Children = { titleLine, _subtitle } };

        // Übersicht: what it does and what to know in a calm card, the facts in a second one
        _notesBlock = ReviewSteps.Notes(_notes);
        var about = new Border
        {
            Child = new StackPanel { Spacing = 16, Children = { _description, _notesBlock } },
            Padding = new Thickness(24, 20),
        }.Themed("MatCard");
        about.Padding = new Thickness(24, 20); // after the theme
        var facts = new Border { Child = _facts, Padding = new Thickness(20, 6) }.Themed("MatCard");
        facts.Padding = new Thickness(20, 6);
        _overviewTab = PageLayout.Tab(OverviewHeader, new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(0, 14, 0, 8),
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { about, facts },
        });

        // Änderungen: every value of the tweak on this machine
        _changes = new DataTable(
        [
            new TableColumn(T("Wert", "Value"), new GridLength(2.4, GridUnitType.Star), row => ValueCell((TweakChangeState)row)),
            new TableColumn(T("Jetzt", "Now"), new GridLength(1, GridUnitType.Star), row => Mono(((TweakChangeState)row).Now)),
            new TableColumn(T("Angewendet", "Applied"), new GridLength(1, GridUnitType.Star), row => Mono(((TweakChangeState)row).AppliedText)),
            new TableColumn(T("Standard", "Default"), new GridLength(1.2, GridUnitType.Star), row => Mono(Texts.StandardOf((TweakChangeState)row))),
            new TableColumn(T("Zustand", "State"), new GridLength(150), row => SideCell((TweakChangeState)row)),
        ], T("Änderungen des Tweaks", "Changes of the tweak"))
        {
            KeyOf = row => row is TweakChangeState state ? $"{state.Change.Place}|{state.Change.Name}" : row,
            EmptyText = T("Auf diesem System ändert der Tweak keinen Wert.", "On this system the tweak changes no value."),
        };
        _changesIntro.Themed("MatText.Muted");
        var changesPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        changesPanel.Children.Add(_changesIntro);
        Grid.SetRow(_changes, 1);
        changesPanel.Children.Add(_changes);
        _changesTab = PageLayout.Tab(ChangesHeader, changesPanel, scroll: false);

        // Verlauf: the runs of this device that changed it
        _history = new DataTable(
        [
            new TableColumn(T("Lauf", "Run"), new GridLength(2, GridUnitType.Star), row => RunCell((TweakHistoryEntry)row)),
            new TableColumn(T("Ergebnis", "Result"), new GridLength(2, GridUnitType.Star), row => OutcomeCell((TweakHistoryEntry)row)),
            new TableColumn(T("Sicherung", "Backup"), new GridLength(1.2, GridUnitType.Star), row => DataTable.Text(BackupOf(((TweakHistoryEntry)row).Run), muted: true)),
        ], T("Läufe des Tweaks", "Runs of the tweak"))
        {
            KeyOf = row => row is TweakHistoryEntry entry ? entry.Run.Id : row,
            EmptyText = T("Noch kein Lauf von ThixCleaner hat diesen Tweak geändert.", "No run of ThixCleaner has changed this tweak yet."),
        };
        _history.Margin = new Thickness(0, 14, 0, 0);
        _history.SelectionChanged += (_, _) => UpdateActions();
        _history.RowActivated += (_, row) => RunRequested?.Invoke(this, ((TweakHistoryEntry)row).Run.Id);
        _historyTab = PageLayout.Tab(HistoryHeader, _history, scroll: false);

        _tabs.Items.Add(_overviewTab);
        _tabs.Items.Add(_changesTab);
        _tabs.Items.Add(_historyTab);
        _tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _tabs))
            {
                UpdateActions();
            }
        };

        _apply.Click += (_, _) => ApplyRequested?.Invoke(this, EventArgs.Empty);
        _reset.Click += (_, _) => ResetRequested?.Invoke(this, EventArgs.Empty);
        _back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _openRun.Click += (_, _) =>
        {
            if (_history.SelectedItem is TweakHistoryEntry entry)
            {
                RunRequested?.Invoke(this, entry.Run.Id);
            }
        };
        Content = PageLayout.Form(header, Message, _tabs, new ActionBar { Children = { _apply, _openRun, _back, _reset } });
    }

    public event EventHandler? ApplyRequested;

    public event EventHandler? ResetRequested;

    public event EventHandler? BackRequested;

    /// <summary>A run of the tab Verlauf is to be opened in "Verlauf".</summary>
    public event EventHandler<Guid>? RunRequested;

    /// <summary>The message above the tabs (results, errors, why a tweak is only shown).</summary>
    public InfoBar Message { get; } = new();

    /// <summary>The tweak shown.</summary>
    public TweakEntry? Entry { get; private set; }

    public MatFacts Facts => _facts;

    public TabControl Tabs => _tabs;

    /// <summary>The values of the tweak (tab Änderungen; tests).</summary>
    public DataTable Changes => _changes;

    /// <summary>The runs that changed it (tab Verlauf; tests).</summary>
    public DataTable History => _history;

    public Button ApplyButton => _apply;

    public Button ResetButton => _reset;

    public Button BackButton => _back;

    /// <summary>The words of the badges in the header (tests).</summary>
    public IReadOnlyList<string> Badges => [.. _badges.Children.OfType<Border>().Select(badge => ((TextBlock)badge.Child!).Text ?? "")];

    /// <summary>The state word in the header (tests).</summary>
    public string StateWord => _state.Word;

    /// <summary>Shows the tab of that name (<see cref="ChangesTab"/>; its header may carry a number: "Änderungen (3)").</summary>
    public void SelectTab(string name)
    {
        _tabs.SelectedItem = name switch
        {
            ChangesTab => _changesTab,
            HistoryTab => _historyTab,
            _ => _overviewTab,
        };
    }

    /// <summary>Shows the tweak as it is now; <paramref name="busy"/> while a change runs.</summary>
    public void Show(TweakEntry entry, bool busy)
    {
        var changed = Entry?.Id != entry.Id;
        Entry = entry;
        _busy = busy;
        var tweak = entry.Tweak;
        _icon.Icon = Texts.IconOf(tweak.Category);
        _title.Text = tweak.Name;
        var (word, color) = Texts.StateOf(entry);
        _state.Show(word, color);
        ToolTip.SetTip(_state, entry.Reason.Length > 0 ? entry.Reason : null);
        _badges.Children.Clear();
        foreach (var badge in TweaksPage.BadgesOf(entry))
        {
            _badges.Children.Add(badge);
        }

        _subtitle.Text = $"{TweakCatalog.CategoryName(tweak.Category)} · {Texts.Of(tweak.Effect)}";
        _description.Text = tweak.Description;
        _notes.Children.Clear();
        foreach (var note in NotesOf(entry))
        {
            _notes.Children.Add(note);
        }

        _notesBlock.IsVisible = _notes.Children.Count > 0;
        _facts.Facts = FactsOf(entry);
        _changesIntro.Text = Core.Machines.Machine.IsMacOS
            ? T("Die Schlüssel der Einstellungen von macOS, wie sie jetzt sind: „Anwenden“ schreibt genau die Spalte „Angewendet“, „Auf Standard zurücksetzen“ " +
                "die Spalte „Standard“ („nicht gesetzt“: der Schlüssel wird gelöscht).",
                "The keys of the macOS settings as they are now: “Apply” writes exactly the column “Applied”, “Reset to default” " +
                "the column “Default” (“not set”: the key is deleted).")
            : T("Die Werte der Registry, wie sie jetzt sind: „Anwenden“ schreibt genau die Spalte „Angewendet“, „Auf Standard zurücksetzen“ die Spalte " +
                "„Standard“ („nicht gesetzt“: der Wert wird entfernt).",
                "The registry values as they are now: “Apply” writes exactly the column “Applied”, “Reset to default” the column " +
                "“Default” (“not set”: the value is removed).");
        _changes.Items = [.. entry.Changes];
        _changesTab.Header = entry.Changes.Count > 1 ? $"{ChangesHeader} ({entry.Changes.Count})" : ChangesHeader;
        var history = TweakService.HistoryOf(tweak.Id);
        _history.Items = [.. history];
        _historyTab.Header = history.Count > 0 ? $"{HistoryHeader} ({history.Count})" : HistoryHeader;
        if (changed)
        {
            _tabs.SelectedIndex = 0;
            Message.Hide();
        }

        ShowWhy(entry, changed);
        UpdateActions();
    }

    /// <summary>Why a tweak can only be shown: the policy DisableTweaks, an organisation, a value that cannot be read.</summary>
    private void ShowWhy(TweakEntry entry, bool changed)
    {
        if (!AccessGuard.CanApplyTweaks)
        {
            // the same fact as the notice of the list, in its colour
            Message.Show(T("Ein Administrator hat Tweaks abgeschaltet (Richtlinie DisableTweaks) – hier steht nur, was eingestellt ist.",
                "An administrator has turned tweaks off (policy DisableTweaks) – this only shows what is set."), InfoSeverity.Warning);
            return;
        }

        if (!changed)
        {
            return;
        }

        if (entry.State == TweakState.Managed)
        {
            Message.Show(F("{0} ThixCleaner ändert diesen Tweak nicht.", "{0} ThixCleaner does not change this tweak.", entry.Reason), InfoSeverity.Info);
        }
        else if (entry.State == TweakState.Unknown && !entry.CanApply && !entry.CanReset)
        {
            Message.Show(entry.Reason, InfoSeverity.Warning);
        }
    }

    private void UpdateActions()
    {
        var entry = Entry;
        var allowed = AccessGuard.CanApplyTweaks;
        _apply.IsVisible = allowed && entry is { CanApply: true };
        _reset.IsVisible = allowed && entry is { CanReset: true };
        _apply.IsEnabled = _reset.IsEnabled = !_busy;
        _openRun.IsVisible = _tabs.SelectedItem == _historyTab && _history.Items.Count > 0;
        _openRun.IsEnabled = _history.SelectedItem is TweakHistoryEntry;
    }

    /// <summary>What to know before: the note of the catalog ("Vorsicht" for a careful tweak), an uncertain effect, a newer macOS, the reason of the state.</summary>
    private static List<Control> NotesOf(TweakEntry entry)
    {
        var tweak = entry.Tweak;
        var notes = new List<Control>();
        if (tweak.Note.Length > 0)
        {
            notes.Add(tweak.Risk == Risk.Caution
                ? ReviewSteps.Note("alert", "Mat.WarningText", T("Vorsicht", "Caution"), tweak.Note)
                : ReviewSteps.Note("info", "Mat.InfoText", T("Gut zu wissen", "Good to know"), tweak.Note));
        }

        if (tweak.EffectUncertain)
        {
            notes.Add(ReviewSteps.Note("help-circle", "Mat.TextMuted", T("Wirkung nicht garantiert", "Effect not guaranteed"),
                T("Der Wert wird gespeichert, aber ob das System ihn in jeder Version beachtet, ist nicht belegt.",
                    "The value is saved, but whether the system honors it in every version is not documented.")));
        }

        if (entry.Untested)
        {
            notes.Add(ReviewSteps.Note("help-circle", "Mat.TextMuted", T("Nicht geprüft", "Not checked"),
                T("Dieser Tweak wurde für diese Version des Systems noch nicht geprüft – deshalb ist er nicht empfohlen.",
                    "This tweak has not been checked for this version of the system yet – so it is not recommended.")));
        }

        return notes;
    }

    private static List<MatFact> FactsOf(TweakEntry entry)
    {
        var tweak = entry.Tweak;
        var (word, _) = Texts.StateOf(entry);
        // a reason that already says the state ("Von der Organisation verwaltet – …", "Eigener Wert bei …") stands alone
        var says = entry.State == TweakState.Managed || entry.Reason.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        var facts = new List<MatFact>
        {
            new(T("Zustand", "State"), entry.Reason.Length == 0 ? word : says ? entry.Reason : $"{word} – {entry.Reason}"),
            new(T("Bereich", "Area"), TweakCatalog.CategoryName(tweak.Category)),
            new(T("Wirkt", "Takes effect"), Texts.WhenOf(tweak.Effect)),
            new(T("Empfohlen", "Recommended"), entry.IsRecommended ? T("Ja", "Yes")
                : tweak.Recommended ? T("Nein – für diese Version nicht geprüft", "No – not checked for this version") : T("Nein", "No")),
        };
        if (tweak.Risk == Risk.Caution)
        {
            facts.Add(new MatFact(T("Risiko", "Risk"), T("Vorsicht – vor dem Anwenden den Hinweis lesen", "Caution – read the note before applying")));
        }

        if (tweak.RequiresAdmin)
        {
            facts.Add(new MatFact(T("Rechte", "Rights"), T("Ändern braucht Administratorrechte – Windows fragt danach.", "Changing it needs administrator rights – Windows asks for them.")));
        }

        if (tweak.MinVersion is { } minimum)
        {
            facts.Add(new MatFact(T("Gibt es ab", "Available from"), TweakService.VersionName(minimum, tweak.Platform)));
        }

        if (tweak.Policies.Count > 0)
        {
            facts.Add(new MatFact(T("Richtlinie", "Policy"), string.Join("\n", tweak.Policies.Select(policy => $"{policy.Place} › {policy.Name}")), IsMono: true));
        }

        // only where ThixCleaner may change it (never a managed tweak, never under DisableTweaks)
        if (AccessGuard.CanApplyTweaks && (entry.CanApply || entry.CanReset))
        {
            facts.Add(new MatFact(T("Rückgängig", "Undo"), T("Im Verlauf, solange die Sicherung des Laufs da ist; „Auf Standard zurücksetzen“ geht immer.",
                "In History, as long as the run’s backup is there; “Reset to default” always works.")));
        }

        facts.Add(new MatFact(T("Kennung", "ID"), tweak.Id, IsMono: true));
        return facts;
    }

    private static Control ValueCell(TweakChangeState state)
    {
        // the end of a long key says where (the whole key is the tool tip)
        var place = state.Change is PreferenceChange ? state.Change.Place : ReviewSteps.Shorten(state.Change.Place, tail: 3);
        var cell = ReviewSteps.TwoLines(Texts.ValueNameOf(state.Change), place, state.Change is PreferenceChange ? "sliders" : "registry");
        ToolTip.SetTip(cell, $"{state.Change.Place} › {Texts.ValueNameOf(state.Change)}");
        return cell;
    }

    /// <summary>A value in the monospaced font – the whole always in the tool tip ("nicht gesetzt oder 1" is cut in a narrow window).</summary>
    private static TextBlock Mono(string text)
    {
        var cell = DataTable.Text(text, mono: true);
        ToolTip.SetTip(cell, text.Length > 0 ? text : null);
        return cell;
    }

    private static Control SideCell(TweakChangeState state)
    {
        var (word, color) = Texts.StateOf(state.Side);
        return new StatePill().Show(word, color);
    }

    private static Control RunCell(TweakHistoryEntry entry) =>
        ReviewSteps.TwoLines(Ui.FormatDateTime(entry.Run.StartedAt), entry.Run.Summary, Texts.IconOf(RunKind.Tweak), strong: false);

    private static Control OutcomeCell(TweakHistoryEntry entry)
    {
        var color = entry.Outcome switch
        {
            RunItemOutcome.Restored => "Mat.Accent",
            RunItemOutcome.Removed => "Mat.Success",
            RunItemOutcome.Skipped => "Mat.TextFaint",
            _ => "Mat.Warning",
        };
        var pill = new StatePill().Show(entry.Message, color);
        ToolTip.SetTip(pill, entry.Message);
        return pill;
    }

    private static string BackupOf(CleanRun run) =>
        run.HasBackup && run.BackupExpiresAt is { } until ? F("{0} bis {1}", "{0} until {1}", Texts.Of(run.BackupState), Texts.Until(until)) : Texts.Of(run.BackupState);
}
