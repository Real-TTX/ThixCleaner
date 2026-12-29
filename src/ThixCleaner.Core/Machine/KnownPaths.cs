using System.Runtime.InteropServices;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>The folders the cleaners and the protection rules name (resolved by <see cref="KnownPaths"/> for each machine).</summary>
public enum KnownFolder
{
    // ---- both systems ----
    /// <summary>The temporary files of the user (%TEMP%, $TMPDIR).</summary>
    UserTemp,

    /// <summary>The user's folder (C:\Users\Anna, /Users/anna).</summary>
    UserProfile,

    /// <summary>The same as <see cref="UserProfile"/> (the word of macOS).</summary>
    Home,

    Desktop,
    Documents,
    Downloads,
    Pictures,
    Music,

    /// <summary>Videos (Windows), Movies (macOS).</summary>
    Videos,

    /// <summary>The drive of the system ("C:\", "/").</summary>
    SystemDrive,

    /// <summary>The folder of all users (C:\Users, /Users).</summary>
    Users,

    /// <summary>ThixCleaner's own data (database, settings, backups) – always protected.</summary>
    ThixCleanerData,

    // ---- Windows ----
    Windows,

    /// <summary>C:\Windows\System32.</summary>
    System,

    WindowsTemp,
    ProgramFiles,
    ProgramFilesX86,
    ProgramData,
    LocalAppData,
    RoamingAppData,
    LocalLowAppData,

    /// <summary>The recent documents (…\Microsoft\Windows\Recent).</summary>
    Recent,

    StartMenu,
    CommonStartMenu,

    /// <summary>The startup folder of the user.</summary>
    Startup,

    /// <summary>The startup folder of all users.</summary>
    CommonStartup,

    /// <summary>C:\$Recycle.Bin (one folder per user SID).</summary>
    RecycleBin,

    // ---- macOS ----
    /// <summary>~/Library.</summary>
    Library,

    /// <summary>~/Library/Caches.</summary>
    LibraryCaches,

    /// <summary>~/Library/Logs.</summary>
    LibraryLogs,

    /// <summary>~/Library/Application Support.</summary>
    ApplicationSupport,

    /// <summary>~/Library/Preferences.</summary>
    Preferences,

    /// <summary>~/Library/Containers.</summary>
    Containers,

    /// <summary>~/Library/LaunchAgents.</summary>
    LaunchAgents,

    /// <summary>~/Library/Logs/DiagnosticReports.</summary>
    DiagnosticReports,

    /// <summary>~/.Trash.</summary>
    Trash,

    /// <summary>/Applications.</summary>
    Applications,

    /// <summary>~/Applications.</summary>
    UserApplications,

    /// <summary>/Library.</summary>
    SystemLibrary,

    /// <summary>/Library/Caches.</summary>
    SystemCaches,

    /// <summary>/Library/Logs.</summary>
    SystemLogs,

    /// <summary>/Library/LaunchAgents.</summary>
    SystemLaunchAgents,

    /// <summary>/Library/LaunchDaemons.</summary>
    SystemLaunchDaemons,
}

/// <summary>
/// The resolved folders of one machine (<see cref="Machine.Paths"/>): this computer (<see cref="ForThisComputer"/>), the demo computer
/// (<see cref="ForDemo"/>: C:\Users\Anna, /Users/anna) or a test sandbox. A folder the system does not have is null.
/// </summary>
public sealed class KnownPaths
{
    private readonly Dictionary<KnownFolder, string> _folders;
    private readonly Func<string>? _dataFolder;

    public KnownPaths(OsPlatform platform, IReadOnlyDictionary<KnownFolder, string> folders, Func<string>? dataFolder = null)
    {
        Platform = platform;
        _folders = folders.ToDictionary(pair => pair.Key, pair => MachinePath.Normalize(pair.Value));
        _dataFolder = dataFolder;
        if (!_folders.ContainsKey(KnownFolder.Home) && _folders.TryGetValue(KnownFolder.UserProfile, out var profile))
        {
            _folders[KnownFolder.Home] = profile;
        }

        if (!_folders.ContainsKey(KnownFolder.UserProfile) && _folders.TryGetValue(KnownFolder.Home, out var home))
        {
            _folders[KnownFolder.UserProfile] = home;
        }
    }

    public OsPlatform Platform { get; }

    /// <summary>The folder, or null when the system has none.</summary>
    public string? this[KnownFolder folder] => folder == KnownFolder.ThixCleanerData ? DataFolder : _folders.GetValueOrDefault(folder);

    /// <summary>Every folder this machine has.</summary>
    public IReadOnlyDictionary<KnownFolder, string> All =>
        Enum.GetValues<KnownFolder>().Where(folder => this[folder] is not null).ToDictionary(folder => folder, folder => this[folder]!);

