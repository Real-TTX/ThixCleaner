using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Dialogs;

/// <summary>What the person answered to the confirmation of tweaks.</summary>
public enum TweakDecision
{
    Cancel,
    Confirm,

    /// <summary>"Ohne Sicherung fortfahren": the backup would exceed its limit or its drive, and the person goes on without it.</summary>
    ConfirmWithoutBackup,
}

/// <summary>
/// The confirmation of applying tweaks or setting them back to the standard, as a sheet over the page (docs/DESIGN.md › Tweaks): the exact changes of
/// the plan – every value with its place and "vorher → nachher" –, that the values before go into the backup and back through Verlauf (or that it is
/// "Endgültig" under "Nichts sichern"), whether the system asks for administrator rights, when the changes show (a restart only on a click), what
/// is left out and why. Buttons in one line, positive to negative; Esc cancels. It lies in the page (the pictures and the tests see it).
/// </summary>
public sealed class TweakConfirmSheet : Grid
{
    private readonly TaskCompletionSource<TweakDecision> _decision = new();
    // never wider than the page: at the window's smallest width the card keeps its margin to the menu and the window's edge
    private readonly Border _card = new() { MaxWidth = 660, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<string> _lines = [];

    private TweakConfirmSheet(TweakPlan plan)
    {
        Plan = plan;
        Focusable = true;
        this.Use(BackgroundProperty, "Mat.Overlay");
        _card.Themed("MatCard");
        _card.Padding = new Thickness(28, 24);
        _card.Margin = new Thickness(24);
        _card.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        Children.Add(_card);
        Build();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Decide(TweakDecision.Cancel);
            }
        };
    }

    public TweakPlan Plan { get; }

    /// <summary>The primary button ("Anwenden", "Auf Standard zurücksetzen" or "Ohne Sicherung fortfahren"; null when the policy RequireBackup leaves none).</summary>
    public Button? ConfirmButton { get; private set; }

    public Button CancelButton { get; private set; } = null!;

    /// <summary>The exact changes as the sheet shows them (tests): "HKCU\…\Explorer\Advanced › HideFileExt: 1 → 0".</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>The notes under the changes (backup, rights, restarts, what is left out) as sentences (tests).</summary>
    public IReadOnlyList<string> Notes { get; private set; } = [];

    /// <summary>The sheet shown on a host now (null: none).</summary>
    public static TweakConfirmSheet? Current(Panel host) => host.Children.OfType<TweakConfirmSheet>().LastOrDefault();

    /// <summary>Shows the confirmation of <paramref name="plan"/> over <paramref name="host"/> and waits for the answer.</summary>
    public static Task<TweakDecision> ShowAsync(Panel host, TweakPlan plan)
    {
        var sheet = new TweakConfirmSheet(plan);
        host.Children.Add(sheet);
        sheet.Focus();
        (sheet.ConfirmButton ?? sheet.CancelButton).Focus();
        return sheet._decision.Task;
    }

    public void Decide(TweakDecision decision)
    {
        if (Parent is Panel host)
        {
            host.Children.Remove(this);
        }

        _decision.TrySetResult(decision);
    }

    private void Build()
    {
        var plan = Plan;
        var title = new TextBlock { Text = Texts.QuestionOf(plan), FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var where = Machine.IsMacOS ? T("in den Einstellungen von macOS", "in the macOS settings") : T("in der Registry", "in the registry");
        var subtitle = new TextBlock
        {
            Text = F("{0} {1} – genau diese:", "{0} {1} – exactly these:", Texts.Count(plan.Steps.Count, T("Änderung", "change"), T("Änderungen", "changes")), where),
            Margin = new Thickness(0, 4, 0, 14),
        }.Themed("MatText.Muted");

        var notes = NotesOf(plan);
        Notes = [.. notes.Select(note => note.Text)];
        var noteLines = new StackPanel { Spacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var (icon, color, text) in notes)
        {
            noteLines.Children.Add(Line(icon, color, text));
        }

        var actions = new ActionBar();
        ConfirmButton = null;
        if (!plan.Backup.NeedsDecision)
        {
            ConfirmButton = plan.Side == TweakSide.Applied
                ? PageLayout.Primary("check", T("Anwenden", "Apply"))
                : PageLayout.Primary("toggle", T("Auf Standard zurücksetzen", "Reset to default"));
            ConfirmButton.IsDefault = true;
            ConfirmButton.Click += (_, _) => Decide(TweakDecision.Confirm);
            actions.Children.Add(ConfirmButton);
        }
        else if (AccessGuard.CanRemoveWithoutBackup)
        {
            ConfirmButton = Pages.ReviewSteps.WithoutBackupButton();
            ConfirmButton.Click += (_, _) => Decide(TweakDecision.ConfirmWithoutBackup);
            actions.Children.Add(ConfirmButton);
        }

        CancelButton = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        CancelButton.Click += (_, _) => Decide(TweakDecision.Cancel);
        actions.Children.Add(CancelButton);

        // the changes first, the notes under them; when the window is short, both scroll between the question and the buttons – the list of the
        // exact values keeps its height and never shrinks to a slit
        var middle = new ScrollViewer
        {
            Content = new StackPanel { Children = { Changes(plan), noteLines } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 22),
        };
        var body = new DockPanel();
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(subtitle, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(title);
        body.Children.Add(subtitle);
        body.Children.Add(actions);
        body.Children.Add(middle);
        _card.Child = body;
        AutomationProperties.SetName(this, title.Text);
    }

    /// <summary>
    /// The exact changes, tweak by tweak: its name, then each key (or domain) once with its values under it – every value name whole, then
    /// "vorher → nachher" (a well that scrolls when long; the scroll bar stands next to the values, never on them).
    /// </summary>
    private Control Changes(TweakPlan plan)
    {
        var column = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var tweak in plan.Tweaks)
        {
            var block = new StackPanel { Spacing = 3 };
            var name = new TextBlock { Text = tweak.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            block.Children.Add(name);
            foreach (var place in plan.Steps.Where(step => step.Tweak.Id == tweak.Id).GroupBy(step => step.Place, StringComparer.OrdinalIgnoreCase))
            {
                block.Children.Add(PlaceLine(place.First()));
                foreach (var step in place)
                {
                    _lines.Add($"{Texts.PlaceOf(step)}: {step.Before} → {step.After}");
                    block.Children.Add(ChangeLine(step));
                }
            }

            column.Children.Add(block);
        }

        var scroll = new ScrollViewer
        {
            Content = column,
            MaxHeight = 250,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var well = new Border { Child = scroll, Padding = new Thickness(14, 12) }
            .Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.CornerRadiusProperty, "Mat.Radius");
        AutomationProperties.SetName(well, T("Änderungen", "Changes"));
        return well;
    }

    /// <summary>Where the values under it live, muted: the key with its middle left out (the whole in the tool tip) or the domain of macOS.</summary>
    private static TextBlock PlaceLine(TweakStep step)
    {
        var place = new TextBlock
        {
            Text = step.Change is PreferenceChange ? step.Place : Pages.ReviewSteps.Shorten(step.Place),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        }.Themed("MatText.Muted");
        place.TextWrapping = TextWrapping.NoWrap; // after the theme: MatText.Muted wraps
        place.FontFamily = MatTheme.MonoFont();
        place.FontSize = MatTokens.Type.FsSm;
        ToolTip.SetTip(place, step.Place);
        return place;
    }

    /// <summary>
    /// One value under its key: the name whole (it tells the values of one key apart – a very long one wraps, it is never cut) and "1 → 0" in the
    /// monospaced font.
    /// </summary>
    private static Grid ChangeLine(TweakStep step)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, Margin = new Thickness(14, 0, 0, 0) };
        var name = new TextBlock { Text = step.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
        name.FontFamily = MatTheme.MonoFont();
        ToolTip.SetTip(name, Texts.PlaceOf(step, shorten: false));
        var values = new TextBlock { Text = $"{step.Before} → {step.After}", VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
        values.FontFamily = MatTheme.MonoFont();
        Grid.SetColumn(values, 1);
        grid.Children.Add(name);
        grid.Children.Add(values);
        if (step.NeedsAdmin)
        {
            ToolTip.SetTip(values, T("Braucht Administratorrechte", "Needs administrator rights"));
        }

        AutomationProperties.SetName(grid, $"{Texts.PlaceOf(step, shorten: false)}: {step.Before} → {step.After}");
        return grid;
    }

    /// <summary>
    /// The notes of the plan, each an icon in a state colour and a sentence: the backup (or "Endgültig", or what does not fit), the prompt for
    /// administrator rights, when the changes show, a careful tweak, what is left out.
    /// </summary>
    private static List<(string Icon, string Color, string Text)> NotesOf(TweakPlan plan)
    {
        var notes = new List<(string, string, string)>();
        var until = Texts.Until(AppClock.Now.AddDays(SettingsService.Get().BackupRetentionDays));
        if (plan.Backup.NeedsDecision)
        {
            notes.Add(("alert", "Mat.WarningText", Pages.ReviewSteps.OverLimitNote(plan.Backup)));
        }
        else if (plan.IsFinal)
        {
            notes.Add(("alert", "Mat.DangerText", F("Endgültig – „Nichts sichern“ ist eingestellt: das lässt sich nicht im Verlauf rückgängig machen. " +
                                                    "{0} bleibt möglich.",
                                                    "Permanent – “Back up nothing” is set: this cannot be undone in History. {0} remains possible.",
                                                    TweakService.OtherWayOf(plan.Side))));
        }
        else
        {
            notes.Add(("restore", "Mat.SuccessText", Machine.IsMacOS
                ? F("Jeder Wert davor kommt mit seinem Typ in die Sicherung – bis {0} stellt „Rückgängig machen“ im Verlauf ihn wieder her.",
                    "Every value before goes into the backup with its type – until {0}, “Undo” in History restores it.", until)
                : F("Jeder Wert davor kommt als Schnappschuss und in registry.reg in die Sicherung – bis {0} stellt „Rückgängig machen“ im " +
                    "Verlauf ihn wieder her.",
                    "Every value before goes into the backup as a snapshot and in registry.reg – until {0}, “Undo” in History restores it.", until)));
        }

        if (plan.NeedsAdmin)
        {
            var names = plan.Steps.Where(step => step.NeedsAdmin).Select(step => GermanText.Quoted(step.Tweak.Name)).Distinct();
            notes.Add(("shield", "Mat.InfoText", F("Windows fragt gleich einmal nach Administratorrechten – für {0}.",
                "Windows will ask once for administrator rights – for {0}.", string.Join(", ", names))));
        }

        foreach (var effect in plan.Effects.Order())
        {
            notes.Add((Texts.IconOf(effect), "Mat.InfoText", Texts.EffectNote(effect, [.. plan.Tweaks.Where(tweak => tweak.Effect == effect)])));
        }

        foreach (var tweak in plan.Tweaks.Where(tweak => tweak.Risk == Risk.Caution && plan.Side == TweakSide.Applied))
        {
            notes.Add(("alert", "Mat.WarningText", F("Vorsicht bei {0}: {1}", "Caution with {0}: {1}", GermanText.Quoted(tweak.Name), tweak.Note)));
        }

        var skipped = plan.Skipped.Take(3).Select(skip => $"{GermanText.Quoted(skip.Tweak.Name)} ({skip.Reason.TrimEnd('.')})").ToList();
        if (skipped.Count > 0)
        {
            var more = plan.Skipped.Count > 3 ? F(" und {0} weitere", " and {0} more", plan.Skipped.Count - 3) : "";
            notes.Add(("info", "Mat.TextMuted", F("Ausgelassen: {0}{1}.", "Left out: {0}{1}.", string.Join(", ", skipped), more)));
        }

        return notes;
    }

    /// <summary>One note of the sheet: an icon in a state colour and the sentence (the words say it, the colour only helps).</summary>
    private static DockPanel Line(string icon, string color, string text)
    {
        var mark = new MatIcon { Icon = icon, Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) }.Use(MatIcon.ForegroundProperty, color);
        DockPanel.SetDock(mark, Dock.Left);
        return new DockPanel { Children = { mark, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } } };
    }
}
