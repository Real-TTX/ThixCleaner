using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Verlauf" (docs/DESIGN.md › UI 9): the runs with the toolbar and pagination; the detail with the tabs Übersicht | Elemente | Protokoll,
/// "Rückgängig machen" and the backup.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class HistoryPage : UserControl
{
    public const string Heading = "Verlauf";

    public const string Intro = "Jede Reinigung mit ihren Elementen und ihrem Protokoll – was in der Sicherung liegt, holst du hier zurück.";

    public const string EmptyText = "Noch keine Reinigung. Der Verlauf ist geplant.";

    public HistoryPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("restore", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-history", window => window.Show(Section.History))];
}