    /// <summary>ThixCleaner's own data (database, settings, backups).</summary>
    public string DataFolder => MachinePath.Normalize(_dataFolder?.Invoke() ?? _folders.GetValueOrDefault(KnownFolder.ThixCleanerData) ?? AppPaths.DataDirectory);

    /// <summary>The backups of the runs (one folder per run).</summary>
    public string BackupFolder => MachinePath.Combine(DataFolder, "backups");

    /// <summary>A folder below a known one ("Microsoft/Edge/User Data"); null when the known folder does not exist here.</summary>
    public string? Resolve(KnownFolder folder, string relative = "") => this[folder] is { } root ? MachinePath.Combine(root, relative) : null;

    /// <summary>The folders that do not change (every one but ThixCleaner's data folder) – the protection rules walk them for every path.</summary>
    internal IEnumerable<KeyValuePair<KnownFolder, string>> Fixed => _folders.Where(pair => pair.Key != KnownFolder.ThixCleanerData);

    /// <summary>The folders of this computer (read from the system; nothing is created).</summary>
    public static KnownPaths ForThisComputer() => OperatingSystem.IsMacOS() ? ForThisMac() : OperatingSystem.IsLinux() ? ForThisLinux() : ForThisWindows();

    /// <summary>The demo computer: Windows "ANNA-PC" (C:\Users\Anna) or Anna's MacBook (/Users/anna).</summary>
    public static KnownPaths ForDemo(OsPlatform platform) => platform == OsPlatform.Windows
        ? new KnownPaths(platform, WindowsLayout(@"C:\Users\Anna", @"C:\Windows", @"C:\ProgramData"),
            () => @"C:\Users\Anna\AppData\Local\ThixCleaner")
        : platform == OsPlatform.Linux ? new KnownPaths(platform, LinuxLayout("/home/anna", _ => null), () => "/home/anna/.local/share/ThixCleaner")
        : new KnownPaths(platform, MacLayout("/Users/anna", "/var/folders/7x/k2m9xq1d4z5bq8l3n0t6w2rc0000gn/T"),
            () => "/Users/anna/Library/Application Support/ThixCleaner");

    /// <summary>A layout below a sandbox folder of a test (real files in a temp folder: C:\…\sandbox\Users\Anna …).</summary>
    public static KnownPaths ForSandbox(string sandbox, OsPlatform platform, Func<string>? dataFolder = null)
    {
        var layout = platform == OsPlatform.Windows
            ? WindowsLayout(MachinePath.Combine(sandbox, "Users", "Anna"), MachinePath.Combine(sandbox, "Windows"), MachinePath.Combine(sandbox, "ProgramData"))
            : MacLayout(MachinePath.Combine(sandbox, "Users", "anna"), MachinePath.Combine(sandbox, "tmp"));
        layout[KnownFolder.SystemDrive] = MachinePath.Normalize(sandbox);
        return new KnownPaths(platform, layout, dataFolder ?? (() => AppPaths.DataDirectory));
    }

    private static Dictionary<KnownFolder, string> WindowsLayout(string profile, string windows, string programData)
    {
        var drive = MachinePath.Root(profile);
        var local = MachinePath.Combine(profile, "AppData", "Local");
        var roaming = MachinePath.Combine(profile, "AppData", "Roaming");
        var programFiles = MachinePath.Combine(MachinePath.GetParent(windows) ?? drive, "Program Files");
        return new Dictionary<KnownFolder, string>
        {
            [KnownFolder.SystemDrive] = drive,
            [KnownFolder.Users] = MachinePath.GetParent(profile) ?? drive,
            [KnownFolder.UserProfile] = profile,
            [KnownFolder.UserTemp] = MachinePath.Combine(local, "Temp"),
            [KnownFolder.LocalAppData] = local,
            [KnownFolder.RoamingAppData] = roaming,
            [KnownFolder.LocalLowAppData] = MachinePath.Combine(profile, "AppData", "LocalLow"),
            [KnownFolder.Desktop] = MachinePath.Combine(profile, "Desktop"),
            [KnownFolder.Documents] = MachinePath.Combine(profile, "Documents"),
            [KnownFolder.Downloads] = MachinePath.Combine(profile, "Downloads"),
            [KnownFolder.Pictures] = MachinePath.Combine(profile, "Pictures"),
            [KnownFolder.Music] = MachinePath.Combine(profile, "Music"),
            [KnownFolder.Videos] = MachinePath.Combine(profile, "Videos"),
            [KnownFolder.Windows] = windows,
            [KnownFolder.System] = MachinePath.Combine(windows, "System32"),
            [KnownFolder.WindowsTemp] = MachinePath.Combine(windows, "Temp"),
            [KnownFolder.ProgramFiles] = programFiles,
            [KnownFolder.ProgramFilesX86] = programFiles + " (x86)",
            [KnownFolder.ProgramData] = programData,
            [KnownFolder.Recent] = MachinePath.Combine(roaming, "Microsoft", "Windows", "Recent"),
            [KnownFolder.StartMenu] = MachinePath.Combine(roaming, "Microsoft", "Windows", "Start Menu"),
            [KnownFolder.CommonStartMenu] = MachinePath.Combine(programData, "Microsoft", "Windows", "Start Menu"),
            [KnownFolder.Startup] = MachinePath.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs", "Startup"),
            [KnownFolder.CommonStartup] = MachinePath.Combine(programData, "Microsoft", "Windows", "Start Menu", "Programs", "StartUp"),
            [KnownFolder.RecycleBin] = MachinePath.Combine(MachinePath.GetParent(windows) ?? drive, "$Recycle.Bin"),
        };
    }

