using ThixCleaner.Core.Business;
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
        TweakState.Applied => ("Geändert", "Mat.Accent"),
        TweakState.Partial => ("Teilweise", "Mat.Info"),
        TweakState.Unknown => (entry.Changes.Any(change => change.Side == ChangeSide.Unreadable) ? "Unbekannt" : "Eigener Wert", "Mat.Warning"),
        TweakState.Managed => ("Verwaltet", "Mat.TextMuted"),
        TweakState.NotAvailable => ("Nicht verfügbar", "Mat.TextFaint"),
        _ => ("Standard", "Mat.TextFaint"),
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
        TweakEffect.ExplorerRestart => "Wirkt nach einem Neustart des Explorers.",
        TweakEffect.FinderRestart => "Wirkt nach einem Neustart des Finders.",
        TweakEffect.DockRestart => "Wirkt nach einem Neustart des Docks.",
        TweakEffect.MenuBarRestart => "Wirkt nach einem Neustart der Menüleiste.",
        TweakEffect.SignOut => "Wirkt nach dem nächsten Abmelden.",
        TweakEffect.Restart => "Wirkt nach einem Neustart des Computers.",
        _ => "Wirkt sofort.",
    };

    /// <summary>When it shows, for the fact "Wirkt": "Sofort", "Nach einem Neustart des Explorers", "Nach dem nächsten Abmelden" …</summary>
    public static string WhenOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "Nach einem Neustart des Explorers",
        TweakEffect.FinderRestart => "Nach einem Neustart des Finders",
        TweakEffect.DockRestart => "Nach einem Neustart des Docks",
        TweakEffect.MenuBarRestart => "Nach einem Neustart der Menüleiste",
        TweakEffect.SignOut => "Nach dem nächsten Abmelden",
        TweakEffect.Restart => "Nach einem Neustart des Computers",
        _ => "Sofort",
    };

    /// <summary>The short hint of a row: "nach Explorer-Neustart", "nach dem Abmelden" (empty: at once).</summary>
    public static string HintOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "nach Explorer-Neustart",
        TweakEffect.FinderRestart => "nach Finder-Neustart",
        TweakEffect.DockRestart => "nach Dock-Neustart",
        TweakEffect.MenuBarRestart => "nach Neustart der Menüleiste",
        TweakEffect.SignOut => "nach dem Abmelden",
        TweakEffect.Restart => "nach einem Neustart",
        _ => "",
    };

    /// <summary>Whether ThixCleaner can restart what the effect needs (on the person's click): Explorer, Finder, Dock, the menu bar.</summary>
    public static bool CanRestart(TweakEffect effect) =>
        effect is TweakEffect.ExplorerRestart or TweakEffect.FinderRestart or TweakEffect.DockRestart or TweakEffect.MenuBarRestart;

    /// <summary>The button of a restart: "Explorer neu starten", "Finder neu starten", "Dock neu starten", "Menüleiste neu starten".</summary>
    public static string RestartOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "Explorer neu starten",
        TweakEffect.FinderRestart => "Finder neu starten",
        TweakEffect.DockRestart => "Dock neu starten",
        _ => "Menüleiste neu starten",
    };

    /// <summary>What a restart did: "Der Explorer wurde neu gestartet." …</summary>
    public static string RestartedOf(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "Der Explorer wurde neu gestartet – die Änderungen sind jetzt zu sehen.",
        TweakEffect.FinderRestart => "Der Finder wurde neu gestartet – die Änderungen sind jetzt zu sehen.",
        TweakEffect.DockRestart => "Das Dock wurde neu gestartet – die Änderungen sind jetzt zu sehen.",
        _ => "Die Menüleiste wurde neu gestartet – die Änderungen sind jetzt zu sehen.",
    };

    /// <summary>
    /// The note of an effect after a run or in the confirmation: what still has to happen and that ThixCleaner restarts only on a click (and never
    /// signs out or restarts the computer).
    /// </summary>
    public static string EffectNote(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => "Die Änderung zeigt sich nach einem Neustart des Explorers – „Explorer neu starten“ erledigt das, nie von selbst. " +
                                       "Offene Explorer-Fenster schließen sich dabei.",
        TweakEffect.FinderRestart => "Die Änderung zeigt sich nach einem Neustart des Finders – „Finder neu starten“ erledigt das, nie von selbst. Seine " +
                                     "Fenster schließen sich dabei, laufende Kopiervorgänge brechen ab.",
        TweakEffect.DockRestart => "Die Änderung zeigt sich nach einem Neustart des Docks – „Dock neu starten“ erledigt das, nie von selbst.",
        TweakEffect.MenuBarRestart => "Die Änderung zeigt sich nach einem Neustart der Menüleiste – „Menüleiste neu starten“ erledigt das, nie von selbst.",
        TweakEffect.SignOut => "Die Änderung wirkt nach dem nächsten Abmelden – ThixCleaner meldet nicht selbst ab.",
        TweakEffect.Restart => "Die Änderung wirkt nach einem Neustart des Computers – ThixCleaner startet ihn nicht selbst neu.",
        _ => "",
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
        ChangeSide.Applied => ("Angewendet", "Mat.Accent"),
        ChangeSide.Default => ("Standard", "Mat.TextFaint"),
        ChangeSide.Both => ("Passt zu beiden", "Mat.TextFaint"),
        ChangeSide.Other => ("Eigener Wert", "Mat.Warning"),
        _ => ("Nicht lesbar", "Mat.Warning"),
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
        return string.Join(" oder ", new[] { state.DefaultText }.Concat(others).Distinct());
    }

    /// <summary>"Windows 11 24H2", "macOS 15 Sequoia" – the version without its build (the tile; the build is its detail).</summary>
    public static string SystemOf(Version version, OsPlatform platform) =>
        TweakService.VersionName(platform == OsPlatform.Windows ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : version, platform);

    /// <summary>"Build 26100.4349", "Version 15.5".</summary>
    public static string BuildOf(Version version, OsPlatform platform) => platform == OsPlatform.Windows
        ? version.Revision > 0 ? $"Build {version.Build}.{version.Revision}" : $"Build {Math.Max(0, version.Build)}"
        : $"Version {version.ToString(version.Build >= 0 ? 3 : 2)}";

    /// <summary>"1 Tweak", "12 Tweaks".</summary>
    public static string Tweaks(int count) => Count(count, "Tweak", "Tweaks");

    /// <summary>What a change is called in a line: "HKCU\…\Explorer\Advanced › HideFileExt", "com.apple.finder › ShowPathbar".</summary>
    public static string PlaceOf(TweakStep step, bool shorten = true) =>
        $"{(shorten && step.Change is not PreferenceChange ? Pages.ReviewSteps.Shorten(step.Place) : step.Place)} › {step.Name}";

    /// <summary>The value's name as the person sees it ("(Standard)" for the default value of a key) – the detail's list of changes.</summary>
    public static string ValueNameOf(TweakChange change) => change is PreferenceChange || change.Name.Length > 0 ? change.Name : "(Standard)";

    /// <summary>The title of a confirmation: "„Dateiendungen anzeigen“ anwenden?" / "3 Tweaks auf Standard zurücksetzen?".</summary>
    public static string QuestionOf(TweakPlan plan)
    {
        var tweaks = plan.Tweaks;
        var what = tweaks.Count == 1 ? $"„{tweaks[0].Name}“" : Tweaks(tweaks.Count);
        return plan.Side == TweakSide.Applied ? $"{what} anwenden?" : $"{what} auf Standard zurücksetzen?";
    }

    /// <summary>Why a plan has nothing to do (every chosen tweak is so already, managed or not available): the reasons of its tweaks.</summary>
    public static string NothingToDo(TweakPlan plan) => plan.Skipped.Count switch
    {
        0 => plan.Side == TweakSide.Applied ? "Schon so eingestellt – es gibt nichts anzuwenden." : "Steht schon auf Standard – es gibt nichts zurückzusetzen.",
        1 => $"„{plan.Skipped[0].Tweak.Name}“: {plan.Skipped[0].Reason}",
        _ => string.Join(" ", plan.Skipped.Select(skip => $"„{skip.Tweak.Name}“: {skip.Reason}")),
    };
}
