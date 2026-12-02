using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Übersicht" (docs/DESIGN.md › UI 1): the health check – "Zustand prüfen", the tiles Datenschutz, Speicherplatz, Geschwindigkeit and
/// Sicherheit with what was found, "Alles bereinigen", the last run and the backups.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class OverviewPage : UserControl
{
    public const string Heading = "Übersicht";

    public const string Intro = "Die Zustandsprüfung zeigt auf einen Blick, was sich bereinigen lässt: Datenschutz, Speicherplatz, Geschwindigkeit und Sicherheit.";

    public const string EmptyText = "Die Zustandsprüfung ist geplant: „Zustand prüfen“, die vier Kacheln und „Alles bereinigen“ kommen mit der Reinigung.";

    public OverviewPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("dashboard", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-overview", window => window.Show(Section.Overview))];
}
