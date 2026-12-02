using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Registry" (Windows only, docs/DESIGN.md › UI 3): scan, the table of issues with its toolbar, "Ausgewählte beheben" – every value and key
/// is backed up first (snapshot and .reg).
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class RegistryPage : UserControl
{
    public const string Heading = "Registry";

    public const string Intro = "Verwaiste Einträge der Registry finden und beheben: fehlende DLLs, ungültige Programmpfade, alte Deinstallationseinträge. Jeder Wert wird vorher gesichert.";

    public const string EmptyText = "Noch keine Prüfung. Die Registry-Reinigung ist geplant.";

    public RegistryPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("registry", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page (only where this system has the section).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
        MainWindow.MenuSections.Contains(Section.Registry) ? [new("main-registry", window => window.Show(Section.Registry))] : [];
}
