using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Tweaks": states, areas, effects and restarts, the sides of a change, the lines of the confirmation.</summary>
internal static partial class Texts
{
    /// <summary>
    /// The state of a tweak as a word and its colour: "Geändert" (the accent), "Teilweise" (info), "Eigener Wert" / "Unbekannt" (amber), "Verwaltet"
    /// (muted), "Standard" and "Nicht verfügbar" (grey). The word always says it; the reason is the tool tip.
    /// </summary>
    public static (string Word, string Color) StateOf(TweakEntry entry) => entry.State switch
    {
        TweakState.Applied => (T("Geändert", "Changed"), "Mat.Accent"),
        TweakState.Partial => (T("Teilweise", "Partial"), "Mat.Info"),
        TweakState.Unknown => (entry.Changes.Any(change => change.Side == ChangeSide.Unreadable) ? T("Unbekannt", "Unknown") : T("Eigener Wert", "Custom value"), "Mat.Warning"),
        TweakState.Managed => (T("Verwaltet", "Managed"), "Mat.TextMuted"),
        TweakState.NotAvailable => (T("Nicht verfügbar", "Not available"), "Mat.TextFaint"),
        _ => (T("Standard", "Default"), "Mat.TextFaint"),
    };

    /// <summary>The icon of an area of tweaks (the heading of its group, the detail).</summary>
    public static string IconOf(TweakCategory category) => category switch
    {
        TweakCategory.Privacy => "eye-off",
        TweakCategory.Start => "grid",
        TweakCategory.Tips => "message-square",
        TweakCategory.Explorer => "folder",
        TweakCategory.ContextMenu => "list",
        TweakCategory.Taskbar => "monitor",
        TweakCategory.Performance => "rocket",
        TweakCategory.Input => "keyboard",
        TweakCategory.Finder => "folder-open",
        TweakCategory.Dock => "apps",
        TweakCategory.Screenshots => "image",
        _ => "settings",
    };

    /// <summary>"Wirkt sofort." / "Wirkt nach einem Neustart des Explorers." / "Wirkt nach dem nächsten Abmelden." …</summary>
    public static string Of(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("Wirkt nach einem Neustart des Explorers.", "Takes effect after restarting Explorer."),
        TweakEffect.FinderRestart => T("Wirkt nach einem Neustart des Finders.", "Takes effect after restarting Finder."),
        TweakEffect.DockRestart => T("Wirkt nach einem Neustart des Docks.", "Takes effect after restarting the Dock."),
        TweakEffect.MenuBarRestart => T("Wirkt nach einem Neustart der Menüleiste.", "Takes effect after restarting the menu bar."),
        TweakEffect.SignOut => T("Wirkt nach dem nächsten Abmelden.", "Takes effect after the next sign-out."),
        TweakEffect.Restart => T("Wirkt nach einem Neustart des Computers.", "Takes effect after restarting the computer."),
        _ => T("Wirkt sofort.", "Takes effect immediately."),
    };