    private static Dictionary<KnownFolder, string> MacLayout(string home, string temp)
    {
        var library = MachinePath.Combine(home, "Library");
        var root = MachinePath.GetParent(MachinePath.GetParent(home) ?? "/") ?? "/";
        var systemLibrary = MachinePath.Combine(root, "Library");
        return new Dictionary<KnownFolder, string>
        {
            [KnownFolder.SystemDrive] = root,
            [KnownFolder.Users] = MachinePath.GetParent(home) ?? root,
            [KnownFolder.Home] = home,
            [KnownFolder.UserTemp] = temp,
            [KnownFolder.Desktop] = MachinePath.Combine(home, "Desktop"),
            [KnownFolder.Documents] = MachinePath.Combine(home, "Documents"),
            [KnownFolder.Downloads] = MachinePath.Combine(home, "Downloads"),
            [KnownFolder.Pictures] = MachinePath.Combine(home, "Pictures"),
            [KnownFolder.Music] = MachinePath.Combine(home, "Music"),
            [KnownFolder.Videos] = MachinePath.Combine(home, "Movies"),
            [KnownFolder.Library] = library,
            [KnownFolder.LibraryCaches] = MachinePath.Combine(library, "Caches"),
            [KnownFolder.LibraryLogs] = MachinePath.Combine(library, "Logs"),
            [KnownFolder.ApplicationSupport] = MachinePath.Combine(library, "Application Support"),
            [KnownFolder.Preferences] = MachinePath.Combine(library, "Preferences"),
            [KnownFolder.Containers] = MachinePath.Combine(library, "Containers"),
            [KnownFolder.LaunchAgents] = MachinePath.Combine(library, "LaunchAgents"),
            [KnownFolder.DiagnosticReports] = MachinePath.Combine(library, "Logs", "DiagnosticReports"),
            [KnownFolder.Trash] = MachinePath.Combine(home, ".Trash"),
            [KnownFolder.Applications] = MachinePath.Combine(root, "Applications"),
            [KnownFolder.UserApplications] = MachinePath.Combine(home, "Applications"),
            [KnownFolder.SystemLibrary] = systemLibrary,
            [KnownFolder.SystemCaches] = MachinePath.Combine(systemLibrary, "Caches"),
            [KnownFolder.SystemLogs] = MachinePath.Combine(systemLibrary, "Logs"),
            [KnownFolder.SystemLaunchAgents] = MachinePath.Combine(systemLibrary, "LaunchAgents"),
            [KnownFolder.SystemLaunchDaemons] = MachinePath.Combine(systemLibrary, "LaunchDaemons"),
        };
    }

