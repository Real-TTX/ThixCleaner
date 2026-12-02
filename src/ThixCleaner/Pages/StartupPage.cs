using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// "Autostart" (docs/DESIGN.md › UI 4): what starts at sign-in, with the toolbar (Quelle, Status) and the detail with Aktivieren /
/// Deaktivieren, Im Ordner zeigen and Löschen.
/// A stub of the scaffolding: the title, what the page is for and an empty state, until the feature is built.
/// </summary>
public sealed class StartupPage : UserControl
{
    public const string Heading = "Autostart";

    public const string Intro = "Was beim Anmelden mitstartet. Deaktivieren und Löschen lassen sich im Verlauf rückgängig machen.";

    public const string EmptyText = "Die Liste der Autostart-Einträge ist geplant.";

    public StartupPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Content = PageLayout.List(Heading, Intro, toolbar: null, new InfoBar(),
            PageLayout.EmptyState("power", EmptyText), new ActionBar());
    }

    /// <summary>The picture of the page.</summary>
    public static IEnumerable<SnapshotScene> Scenes() => [new("main-startup", window => window.Show(Section.Startup))];
}