    /// <summary>When it shows, for the fact "Wirkt": "Sofort", "Nach einem Neustart des Explorers", "Nach dem nächsten Abmelden" …</summary>
    public static string WhenOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("Nach einem Neustart des Explorers", "After restarting Explorer"),
        TweakEffect.FinderRestart => T("Nach einem Neustart des Finders", "After restarting Finder"),
        TweakEffect.DockRestart => T("Nach einem Neustart des Docks", "After restarting the Dock"),
        TweakEffect.MenuBarRestart => T("Nach einem Neustart der Menüleiste", "After restarting the menu bar"),
        TweakEffect.SignOut => T("Nach dem nächsten Abmelden", "After the next sign-out"),
        TweakEffect.Restart => T("Nach einem Neustart des Computers", "After restarting the computer"),
        _ => T("Sofort", "Immediately"),
    };

    /// <summary>The short hint of a row: "nach Explorer-Neustart", "nach dem Abmelden" (empty: at once).</summary>
    public static string HintOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("nach Explorer-Neustart", "after Explorer restart"),
        TweakEffect.FinderRestart => T("nach Finder-Neustart", "after Finder restart"),
        TweakEffect.DockRestart => T("nach Dock-Neustart", "after Dock restart"),
        TweakEffect.MenuBarRestart => T("nach Neustart der Menüleiste", "after menu bar restart"),
        TweakEffect.SignOut => T("nach dem Abmelden", "after sign-out"),
        TweakEffect.Restart => T("nach einem Neustart", "after a restart"),
        _ => "",
    };

    /// <summary>Whether ThixCleaner can restart what the effect needs (on the person's click): Explorer, Finder, Dock, the menu bar.</summary>
    public static bool CanRestart(TweakEffect effect) =>
        effect is TweakEffect.ExplorerRestart or TweakEffect.FinderRestart or TweakEffect.DockRestart or TweakEffect.MenuBarRestart;

    /// <summary>The button of a restart: "Explorer neu starten", "Finder neu starten", "Dock neu starten", "Menüleiste neu starten".</summary>
    public static string RestartOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("Explorer neu starten", "Restart Explorer"),
        TweakEffect.FinderRestart => T("Finder neu starten", "Restart Finder"),
        TweakEffect.DockRestart => T("Dock neu starten", "Restart Dock"),
        _ => T("Menüleiste neu starten", "Restart menu bar"),
    };

    /// <summary>What a restart did: "Der Explorer wurde neu gestartet." …</summary>
    public static string RestartedOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("Der Explorer wurde neu gestartet – die Änderungen sind jetzt zu sehen.", "Explorer was restarted – the changes are visible now."),
        TweakEffect.FinderRestart => T("Der Finder wurde neu gestartet – die Änderungen sind jetzt zu sehen.", "Finder was restarted – the changes are visible now."),
        TweakEffect.DockRestart => T("Das Dock wurde neu gestartet – die Änderungen sind jetzt zu sehen.", "The Dock was restarted – the changes are visible now."),
        _ => T("Die Menüleiste wurde neu gestartet – die Änderungen sind jetzt zu sehen.", "The menu bar was restarted – the changes are visible now."),
    };

    /// <summary>
    /// The note of an effect after a run or in the confirmation, with the tweaks it is about: "„Dateiendungen anzeigen“ zeigt sich nach einem Neustart
    /// des Explorers – „Explorer neu starten“ erledigt das, nur auf Klick. …" – what still has to happen and that ThixCleaner restarts only on a click
    /// (and never signs out or restarts the computer).
    /// </summary>
    public static string EffectNote(TweakEffect effect, IReadOnlyList<TweakDefinition> tweaks)
    {
        var who = tweaks.Count > 0 ? TweakService.NamesOf(tweaks) : T("Die Änderung", "The change");
        var one = tweaks.Count <= 1;
        var shows = one ? T("zeigt sich", "shows") : T("zeigen sich", "show");
        var works = one ? T("wirkt", "takes effect") : T("wirken", "take effect");
        return effect switch
        {
            TweakEffect.ExplorerRestart => F("{0} {1} nach einem Neustart des Explorers – „Explorer neu starten“ erledigt das, nur auf Klick. Offene " +
                                             "Explorer-Fenster schließen sich dabei, laufende Kopiervorgänge im Explorer brechen ab.",
                                             "{0} {1} after restarting Explorer – “Restart Explorer” does that, only on a click. Open Explorer windows " +
                                             "close, and copy operations running in Explorer are cancelled.", who, shows),
            TweakEffect.FinderRestart => F("{0} {1} nach einem Neustart des Finders – „Finder neu starten“ erledigt das, nur auf Klick. Seine " +
                                           "Fenster schließen sich dabei, laufende Kopiervorgänge brechen ab.",
                                           "{0} {1} after restarting Finder – “Restart Finder” does that, only on a click. Its windows close, and " +
                                           "running copy operations are cancelled.", who, shows),
            TweakEffect.DockRestart => F("{0} {1} nach einem Neustart des Docks – „Dock neu starten“ erledigt das, nur auf Klick.",
                                         "{0} {1} after restarting the Dock – “Restart Dock” does that, only on a click.", who, shows),
            TweakEffect.MenuBarRestart => F("{0} {1} nach einem Neustart der Menüleiste – „Menüleiste neu starten“ erledigt das, nur auf Klick.",
                                            "{0} {1} after restarting the menu bar – “Restart menu bar” does that, only on a click.", who, shows),
            TweakEffect.SignOut => F("{0} {1} nach dem nächsten Abmelden – ThixCleaner meldet nicht selbst ab.",
                                     "{0} {1} after the next sign-out – ThixCleaner does not sign you out itself.", who, works),
            TweakEffect.Restart => F("{0} {1} nach einem Neustart des Computers – ThixCleaner startet ihn nicht selbst neu.",
                                     "{0} {1} after restarting the computer – ThixCleaner does not restart it itself.", who, works),
            _ => "",
        };
    }

    /// <summary>What a restart left in the result card: "Neu gestartet – die Änderungen sind jetzt zu sehen."</summary>
    public static string RestartDone => T("Neu gestartet – die Änderungen sind jetzt zu sehen.", "Restarted – the changes are visible now.");

    /// <summary>What an effect is about in the result: "Explorer", "Finder", "Dock", "Menüleiste", "Abmelden", "Neustart".</summary>
    public static string WhatOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "Explorer",
        TweakEffect.FinderRestart => "Finder",
        TweakEffect.DockRestart => "Dock",
        TweakEffect.MenuBarRestart => T("Menüleiste", "Menu bar"),
        TweakEffect.SignOut => T("Abmelden", "Sign-out"),
        _ => T("Neustart", "Restart"),
    };

    /// <summary>The icon of an effect (the hint of a row, the notes).</summary>
    public static string IconOf(TweakEffect effect) => effect switch
    {
        TweakEffect.SignOut => "logout",
        TweakEffect.Restart => "power",
        _ => "refresh",
    };

    /// <summary>Where one change of a tweak is now, as a word and its colour: "Angewendet", "Standard", "Passt zu beiden", "Eigener Wert", "Nicht lesbar".</summary>
    public static (string Word, string Color) StateOf(ChangeSide side) => side switch
    {
        ChangeSide.Applied => (T("Angewendet", "Applied"), "Mat.Accent"),
        ChangeSide.Default => (T("Standard", "Default"), "Mat.TextFaint"),
        ChangeSide.Both => (T("Passt zu beiden", "Matches both"), "Mat.TextFaint"),
        ChangeSide.Other => (T("Eigener Wert", "Custom value"), "Mat.Warning"),
        _ => (T("Nicht lesbar", "Unreadable"), "Mat.Warning"),
    };

    /// <summary>
    /// The standard of a change with every value the system treats as standard (the detail's column "Standard"): "nicht gesetzt oder 1",
    /// "1 oder nicht gesetzt", "nicht gesetzt oder \"SCev\"", "Schlüssel fehlt", "beliebig".
    /// </summary>
    public static string StandardOf(TweakChangeState state)
    {
        IEnumerable<string> others = state.Change switch
        {
            RegistryChange { AnyIsDefault: false, KeyToRemove: null } registry =>
            [
                .. registry.AlsoDefault.Select(TweakService.ValueText),
                .. registry.Default is not null && registry.AbsentIsDefault ? new[] { TweakService.PreferenceText(null) } : [],
            ],
            PreferenceChange preference => preference.AlsoDefault.Select(value => TweakService.PreferenceText(value)),
            _ => [],
        };
        return string.Join(T(" oder ", " or "), new[] { state.DefaultText }.Concat(others).Distinct());
    }

    /// <summary>"Windows 11 24H2", "macOS 15 Sequoia" – the version without its build (the tile; the build is its detail).</summary>
    public static string SystemOf(Version version, OsPlatform platform) =>
        TweakService.VersionName(platform == OsPlatform.Windows ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : version, platform);

    /// <summary>"Build 26100.4349", "Version 15.5".</summary>
    public static string BuildOf(Version version, OsPlatform platform) => platform == OsPlatform.Windows
        ? version.Revision > 0 ? $"Build {version.Build}.{version.Revision}" : $"Build {Math.Max(0, version.Build)}"
        : $"Version {version.ToString(version.Build >= 0 ? 3 : 2)}";

    /// <summary>"1 Tweak", "12 Tweaks".</summary>
    public static string Tweaks(int count) => Count(count, T("Tweak", "tweak"), T("Tweaks", "tweaks"));

    /// <summary>
    /// The rule of the way back for the effects of these items' tweaks (Verlauf's question and explanation): "Seinen alten Wert zeigt „Dateiendungen
    /// anzeigen“ erst nach einem Neustart des Explorers – neu gestartet wird dabei nichts." Only the effects of this run, each with its tweaks; empty
    /// when every one shows at once.
    /// </summary>
    public static string EffectRule(IEnumerable<RunItem> items)
    {
        var tweaks = items.Select(item => TweakCatalog.FromCleanerId(item.CleanerId)).OfType<TweakDefinition>()
            .Where(tweak => tweak.Effect != TweakEffect.Immediately).DistinctBy(tweak => tweak.Id).ToList();
        if (tweaks.Count == 0)
        {
            return "";
        }

        var parts = tweaks.GroupBy(tweak => tweak.Effect).OrderBy(group => group.Key)
            .Select(group => F("{0} erst {1}", "for {0} only {1}", TweakService.NamesOf([.. group]),
                $"{char.ToLowerInvariant(WhenOf(group.Key)[0])}{WhenOf(group.Key)[1..]}"));
        var start = tweaks.Count == 1 ? T("Seinen alten Wert zeigt", "The old value shows") : T("Ihre alten Werte zeigen", "The old values show");
        return F("{0} {1} – neu gestartet wird dabei nichts.", "{0} {1} – nothing is restarted for this.", start, string.Join(", ", parts));
    }

    /// <summary>What a change is called in a line: "HKCU\…\Explorer\Advanced › HideFileExt", "com.apple.finder › ShowPathbar".</summary>
    public static string PlaceOf(TweakStep step, bool shorten = true) =>
        $"{(shorten && step.Change is not PreferenceChange ? Pages.ReviewSteps.Shorten(step.Place) : step.Place)} › {step.Name}";

    /// <summary>The value's name as the person sees it ("(Standard)" for the default value of a key) – the detail's list of changes.</summary>
    public static string ValueNameOf(TweakChange change) => change is PreferenceChange || change.Name.Length > 0 ? change.Name : T("(Standard)", "(Default)");

    /// <summary>The title of a confirmation: "„Dateiendungen anzeigen“ anwenden?" / "3 Tweaks auf Standard zurücksetzen?".</summary>
    public static string QuestionOf(TweakPlan plan)
    {
        var tweaks = plan.Tweaks;
        var what = tweaks.Count == 1 ? GermanText.Quoted(tweaks[0].Name) : Tweaks(tweaks.Count);
        return plan.Side == TweakSide.Applied ? F("{0} anwenden?", "Apply {0}?", what) : F("{0} auf Standard zurücksetzen?", "Reset {0} to default?", what);
    }

    /// <summary>Why a plan has nothing to do (every chosen tweak is so already, managed or not available): the reasons of its tweaks.</summary>
    public static string NothingToDo(TweakPlan plan) => plan.Skipped.Count switch
    {
        0 => plan.Side == TweakSide.Applied
            ? T("Schon so eingestellt – es gibt nichts anzuwenden.", "Already set this way – there is nothing to apply.")
            : T("Steht schon auf Standard – es gibt nichts zurückzusetzen.", "Already at default – there is nothing to reset."),
        1 => $"{GermanText.Quoted(plan.Skipped[0].Tweak.Name)}: {plan.Skipped[0].Reason}",
        _ => string.Join(" ", plan.Skipped.Select(skip => $"{GermanText.Quoted(skip.Tweak.Name)}: {skip.Reason}")),
    };
}
