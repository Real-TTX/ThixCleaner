using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Profile" (docs/DESIGN.md › UI 10): the cleaning profiles – list page and create/update page (Allgemein | Bereiche | Eigene Ordner |
/// Ausnahmen | Zeitplan) with delete.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class ProfilesPage : UserControl
{
    public const string Heading = "Profile";

    public const string Intro = "Reinigungsprofile: welche Bereiche, eigene Ordner, Ausnahmen und ein Zeitplan. „Standard“ sind die Voreinstellungen.";

    public const string EmptyText = "Die Reinigungsprofile sind geplant.";

    public ProfilesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("list-checks", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-profiles", window => window.Show(Section.Profiles))];
}
