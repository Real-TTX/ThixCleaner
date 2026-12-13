using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Pages;

[assembly: AvaloniaTestApplication(typeof(ThixCleaner.Tests.UiTestApp))]

namespace ThixCleaner.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a user would (the title bar, the sections and their keys, About, the settings, the tray) and screenshots of every
/// page in light and dark (set THIXCLEANER_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README, from the snapshot
/// command).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXCLEANER_SCREENSHOTS");

    /// <summary>The menu of docs/DESIGN.md, in order (the third section is the one of this system).</summary>
    private static readonly string[] MenuLabels =
    [
        "Übersicht", "Reinigung", OperatingSystem.IsMacOS() ? "App-Reste" : "Registry", "Autostart", "Tweaks", "Programme", "Software-Updates",
        "Speicher", "Duplikate", "Verlauf", "Profile", "Einstellungen",
    ];

    [AvaloniaFact]
    public void The_computer_shows_in_the_title_bar_and_the_menu_has_the_sections_of_the_design_in_order()
    {
        using var data = new TestData();
        AppInfo.Pin("1.0.0", "release", 1, "ANNA-PC");
        try
        {
            var window = Open();
            Assert.Equal("ANNA-PC", window.ComputerHeader);
            Assert.Equal(MenuLabels, window.NavItems.Select(item => item.Label));
            // 1 … 9 the first nine, 0 the tenth (Verlauf); Profile, the eleventh, has no key of its own
            var command = OperatingSystem.IsMacOS() ? "⌘" : "Strg";
            Assert.Equal(
                [.. Enumerable.Range(1, 9).Select(key => $"{command}+{key}"), $"{command}+0", null, $"{command}+,"],
                window.NavItems.Select(item => item.Shortcut));
            Assert.Equal(["dashboard", "broom"], window.NavItems.Take(2).Select(item => item.Icon));
            Assert.Equal("sliders", window.NavItems.Single(item => item.Label == "Tweaks").Icon);
            Assert.All(window.NavItems, item => Assert.False(string.IsNullOrEmpty(item.Icon)));
            Assert.Equal(Section.Overview, window.CurrentSection);
            window.Close();
        }
        finally
        {
            AppInfo.Pin(null);
        }
    }

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        SampleData.Create();
        var order = MainWindow.MenuSections.Append(Section.Settings).ToList();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            Assert.IsType<OverviewPage>(window.CurrentPage);
            Save(window, $"overview-{theme}");
            var keys = new (PhysicalKey? Key, Section Section)[]
            {
                (PhysicalKey.Digit2, Section.Clean),
                (PhysicalKey.Digit3, OperatingSystem.IsMacOS() ? Section.Leftovers : Section.Registry),
                (PhysicalKey.Digit4, Section.Startup),
                (PhysicalKey.Digit5, Section.Tweaks),
                (PhysicalKey.Digit6, Section.Programs),
                (PhysicalKey.Digit7, Section.SoftwareUpdates),
                (PhysicalKey.Digit8, Section.Disk),
                (PhysicalKey.Digit9, Section.Duplicates),
                (PhysicalKey.Digit0, Section.History),
                (null, Section.Profiles), // the eleventh section has no key: the menu
                (PhysicalKey.Comma, Section.Settings),
                (PhysicalKey.Digit1, Section.Overview),
            };
            foreach (var (key, section) in keys)
            {
                if (key is { } physical)
                {
                    window.KeyPressQwerty(physical, CommandModifier);
                }
                else
                {
                    window.Show(section);
                }

                Settle(window, waitLonger: true);
                Assert.Equal(section, window.CurrentSection);
                Assert.Equal(MenuLabels[order.IndexOf(section)], window.NavItems.Single(item => item.IsCurrent).Label);
                Save(window, $"{section}-{theme}");
            }

            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            Settle(window);
            Assert.True(window.IsSidebarCollapsed);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void Every_section_shows_its_title_and_the_search_pages_say_what_they_do_before_they_start()
    {
        using var data = new TestData();
        var window = Open();
        var headings = new (Section Section, string Heading)[]
        {
            (Section.Overview, OverviewPage.Heading), (Section.Clean, CleanPage.Heading), (Section.Registry, RegistryPage.Heading),
            (Section.Leftovers, LeftoversPage.Heading), (Section.Startup, StartupPage.Heading), (Section.Tweaks, TweaksPage.Heading),
            (Section.Programs, ProgramsPage.Heading),
            (Section.SoftwareUpdates, SoftwareUpdatesPage.Heading), (Section.Disk, DiskPage.Heading), (Section.Duplicates, DuplicatesPage.Heading),
            (Section.History, HistoryPage.Heading), (Section.Profiles, ProfilesPage.Heading),
        };
        foreach (var (section, heading) in headings)
        {
            window.Show(section);
            Settle(window);
            Assert.Contains(heading, Texts(window));
        }

        // no stub is left: a page that searches says before its first search what the search does
        foreach (var (section, empty) in new[]
                 {
                     (Section.Registry, RegistryPage.EmptyText), (Section.Leftovers, LeftoversPage.EmptyText), (Section.SoftwareUpdates, SoftwareUpdatesPage.EmptyText),
                 })
        {
            window.Show(section);
            Settle(window);
            Assert.Contains(empty, Texts(window));
        }

        // the section of the other system has a page, but no item in the menu
        window.Show(OperatingSystem.IsMacOS() ? Section.Registry : Section.Leftovers);
        Settle(window);
        Assert.DoesNotContain(window.NavItems, item => item.IsCurrent);
        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_have_the_general_tabs_and_name_every_policy()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowSettings(SettingsPage.CloudTab);
        Settle(window);
        var tabs = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window.SettingsPage).OfType<TabControl>().First();
        Assert.Equal(["Allgemein", "Reinigung & Sicherung", "Ausnahmen", "Cookies", "Zeitplan", "Cloud", "Updates", "Erweitert"],
            tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));
        Assert.Equal("Cloud", ((TabItem)tabs.SelectedItem!).Header);
        window.ShowSettings(SettingsPage.AdvancedTab);
        Settle(window);
        var policies = Texts(window).Single(text => text.StartsWith("Administratoren", StringComparison.Ordinal));
        Assert.All(AccessPolicy.Names, name => Assert.Contains(name, policies, StringComparison.Ordinal));
        Assert.Contains(@"HKLM\SOFTWARE\Policies\ThixCleaner", policies, StringComparison.Ordinal);
        Assert.Contains("info.schmoldt.thixcleaner", policies, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen; every page of the menu has its picture.
        Assert.Equal((1360, 860), PictureSize(folder, "main-overview-dark.png"));
        foreach (var page in new[] { "overview", "clean", "startup", "tweaks", "programs", "software-updates", "disk", "duplicates", "history", "profiles", "settings", "cloud", "about", "folded" })
        {
            Assert.Contains($"main-{page}-light.png", report.Written);
        }

        Assert.Contains(OperatingSystem.IsMacOS() ? "main-leftovers-light.png" : "main-registry-light.png", report.Written);

        // the tweaks of both demo computers on either host: the list, a detail, the confirmation, a result
        foreach (var tweaks in new[] { "tweaks", "tweak", "tweak-changes", "tweaks-confirm", "tweaks-done", "tweaks-mac", "tweak-mac", "tweaks-confirm-mac" })
        {
            Assert.Contains($"main-{tweaks}-dark.png", report.Written);
        }
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version and computer name run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_ThixCleaner_in_the_title_bar_on_About_and_in_the_setup()
    {
        // "Thix" and the name in the accent: one word mark everywhere (no name of another app left over from a template)
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["ThixCleaner"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["ThixCleaner", "ThixCleaner"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.ThixCleanerSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixCleaner", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["ThixCleaner"], WordMarks(setup));
            setup.Close();
        }
    }

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Thix".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        Assert.Equal(expected, window.Sidebar.VersionText);
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixCleanerSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixCleaner", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }


    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixCleaner()
    {
        using var data = new TestData();
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // on by default (the schedule and the smart cleaning run in ThixCleaner's process, decided 13.12.2026): the icon is there,
            // the X only hides
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(0, exits);

            // turned off in Einstellungen › Allgemein: no icon, the X ends ThixCleaner instead of hiding into a tray that is not there
            window.ShowFromTray();
            Settle(window);
            window.ShowSettings();
            Settle(window);
            var page = window.SettingsPage;
            Assert.True(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixCleaner", page.TrayRow.Description);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // on again: the icon is back, the X only hides
            page.TraySwitch.IsChecked = true;
            Settle(window);
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
            window.IsExiting = true;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        using var tray = new Tray.TrayIcon(App.Instance);
        var entries = tray.Menu.Build();

        // TRAY-01: name and version, the state, Open, Quit last; no Uninstall. The own items come with the features.
        Assert.Equal([MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open], entries.Take(4).Select(entry => entry.Role));
        Assert.Equal($"ThixCleaner {AppInfo.Version}", entries[0].Text);
        Assert.Equal("Bereit", entries[1].Text);
        Assert.Equal("ThixCleaner öffnen", entries[3].Text);
        Assert.Equal(MatTrayRole.Quit, entries[^1].Role);
        Assert.Equal("Beenden", entries[^1].Text);
        Assert.Equal(["Zustand prüfen", "Jetzt reinigen", "Letzten Lauf rückgängig machen"],
            entries.Where(entry => entry.Role == MatTrayRole.Own).Select(entry => entry.Text));
        Assert.Equal(MatStateKind.Custom, Tray.TrayIcon.State.Kind);

        // An update waiting adds "Update installieren …" before Quit.
        tray.SetUpdateAvailable(true);
        Assert.Contains(tray.Menu.Build(), entry => entry.Role == MatTrayRole.InstallUpdate);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value ThixCleaner gives is its accent (App.Accent). The
        // colours of the DATA (cards, events, elements) are the validated palette in Core (DataPalette).
        var source = Path.Combine(Repository.Root, "src", "ThixCleaner");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 1000, WindowHeight = 700 });
        var window = new MainWindow();
        window.ShowFromTray();
        Settle(window);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((1000d, 700d), (window.Width, window.Height));
        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1100;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1100d, 700d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new Core.Models.AppSettings();
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(defaults.WindowWidth * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/ThixCleaner there) and never edited here: every
        // file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "ThixCleaner", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // The contract of MatCloud is copied from there (node ../MatCloud/tools/contract-copy.js src/ThixCleaner.Core) and never edited here:
        // every file matches the hash its manifest names (SHA-256 of the text with LF line ends, the header line included), and the folder
        // has no file the manifest does not name.
        var folder = Path.Combine(Repository.Root, "src", "ThixCleaner.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());
    }


    /// <summary>Every text shown in the window.</summary>
    private static List<string> Texts(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Select(text => text.Text ?? "").ToList();

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1360, double height = 860)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>Runs the dispatcher until the condition holds (background work), at most five seconds.</summary>
    private static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            Settle(window);
        }
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
