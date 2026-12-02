using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Programme" (docs/DESIGN.md › UI 5): the installed programs with the toolbar, the detail with its facts, "Deinstallieren" and
/// "Eintrag entfernen".
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class ProgramsPage : UserControl
{
    public const string Heading = "Programme";

    public const string Intro = "Die installierten Programme mit Version, Herausgeber und Größe – deinstallieren und verwaiste Einträge entfernen.";

    public const string EmptyText = "Die Liste der Programme ist geplant.";

    public ProgramsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("box", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-programs", window => window.Show(Section.Programs))];
}
