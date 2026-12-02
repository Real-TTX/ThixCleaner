using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "App-Reste" (macOS only, docs/DESIGN.md › UI 3): the folders and files of apps that are no longer installed (Application Support, Caches,
/// Preferences, Containers …), never com.apple.*; removed into the backup.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class LeftoversPage : UserControl
{
    public const string Heading = "App-Reste";

    public const string Intro = "Ordner und Einstellungen von Apps, die nicht mehr installiert sind – in der Library unter Application Support, Caches, Preferences und Containers.";

    public const string EmptyText = "Noch keine Suche. Die Suche nach App-Resten ist geplant.";

    public LeftoversPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("archive", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page (only where this system has the section).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
        MainWindow.MenuSections.Contains(Section.Leftovers) ? [new("main-leftovers", window => window.Show(Section.Leftovers))] : [];
}
