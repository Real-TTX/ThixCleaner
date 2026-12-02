using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Speicher" (docs/DESIGN.md › UI 7): the disk analyzer – categories by extension, the biggest folders and files, "Im Ordner zeigen" and
/// "Entfernen".
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class DiskPage : UserControl
{
    public const string Heading = "Speicher";

    public const string Intro = "Was den Platz belegt: die größten Ordner und Dateien eines Laufwerks oder Ordners, nach Art (Bilder, Videos, Dokumente …).";

    public const string EmptyText = "Die Speicheranalyse ist geplant.";

    public DiskPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("hard-drive", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-disk", window => window.Show(Section.Disk))];
}
