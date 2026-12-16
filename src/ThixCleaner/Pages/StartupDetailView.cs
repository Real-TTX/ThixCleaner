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
    private readonly Button _toggle = PageLayout.Primary("pause", T("Deaktivieren", "Disable"));
    private readonly Button _reveal = PageLayout.Button("folder-open", T("Im Ordner zeigen", "Show in folder"));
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
        label.Text = entry.IsEnabled ? T("Deaktivieren", "Disable") : T("Aktivieren", "Enable");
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
            Message.Show(F("„{0}“ liegt in der Sicherung bis {1} – „Aktivieren“ holt es zurück, danach ist es endgültig weg.",
                    "“{0}” is in the backup until {1} – “Enable” brings it back; after that, it is gone for good.", entry.Name, Texts.Until(expiry)),
                InfoSeverity.Info);
        }
    }

    private static List<MatFact> FactsOf(StartupEntry entry)
    {
        var facts = new List<MatFact>
        {
            new(T("Befehl", "Command"), entry.Command.Length > 0 ? entry.Command : "–", IsMono: true),
            new(T("Programm", "Program"), entry.ProgramPath ?? "–", IsMono: true),
            new(T("Programm vorhanden", "Program present"), entry.ProgramExists switch
            {
                true => T("Ja", "Yes"),
                false => T("Nein – das Programm fehlt; vermutlich ein Rest eines entfernten Programms", "No – the program is missing; probably a leftover of a removed program"),
                _ => entry.ProgramPath is null
                    ? T("Unbekannt (ohne vollständigen Pfad)", "Unknown (no full path)")
                    : T("Unbekannt (der Ordner lässt sich nicht lesen)", "Unknown (the folder cannot be read)"),
            }),
            new(T("Herausgeber", "Publisher"), entry.Publisher.Length > 0 ? entry.Publisher : T("Unbekannt", "Unknown")),
            new(T("Quelle", "Source"), Texts.SourceOf(entry)),
            new(T("Ort", "Location"), entry.Location, IsMono: true),
        };

        switch (entry.Source)
        {
            case StartupSource.Run or StartupSource.RunOnce:
                facts.Add(new MatFact(T("Wert", "Value"), entry.ValueName.Length > 0 ? entry.ValueName : T("(Standard)", "(Default)"), IsMono: true));
                break;
            case StartupSource.StartupFolder:
                facts.Add(new MatFact(T("Datei", "File"), entry.ValueName, IsMono: true));
                break;
            case StartupSource.ScheduledTask:
                facts.Add(new MatFact(T("Auslöser", "Trigger"), entry.Trigger));
                break;
            case StartupSource.LaunchAgent or StartupSource.LaunchDaemon:
                facts.Add(new MatFact(T("Datei", "File"), entry.ValueName, IsMono: true));
                facts.Add(new MatFact(T("Label", "Label"), entry.Label, IsMono: true));
                break;
            case StartupSource.LoginItem:
                facts.Add(new MatFact(T("Versteckt öffnen", "Open hidden"), entry.Hidden ? T("Ja", "Yes") : T("Nein", "No")));
                break;
            case StartupSource.PackagedApp:
                facts.Add(new MatFact(T("Paket", "Package"), entry.PackageFamilyName, IsMono: true));
                facts.Add(new MatFact(T("Startaufgabe", "Startup task"), entry.TaskId, IsMono: true));
                break;
        }

        facts.Add(new MatFact(T("Status", "Status"), StatusOf(entry)));
        facts.Add(new MatFact(T("Startauswirkung", "Startup impact"), F("{0} (geschätzt)", "{0} (estimated)", Texts.Of(entry.Impact))));
        facts.Add(new MatFact(T("Gilt für", "Applies to"), Texts.Of(entry.Scope)));
        if (entry.ApprovedKey is { } approved)
        {
            facts.Add(new MatFact(T("Zustand gespeichert in", "State stored in"), approved, IsMono: true));
        }

        if (entry.BackupExpiresAt is { } expiry)
        {
            facts.Add(new MatFact(T("In der Sicherung bis", "In the backup until"), Texts.Until(expiry)));
        }

        if (entry.RequiresAdmin && !entry.IsReadOnly)
        {
            facts.Add(new MatFact(T("Rechte", "Rights"), T("Ändern braucht Administratorrechte – das System fragt danach.", "Changing it needs administrator rights – the system asks for them.")));
        }

        return facts;
    }

    /// <summary>"Deaktiviert seit …" (Task Manager's time), the state of a packaged app's task as Windows keeps it, else the state.</summary>
    private static string StatusOf(StartupEntry entry)
    {
        if (entry.DisabledAt is { } disabled && !entry.IsEnabled)
        {
            return F("Deaktiviert seit {0}", "Disabled since {0}", Ui.FormatDateTime(disabled));
        }

        return entry.TaskState is { } taskState ? Texts.Of(taskState) : Texts.Of(entry.State);
    }
}
