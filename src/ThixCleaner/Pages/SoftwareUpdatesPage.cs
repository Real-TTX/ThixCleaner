using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Software-Updates" (docs/DESIGN.md › UI 6): the outdated programs (winget on Windows, Homebrew and mas on macOS), "Aktualisieren" and
/// "Alle aktualisieren".
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class SoftwareUpdatesPage : UserControl
{
    public const string Heading = "Software-Updates";

    public const string Intro = "Programme, für die es eine neuere Version gibt – unter Windows über winget, unter macOS über Homebrew und den App Store.";

    public const string EmptyText = "Die Suche nach Updates ist geplant.";

    public SoftwareUpdatesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("refresh", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-software-updates", window => window.Show(Section.SoftwareUpdates))];
}
