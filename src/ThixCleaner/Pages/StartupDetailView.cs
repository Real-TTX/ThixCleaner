using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// One startup entry (the detail of "Autostart"): its state, the facts (command, program and whether it exists, publisher, source, where it lives,
/// impact) and the actions in one line – Aktivieren / Deaktivieren, Im Ordner zeigen, Zurück, &lt;gap&gt; Löschen. What does not apply is hidden
/// (a read-only scheduled task has no actions, a login item no registry key). The page does the work; the view raises the requests.
/// </summary>
public sealed class StartupDetailView : UserControl
{
    private readonly MatIcon _icon = new() { Size = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly StatePill _state = new();
    private readonly MatFacts _facts = new() { LabelWidth = 190 };
    private readonly Button _toggle = PageLayout.Primary("pause", "Deaktivieren");
    private readonly Button _reveal = PageLayout.Button("folder-open", "Im Ordner zeigen");
    private readonly Button _back = PageLayout.Back();
    private readonly Button _delete = PageLayout.Delete();

    public StartupDetailView()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _icon, _title } };
        _title.Themed("MatText.PageTitle");
        _state.VerticalAlignment = VerticalAlignment.Center;
        titleLine.Children.Add(_state);
        _subtitle.Themed("MatText.Muted");
        var header = new StackPanel { Spacing = 4, Children = { titleLine, _subtitle } };

        var card = new Border { Child = _facts, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(20, 6) }.Themed("MatCard");
        var body = new ScrollViewer
        {
            Content = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Children = { card } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        _toggle.Click += (_, _) => ToggleRequested?.Invoke(this, EventArgs.Empty);
        _reveal.Click += (_, _) => RevealRequested?.Invoke(this, EventArgs.Empty);
        _back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        _delete.Click += (_, _) => DeleteRequested?.Invoke(this, EventArgs.Empty);
        Content = PageLayout.Form(header, Message, body, new ActionBar { Children = { _toggle, _reveal, _back, _delete } });
    }

    public event EventHandler? ToggleRequested;

    public event EventHandler? RevealRequested;

    public event EventHandler? DeleteRequested;

    public event EventHandler? BackRequested;

    /// <summary>The message above the facts (results, errors, why an entry is only shown).</summary>
    public InfoBar Message { get; } = new();

    /// <summary>The entry shown.</summary>
    public StartupEntry? Entry { get; private set; }

    public MatFacts Facts => _facts;

    public Button ToggleButton => _toggle;

    public Button DeleteButton => _delete;

    /// <summary>Shows the entry; <paramref name="busy"/> while an action runs.</summary>
    public void Show(StartupEntry entry, bool busy)
    {
        var changed = Entry?.Id != entry.Id;
        Entry = entry;
        _icon.Icon = Texts.IconOf(entry.Source);
        _title.Text = entry.Name;
        var (word, color) = Texts.StateOf(entry);
        _state.Show(word, color);
        _subtitle.Text = entry.Publisher.Length > 0 ? $"{Texts.SourceOf(entry)} · {entry.Publisher}" : Texts.SourceOf(entry);
        _facts.Facts = FactsOf(entry);

        var label = (IconLabel)_toggle.Content!;
        label.Text = entry.IsEnabled ? "Deaktivieren" : "Aktivieren";
        label.Icon = entry.IsEnabled ? "pause" : "play";
        _toggle.IsVisible = entry.CanToggle;
        _delete.IsVisible = entry.CanDelete;
        _toggle.IsEnabled = _delete.IsEnabled = !busy;
        _reveal.IsEnabled = !busy && StartupService.RevealPathOf(entry) is not null;
        if (changed)
        {
            Message.Hide();
        }

        if (entry.IsReadOnly)
        {
            Message.Show(entry.ReadOnlyReason, InfoSeverity.Info);
        }
        else if (entry.BackupExpiresAt is { } expiry && changed)
        {
            Message.Show($"„{entry.Name}“ liegt in der Sicherung bis {Texts.Until(expiry)} – „Aktivieren“ holt es zurück, danach ist es endgültig weg.",
                InfoSeverity.Info);
        }
    }

    private static List<MatFact> FactsOf(StartupEntry entry)
    {
        var facts = new List<MatFact>
        {
            new("Befehl", entry.Command.Length > 0 ? entry.Command : "–", IsMono: true),
            new("Programm", entry.ProgramPath ?? "–", IsMono: true),
            new("Programm vorhanden", entry.ProgramExists switch
            {
                true => "Ja",
                false => "Nein – das Programm fehlt; vermutlich ein Rest eines entfernten Programms",
                _ => entry.ProgramPath is null ? "Unbekannt (ohne vollständigen Pfad)" : "Unbekannt (der Ordner lässt sich nicht lesen)",
            }),
            new("Herausgeber", entry.Publisher.Length > 0 ? entry.Publisher : "Unbekannt"),
            new("Quelle", Texts.SourceOf(entry)),
            new("Ort", entry.Location, IsMono: true),
        };

        switch (entry.Source)
        {
            case StartupSource.Run or StartupSource.RunOnce:
                facts.Add(new MatFact("Wert", entry.ValueName.Length > 0 ? entry.ValueName : "(Standard)", IsMono: true));
                break;
            case StartupSource.StartupFolder:
                facts.Add(new MatFact("Datei", entry.ValueName, IsMono: true));
                break;
            case StartupSource.ScheduledTask:
                facts.Add(new MatFact("Auslöser", entry.Trigger));
                break;
            case StartupSource.LaunchAgent or StartupSource.LaunchDaemon:
                facts.Add(new MatFact("Datei", entry.ValueName, IsMono: true));
                facts.Add(new MatFact("Label", entry.Label, IsMono: true));
                break;
            case StartupSource.LoginItem:
                facts.Add(new MatFact("Versteckt öffnen", entry.Hidden ? "Ja" : "Nein"));
                break;
            case StartupSource.PackagedApp:
                facts.Add(new MatFact("Paket", entry.PackageFamilyName, IsMono: true));
                facts.Add(new MatFact("Startaufgabe", entry.TaskId, IsMono: true));
                break;
        }

        facts.Add(new MatFact("Status", StatusOf(entry)));
        facts.Add(new MatFact("Startauswirkung", $"{Texts.Of(entry.Impact)} (geschätzt)"));
        facts.Add(new MatFact("Gilt für", Texts.Of(entry.Scope)));
        if (entry.ApprovedKey is { } approved)
        {
            facts.Add(new MatFact("Zustand gespeichert in", approved, IsMono: true));
        }

        if (entry.BackupExpiresAt is { } expiry)
        {
            facts.Add(new MatFact("In der Sicherung bis", Texts.Until(expiry)));
        }

        if (entry.RequiresAdmin && !entry.IsReadOnly)
        {
            facts.Add(new MatFact("Rechte", "Ändern braucht Administratorrechte – das System fragt danach."));
        }

        return facts;
    }

    /// <summary>"Deaktiviert seit …" (Task Manager's time), the state of a packaged app's task as Windows keeps it, else the state.</summary>
    private static string StatusOf(StartupEntry entry)
    {
        if (entry.DisabledAt is { } disabled && !entry.IsEnabled)
        {
            return $"Deaktiviert seit {Ui.FormatDateTime(disabled)}";
        }

        return entry.TaskState is { } taskState ? Texts.Of(taskState) : Texts.Of(entry.State);
    }
}
