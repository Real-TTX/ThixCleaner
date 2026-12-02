using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Reinigung" (docs/DESIGN.md › UI 2): the cleaner tree (category › group › cleaner) with risk and revert badges, the profile, "Analysieren",
/// the result table and "Reinigen" with the confirmation.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class CleanPage : UserControl
{
    public const string Heading = "Reinigung";

    public const string Intro = "Temporäre Dateien, Caches und Browser-Spuren auswählen, analysieren und bereinigen – was entfernt wird, kommt zuerst in die Sicherung.";

    public const string EmptyText = "Noch keine Analyse. Die Reinigung mit ihren Bereichen ist geplant.";

    public CleanPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("broom", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-clean", window => window.Show(Section.Clean))];
}