    private static KnownPaths ForThisWindows()
    {
        static string Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

        var profile = Special(Environment.SpecialFolder.UserProfile);
        var windows = Special(Environment.SpecialFolder.Windows);
        var programData = Special(Environment.SpecialFolder.CommonApplicationData);
        var folders = WindowsLayout(profile, windows, programData);
        folders[KnownFolder.UserTemp] = MachinePath.Normalize(Path.GetTempPath());
        folders[KnownFolder.LocalAppData] = Special(Environment.SpecialFolder.LocalApplicationData);
        folders[KnownFolder.RoamingAppData] = Special(Environment.SpecialFolder.ApplicationData);
        folders[KnownFolder.Desktop] = Special(Environment.SpecialFolder.DesktopDirectory);
        folders[KnownFolder.Documents] = Special(Environment.SpecialFolder.MyDocuments);
        folders[KnownFolder.Pictures] = Special(Environment.SpecialFolder.MyPictures);
        folders[KnownFolder.Music] = Special(Environment.SpecialFolder.MyMusic);
        folders[KnownFolder.Videos] = Special(Environment.SpecialFolder.MyVideos);
        folders[KnownFolder.Downloads] = DownloadsFolder() ?? MachinePath.Combine(profile, "Downloads");
        folders[KnownFolder.System] = Special(Environment.SpecialFolder.System);
        folders[KnownFolder.ProgramFiles] = Special(Environment.SpecialFolder.ProgramFiles);
        folders[KnownFolder.ProgramFilesX86] = Special(Environment.SpecialFolder.ProgramFilesX86);
        folders[KnownFolder.Recent] = Special(Environment.SpecialFolder.Recent);
        folders[KnownFolder.StartMenu] = Special(Environment.SpecialFolder.StartMenu);
        folders[KnownFolder.CommonStartMenu] = Special(Environment.SpecialFolder.CommonStartMenu);
        folders[KnownFolder.Startup] = Special(Environment.SpecialFolder.Startup);
        folders[KnownFolder.CommonStartup] = Special(Environment.SpecialFolder.CommonStartup);
        folders[KnownFolder.SystemDrive] = MachinePath.Root(windows.Length > 0 ? windows : profile);
        folders[KnownFolder.RecycleBin] = MachinePath.Combine(folders[KnownFolder.SystemDrive], "$Recycle.Bin");
        var cleaned = folders.Where(pair => !string.IsNullOrWhiteSpace(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);
        return new KnownPaths(OsPlatform.Windows, cleaned, () => AppPaths.DataDirectory);
    }

    /// <summary>
    /// Linux, by the rules of the desktops (XDG): the names of macOS stand for the folder with the same job – LibraryCaches is ~/.cache, ApplicationSupport ~/.local/share, Preferences ~/.config,
    /// UserApplications ~/.local/opt.
    /// </summary>
    internal static Dictionary<KnownFolder, string> LinuxLayout(string home, Func<string, string?> variable)
    {
        string Place(string name, string usual) => variable(name) is { Length: > 0 } own && own.StartsWith('/') ? own : MachinePath.Combine(home, usual);
        var data = Place("XDG_DATA_HOME", ".local/share");
        return new Dictionary<KnownFolder, string>
        {
            [KnownFolder.SystemDrive] = "/",
            [KnownFolder.Users] = MachinePath.GetParent(home) ?? "/",
            [KnownFolder.Home] = home,
            [KnownFolder.UserTemp] = "/tmp",
            [KnownFolder.LibraryCaches] = Place("XDG_CACHE_HOME", ".cache"),
            [KnownFolder.ApplicationSupport] = data,
            [KnownFolder.Preferences] = Place("XDG_CONFIG_HOME", ".config"),
            [KnownFolder.Trash] = MachinePath.Combine(data, "Trash", "files"),
            [KnownFolder.UserApplications] = MachinePath.Combine(home, ".local", "opt"),
        };
    }

    private static KnownPaths ForThisLinux()
    {
        var folders = LinuxLayout(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable);
        foreach (var (folder, special) in new[]
                 {
                     (KnownFolder.Desktop, Environment.SpecialFolder.DesktopDirectory), (KnownFolder.Documents, Environment.SpecialFolder.MyDocuments), (KnownFolder.Pictures, Environment.SpecialFolder.MyPictures),
                     (KnownFolder.Music, Environment.SpecialFolder.MyMusic), (KnownFolder.Videos, Environment.SpecialFolder.MyVideos),
                 })
        {
            // .NET reads ~/.config/user-dirs.dirs ("Bilder", "Musik" …); a folder that is not set is the home folder
            if (Environment.GetFolderPath(special, Environment.SpecialFolderOption.DoNotVerify) is { Length: > 0 } place && place != folders[KnownFolder.Home])
            {
                folders[folder] = place;
            }
        }

        folders[KnownFolder.Downloads] = LinuxDownloads(folders[KnownFolder.Preferences], folders[KnownFolder.Home]) ?? MachinePath.Combine(folders[KnownFolder.Home], "Downloads");
        return new KnownPaths(OsPlatform.Linux, folders, () => AppPaths.DataDirectory);
    }

    private static string? LinuxDownloads(string config, string home)
    {
        try
        {
            var line = File.ReadLines(Path.Combine(config, "user-dirs.dirs")).FirstOrDefault(line => line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal));
            return line?.Split('=', 2)[1].Trim().Trim('"').Replace("$HOME", home, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static KnownPaths ForThisMac()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var temp = Environment.GetEnvironmentVariable("TMPDIR") is { Length: > 0 } tmp ? tmp : Path.GetTempPath();
        return new KnownPaths(OsPlatform.MacOS, MacLayout(home, temp), () => AppPaths.DataDirectory);
    }

    /// <summary>The real Downloads folder (it can be moved): SHGetKnownFolderPath(FOLDERID_Downloads).</summary>
    private static string? DownloadsFolder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        try
        {
            if (SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out var pointer) != 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

#pragma warning disable SYSLIB1054 // one call at start-up: the classic marshaller is fine
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
#pragma warning restore SYSLIB1054
}
