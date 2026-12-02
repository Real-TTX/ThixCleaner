using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Duplikate" (docs/DESIGN.md › UI 8): the duplicate finder – folders, criteria, groups, "alle außer der neuesten / ältesten", remove.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class DuplicatesPage : UserControl
{
    public const string Heading = "Duplikate";

    public const string Intro = "Gleiche Dateien in deinen Ordnern finden – nach Name, Größe, Datum oder Inhalt – und die überflüssigen Kopien entfernen.";

    public const string EmptyText = "Die Suche nach Duplikaten ist geplant.";

    public DuplicatesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("copy", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-duplicates", window => window.Show(Section.Duplicates))];
}
