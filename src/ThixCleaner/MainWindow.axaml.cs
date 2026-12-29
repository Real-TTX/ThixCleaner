using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Platform;
using ThixCleaner.Pages;

namespace ThixCleaner;

/// <summary>The sections of the menu (docs/DESIGN.md › UI), in their order.</summary>
public enum Section
{
    Overview,
    Clean,

    /// <summary>Windows only: the registry cleaner.</summary>
    Registry,

    /// <summary>macOS only: the leftovers of removed apps.</summary>
    Leftovers,
    Startup,

    /// <summary>Both systems: the vetted settings of the system (the tweaks of the machine's system).</summary>
    Tweaks,
    Programs,
    SoftwareUpdates,
    Disk,
    Duplicates,
    History,
    Profiles,
    Settings,
}

/// <summary>
/// The main window: the sections of the cleaner, the settings and About in one window (DESK-03/04). The computer ThixCleaner looks after is in
/// the middle of the title bar. With "Anwendung ins Tray minimieren" (TrayBehavior) closing the window only hides it: ThixCleaner keeps running in
/// the tray / menu bar (schedule, notifications); without it closing ends ThixCleaner like "Beenden".
/// Keys: Ctrl/Cmd+1 … 9 the first nine sections, +0 the tenth (Verlauf), +, the settings, +B fold the menu, F5 refresh the page.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly Dictionary<Section, Lazy<Control>> _pages = [];
    private readonly Dictionary<Section, MatNavItem> _items = [];
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new Core.Models.AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };
        ToolTip.SetTip(ComputerPanel, T("Dieser Computer", "This computer"));
        ShowComputer();

        foreach (var section in Enum.GetValues<Section>())
        {
            var current = section;
            _pages[section] = new Lazy<Control>(() => CreatePage(current));
        }

        var command = Ui.CommandKey.Name;
        BuildMenu();

        _items[Section.Settings] = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Settings = _items[Section.Settings];
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => Show(_items.First(pair => pair.Value == item).Key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();

        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshCloudStatus);
        ApplySidebar();
        ShowOverview();
    }

    /// <summary>
    /// The sections in the menu, in their order (without the settings below the line): on Windows "Registry", on macOS "App-Reste" at the third
    /// place – what does not apply to the machine is not shown (Machine.Platform decides, so the demo can show the other system). "Tweaks" follows
    /// "Autostart" on both systems.
    /// </summary>
    public static IReadOnlyList<Section> MenuSections => Core.Machines.Machine.IsLinux ? [Section.Overview, Section.Clean, Section.Disk, Section.Duplicates, Section.History, Section.Profiles] :
    [
        Section.Overview, Section.Clean, Core.Machines.Machine.IsMacOS ? Section.Leftovers : Section.Registry, Section.Startup, Section.Tweaks,
        Section.Programs, Section.SoftwareUpdates, Section.Disk, Section.Duplicates, Section.History, Section.Profiles,
    ];

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    /// <summary>The computer in the middle of the title bar (tests).</summary>
    public string ComputerHeader => ComputerName.Text ?? "";

    /// <summary>The items of the menu (tests): the sections in their order, then the settings.</summary>
    public IReadOnlyList<MatNavItem> NavItems => [.. Sidebar.Items, Sidebar.Settings!];

    /// <summary>The section shown (null: About).</summary>
    public Section? CurrentSection { get; private set; }

    public object? CurrentPage => PageHost.Content;

    public OverviewPage OverviewPage => PageOf<OverviewPage>(Section.Overview);

    public CleanPage CleanPage => PageOf<CleanPage>(Section.Clean);

    public RegistryPage RegistryPage => PageOf<RegistryPage>(Section.Registry);

    public LeftoversPage LeftoversPage => PageOf<LeftoversPage>(Section.Leftovers);

    public StartupPage StartupPage => PageOf<StartupPage>(Section.Startup);

    public TweaksPage TweaksPage => PageOf<TweaksPage>(Section.Tweaks);

    public ProgramsPage ProgramsPage => PageOf<ProgramsPage>(Section.Programs);

    public SoftwareUpdatesPage SoftwareUpdatesPage => PageOf<SoftwareUpdatesPage>(Section.SoftwareUpdates);

    public DiskPage DiskPage => PageOf<DiskPage>(Section.Disk);

    public DuplicatesPage DuplicatesPage => PageOf<DuplicatesPage>(Section.Duplicates);

    public HistoryPage HistoryPage => PageOf<HistoryPage>(Section.History);

    public ProfilesPage ProfilesPage => PageOf<ProfilesPage>(Section.Profiles);

    public SettingsPage SettingsPage => PageOf<SettingsPage>(Section.Settings);

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    /// <summary>The picture of the window with the menu folded to its icons.</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-folded", window =>
        {
            window.ShowOverview();
            window.ToggleSidebar();
        })
        {
            Leave = window => window.ToggleSidebar(),
        },
    ];

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        var wasHidden = !IsVisible;
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (wasHidden && PageHost.Content is IPage page)
        {
            // the page stopped what it was doing in the background when the window went to the tray
            page.Refresh();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    /// <summary>Shows a section (its item in the menu marked; a section this system does not have is shown without one).</summary>
    public void Show(Section section)
    {
        Sidebar.Select(_items.GetValueOrDefault(section));
        var page = _pages[section].Value;
        LeavePage(page);
        PageHost.Content = page;
        CurrentSection = section;
        if (page is IPage refreshable)
        {
            refreshable.Refresh();
        }
    }

    public void ShowOverview() => Show(Section.Overview);

    /// <summary>Opens a run in "Verlauf" ("Im Verlauf ansehen" of the pages, the notification after a run), on a tab of its detail.</summary>
    public void ShowRun(Guid runId, string? tab = null)
    {
        Show(Section.History);
        HistoryPage.ShowRun(runId, tab);
    }

    public void ShowSettings(string? tab = null)
    {
        Show(Section.Settings);
        if (tab is not null)
        {
            SettingsPage.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        LeavePage(_about.Value);
        PageHost.Content = _about.Value;
        CurrentSection = null;
    }

    /// <summary>The person closes the window. Not so when ThixCleaner ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixCleaner keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then
        // it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixCleaner ("Anwendung ins Tray minimieren" is off); App ends it like "Beenden". Tests listen
    /// here instead of ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixCleaner ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        HideToTray();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    /// <summary>The key of the n-th section of the menu: 1 … 9, then 0 (Verlauf); null for any further one (Profile).</summary>
    private static string? KeyOf(int index) => index switch
    {
        < 9 => (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        9 => "0",
        _ => null,
    };

    private static (string Icon, string Label) NavOf(Section section) => section switch
    {
        Section.Overview => ("dashboard", T("Übersicht", "Overview")),
        Section.Clean => ("broom", T("Reinigung", "Cleaning")),
        Section.Registry => ("registry", "Registry"),
        Section.Leftovers => ("archive", T("App-Reste", "App leftovers")),
        Section.Startup => ("power", T("Autostart", "Startup")),
        Section.Tweaks => ("sliders", "Tweaks"),
        Section.Programs => ("box", T("Programme", "Programs")),
        Section.SoftwareUpdates => ("refresh", T("Software-Updates", "Software updates")),
        Section.Disk => ("hard-drive", T("Speicher", "Disk")),
        Section.Duplicates => ("copy", T("Duplikate", "Duplicates")),
        Section.History => ("restore", T("Verlauf", "History")),
        Section.Profiles => ("list-checks", T("Profile", "Profiles")),
        _ => ("settings", T("Einstellungen", "Settings")),
    };

    private static Control CreatePage(Section section) => section switch
    {
        Section.Overview => new OverviewPage(),
        Section.Clean => new CleanPage(),
        Section.Registry => new RegistryPage(),
        Section.Leftovers => new LeftoversPage(),
        Section.Startup => new StartupPage(),
        Section.Tweaks => new TweaksPage(),
        Section.Programs => new ProgramsPage(),
        Section.SoftwareUpdates => new SoftwareUpdatesPage(),
        Section.Disk => new DiskPage(),
        Section.Duplicates => new DuplicatesPage(),
        Section.History => new HistoryPage(),
        Section.Profiles => new ProfilesPage(),
        _ => new SettingsPage(),
    };

    private T PageOf<T>(Section section) where T : Control => (T)_pages[section].Value;

    /// <summary>The computer in the title bar.</summary>
    private void ShowComputer()
    {
        ComputerName.Text = Core.Machines.Machine.ComputerName;
        AutomationProperties.SetName(ComputerPanel, $"Computer: {Core.Machines.Machine.ComputerName}");
    }

    /// <summary>The sections of the machine in the menu, with their keys (the settings below the line stay).</summary>
    private void BuildMenu()
    {
        foreach (var section in _items.Keys.Where(section => section != Section.Settings).ToList())
        {
            _items.Remove(section);
        }

        Sidebar.Items.Clear();
        var menu = MenuSections;
        for (var index = 0; index < menu.Count; index++)
        {
            var (icon, label) = NavOf(menu[index]);
            var item = new MatNavItem(icon, label, KeyOf(index) is { } key ? $"{Ui.CommandKey.Name}+{key}" : null);
            _items[menu[index]] = item;
            Sidebar.Items.Add(item);
        }
    }

    /// <summary>
    /// Shows the machine looked after now (the pictures draw a page of the other system on its demo computer, ReviewSteps.OnDemoOf): the title
    /// bar names it and the menu has its sections (Registry or App-Reste).
    /// </summary>
    public void ShowMachine()
    {
        ShowComputer();
        if (MenuSections.SequenceEqual(_items.Keys.Where(section => section != Section.Settings).Order()))
        {
            return;
        }

        BuildMenu();
        Sidebar.Select(CurrentSection is { } current ? _items.GetValueOrDefault(current) : null);
    }

    /// <summary>The window goes to the tray: the page shown stops what it does in the background (it starts again in <see cref="ShowFromTray"/>).</summary>
    private void HideToTray()
    {
        if (PageHost.Content is IPage page)
        {
            page.Leave();
        }

        Hide();
    }

    /// <summary>The page shown is replaced by <paramref name="next"/>: it is told so.</summary>
    private void LeavePage(Control next)
    {
        if (PageHost.Content is IPage page && !ReferenceEquals(page, next))
        {
            page.Leave();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e.Key == Key.F5 && PageHost.Content is IPage page)
        {
            e.Handled = true;
            page.Refresh();
            return;
        }

        if (!e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            return;
        }

        Action? show = e.Key switch
        {
            >= Key.D1 and <= Key.D9 when e.Key - Key.D1 < MenuSections.Count => () => Show(MenuSections[e.Key - Key.D1]),
            Key.D0 when MenuSections.Count > 9 => () => Show(MenuSections[9]),
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            _ => null,
        };
        if (show is not null)
        {
            e.Handled = true;
            show();
        }
    }

    // ---- The foot of the menu ---------------------------------------------------------------------------------------------

    /// <summary>The cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 10), Children = { CloudStatus } };
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Synchronisiert · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Synchronisiere …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit Cloud verbinden", "Connect to cloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1})", "{0} (last {1})", status.Message, last.ToString("T", Culture)) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

/// <summary>
/// A page that does something while it is shown (a scan, a live list): the window asks it to show it again (switching to it, F5, back from the
/// tray) and tells it when it is left (another page, the tray), so it can stop what it does in the background.
/// </summary>
public interface IPage
{
    void Refresh();

    /// <summary>The window shows another page or went to the tray: stop background work until <see cref="Refresh"/>.</summary>
    void Leave()
    {
    }
}
