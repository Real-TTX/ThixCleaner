using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;
using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The history of the demo ("Verlauf" has content): real runs through <see cref="BackupService"/> on the demo computer at earlier moments of the
/// last ten days – each removes files it seeds itself first (the rest of the demo stays as it is) into a real backup in memory, so "Rückgängig
/// machen" works. A clean of this morning (in the backup until next week), a registry fix (Windows) or app leftovers (macOS), duplicates of which one
/// was put back, a startup entry, a browser clean with BackupMode "Important", an older clean whose backup expired, and one run of the other
/// device from the cloud.
/// </summary>
public static partial class DemoMachine
{
    /// <summary>The run of the other device (from the cloud: only its summary).</summary>
    public static readonly Guid RemoteRunId = new("8d4c2b1a-6e5f-4a3b-9c2d-1e0f7a6b5c4d");

    /// <summary>Creates the history once (nothing when there are runs already); only on the demo computer.</summary>
    internal static void CreateHistory()
    {
        if (!Machine.IsDemo || Machine.Files is not MemoryFileSystem files || CleanerStore.Load<CleanRun>().Count > 0)
        {
            return;
        }

        var history = new DemoHistory(AppClock.UtcNow, files);
        var previous = AppClock.Pinned;
        try
        {
            ExpiredClean(history);
            BrowserClean(history);
            StartupChange(history);
            var duplicates = Duplicates(history);
            if (history.IsWindows)
            {
                RegistryFix(history);
            }
            else
            {
                Leftovers(history);
            }

            MorningClean(history);
            history.At(1, 10, 15);
            RevertService.RevertItems(duplicates.Id, [duplicates.FirstItem]);
            RemoteRun(history);
            SeedHistory(history);
        }
        finally
        {
            AppClock.Pin(previous);
        }
    }

    /// <summary>The history of a feature (more runs, made like the ones here).</summary>
    static partial void SeedHistory(DemoHistory history);

    /// <summary>21 days … 9 days ago: a clean from the tray whose backup expired (7 days).</summary>
    private static void ExpiredClean(DemoHistory history)
    {
        history.At(9, 20, 10);
        var temp = history.Path(KnownFolder.UserTemp);
        var folder = MachinePath.Combine(temp, history.IsWindows ? "{3B8E2F71-0C4A-4D9E-A5B6-7C1D2E3F4A5B}" : "com.apple.Photos.export");
        history.Junk(folder, 90, 1100 * MB, "part{0}.tmp", 3);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean, RunTrigger.Tray) { ProfileName = ProfileService.DefaultName });
        session.RemoveFolder(folder, temp, ItemOptions.For(history.IsWindows ? "win.system.temp" : "mac.system.caches", recreatable: true));
        history.At(9, 20, 12);
        session.Complete();
    }

    /// <summary>6 days ago: a scheduled clean of the profile "Nur Browser" with BackupMode "Important" (caches went without a backup).</summary>
    private static void BrowserClean(DemoHistory history)
    {
        history.At(6, 7, 0);
        var cache = history.IsWindows
            ? history.Path(KnownFolder.LocalAppData, @"Google\Chrome\User Data\Default\Cache\Cache_Data")
            : history.Path(KnownFolder.LibraryCaches, "Google/Chrome/Default/Cache/Cache_Data");
        var files = Enumerable.Range(1, 3).Select(index => MachinePath.Combine(cache, $"f_9{index:00000}")).ToList();
        foreach (var file in files)
        {
            history.Files.AddFile(file, 140 * MB, AppClock.UtcNow.AddDays(-4));
        }

        // the mode of that morning (straight in the store: no policy, no event – it is the past)
        var mode = SettingsStore.Read().BackupMode;
        SettingsStore.Update(current => current with { BackupMode = BackupMode.Important });
        try
        {
            var session = BackupService.BeginRun(new RunStart(RunKind.Clean, RunTrigger.Schedule) { ProfileName = "Nur Browser" });
            foreach (var file in files)
            {
                session.RemoveFile(file, cache, ItemOptions.For("browser.chrome.cache", recreatable: true));
            }

            var cookies = history.IsWindows
                ? history.Path(KnownFolder.LocalAppData, @"Google\Chrome\User Data\Default\Network\Cookies")
                : history.Path(KnownFolder.ApplicationSupport, "Google/Chrome/Default/Cookies");
            var item = session.BackUpBeforeChange(cookies, MachinePath.GetParent(MachinePath.GetParent(cookies)!)!, ItemOptions.For("browser.chrome.cookies"));
            session.Update(item with { FileCount = 64, Message = "64 Cookies entfernt (6 Domains behalten). Die Datenbank ist in der Sicherung." });
            history.At(6, 7, 1);
            session.Complete();
        }
        finally
        {
            SettingsStore.Update(current => current with { BackupMode = mode });
        }
    }

    /// <summary>4 days ago: a startup entry disabled (Windows: StartupApproved like Task Manager; macOS: the LaunchAgent into the backup).</summary>
    private static void StartupChange(DemoHistory history)
    {
        history.At(4, 8, 30);
        var session = BackupService.BeginRun(new RunStart(RunKind.Startup));
        if (history.IsWindows)
        {
            var disabled = new byte[12];
            disabled[0] = 3;
            BitConverter.GetBytes(AppClock.UtcNow.ToFileTime()).CopyTo(disabled, 4);
            session.SetRegistryValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", RegistryValue.Binary("Spotify", disabled),
                new ItemOptions { CleanerId = "startup", Kind = RunItemKind.StartupEntry, Message = "„Spotify“ startet nicht mehr bei der Anmeldung." });
        }
        else
        {
            var agents = history.Path(KnownFolder.LaunchAgents);
            var plist = MachinePath.Combine(agents, "com.adobe.ccxprocess.plist");
            history.Files.AddText(plist, LaunchAgentPlist("com.adobe.ccxprocess", "/Applications/Utilities/Adobe Creative Cloud Experience/CCXProcess/CCXProcess.app"),
                AppClock.UtcNow.AddDays(-200));
            session.RemoveFile(plist, agents, new ItemOptions { CleanerId = "startup", Kind = RunItemKind.StartupEntry, Message = "Deaktiviert (in der Sicherung)." });
        }

        session.Complete();
    }

    /// <summary>3 days ago: three duplicates removed (one of them is put back later).</summary>
    private static (Guid Id, Guid FirstItem) Duplicates(DemoHistory history)
    {
        history.At(3, 11, 20);
        var pictures = history.Path(KnownFolder.Pictures);
        var folder = MachinePath.Combine(pictures, "Import");
        var extension = history.IsWindows ? "jpg" : "HEIC";
        var files = Enumerable.Range(1990, 3).Select(number => MachinePath.Combine(folder, $"IMG_{number}.{extension}")).ToList();
        foreach (var file in files)
        {
            history.Files.AddFile(file, 4100 * KB, AppClock.UtcNow.AddDays(-100), contentSeed: MachinePath.GetFileName(file));
        }

        history.Files.AddFile(MachinePath.Combine(pictures, "Spanien 2024", $"IMG_1990.{extension}"), 4100 * KB, AppClock.UtcNow.AddDays(-400), contentSeed: $"IMG_1990.{extension}");
        var session = BackupService.BeginRun(new RunStart(RunKind.Duplicates));
        var first = files.Select(file => session.RemoveFile(file, pictures, new ItemOptions { CleanerId = "duplicates" })).ToList()[0];
        session.Complete();
        return (session.RunId, first.Id);
    }

    /// <summary>2 days ago (Windows): registry issues fixed – values and a key, written back as registry.reg.</summary>
    private static void RegistryFix(DemoHistory history)
    {
        history.At(2, 17, 45);
        var registry = (MemoryRegistry)Machine.Registry;
        const string muiCache = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        string[] missing = [@"C:\Program Files\OldGame\Game.exe", @"C:\Users\Anna\Downloads\Setup_Druckertreiber.exe", @"C:\Program Files (x86)\Toolbar\toolbar.exe"];
        foreach (var program in missing)
        {
            registry.Seed(muiCache, RegistryValue.String(program + ".FriendlyAppName", MachinePath.GetNameWithoutExtension(program)));
        }

        const string appPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\OldGame.exe";
        registry.Seed(appPath, RegistryValue.String("", @"C:\Program Files\OldGame\Game.exe"));
        registry.Seed(appPath, RegistryValue.String("Path", @"C:\Program Files\OldGame"));
        registry.Seed(@"HKCU\Software\Classes\.oldsave", RegistryValue.String("", "OldGame.Save"));
        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        foreach (var program in missing)
        {
            session.RemoveRegistryValue(muiCache, program + ".FriendlyAppName", new ItemOptions { CleanerId = "registry.muicache", Message = "Programm nicht mehr vorhanden." });
        }

        session.RemoveRegistryKey(@"HKCU\Software\Classes\.oldsave", new ItemOptions { CleanerId = "registry.extensions", Message = "Dateityp ohne Programm." });
        registry.IsElevated = true;
        try
        {
            session.RemoveRegistryKey(appPath, new ItemOptions { CleanerId = "registry.apppaths", Message = "Der Programmpfad zeigt ins Leere." });
        }
        finally
        {
            registry.IsElevated = false;
        }

        session.Complete();
    }

    /// <summary>2 days ago (macOS): the leftovers of an app that is gone.</summary>
    private static void Leftovers(DemoHistory history)
    {
        history.At(2, 17, 45);
        var support = history.Path(KnownFolder.ApplicationSupport);
        var preferences = history.Path(KnownFolder.Preferences);
        var folder = MachinePath.Combine(support, "com.oldgame.Game");
        history.Junk(folder, 40, 820 * MB, "save{0}.dat", 300);
        var plist = MachinePath.Combine(preferences, "com.oldgame.Game.plist");
        history.Files.AddText(plist, "<plist/>", AppClock.UtcNow.AddDays(-300));
        var session = BackupService.BeginRun(new RunStart(RunKind.Leftovers));
        session.RemoveFolder(folder, support, new ItemOptions { CleanerId = "leftovers" });
        session.RemoveFile(plist, preferences, new ItemOptions { CleanerId = "leftovers" });
        session.Complete();
    }

    /// <summary>This morning: the scheduled clean of "Standard" (one file was in use, the browser ran).</summary>
    private static void MorningClean(DemoHistory history)
    {
        history.At(0, 9, 0);
        var temp = history.Path(KnownFolder.UserTemp);
        var tempFolder = MachinePath.Combine(temp, history.IsWindows ? "{6F2A9C1B-3D4E-4F50-8A61-B72C83D94E05}" : "TemporaryItems");
        history.Junk(tempFolder, 140, 380 * MB, "~DF{0}.TMP", 2);
        var setup = MachinePath.Combine(temp, history.IsWindows ? "vs_setup_bootstrapper_202610201133" : "com.microsoft.VSCode.ShipIt.old");
        history.Junk(setup, 24, 90 * MB, "file{0}.dat", 30);
        var locked = MachinePath.Combine(temp, history.IsWindows ? "~DF0F31A2.TMP" : "tmp.locked");
        history.Files.AddFile(locked, 3 * MB, AppClock.UtcNow.AddDays(-5));
        history.Files.SetInUse(locked);
        var cacheRoot = history.IsWindows
            ? history.Path(KnownFolder.LocalAppData, @"Microsoft\Edge\User Data\Default\Service Worker\CacheStorage")
            : history.Path(KnownFolder.LibraryCaches, "com.spotify.client");
        var cache = MachinePath.Combine(cacheRoot, history.IsWindows ? "a41f6c2e9b7d3058" : "Browser");
        history.Junk(cache, 60, 210 * MB, "{0}_0", 1);
        var trash = history.IsWindows
            ? MachinePath.Combine(history.Path(KnownFolder.RecycleBin), WindowsUserSid)
            : history.Path(KnownFolder.Trash);
        var deleted = MachinePath.Combine(trash, history.IsWindows ? "$RZ81KQ4.mp4" : "Bildschirmaufnahme 2026-11-12.mov");
        history.Files.AddFile(deleted, 540 * MB, AppClock.UtcNow.AddDays(-10));
        // where the file was before it went into the recycle bin / Trash (as CleanService records it): the history shows that name
        var original = history.IsWindows
            ? history.Path(KnownFolder.Videos, "Bildschirmaufnahme 2026-11-12.mp4")
            : history.Path(KnownFolder.Desktop, "Bildschirmaufnahme 2026-11-12.mov");
        string RecycleData(bool companion) =>
            System.Text.Json.JsonSerializer.Serialize(new RecycleBinItemData { OriginalPath = original, IsCompanion = companion }, CleanerStore.Json);

        var session = BackupService.BeginRun(new RunStart(RunKind.Clean, RunTrigger.Schedule) { ProfileName = ProfileService.DefaultName });
        var tempCleaner = history.IsWindows ? "win.system.temp" : "mac.system.caches";
        session.RemoveFolder(tempFolder, temp, ItemOptions.For(tempCleaner, recreatable: true));
        session.RemoveFolder(setup, temp, ItemOptions.For(tempCleaner, recreatable: true));
        session.RemoveFile(locked, temp, ItemOptions.For(tempCleaner, recreatable: true));
        session.RemoveFolder(cache, cacheRoot, ItemOptions.For(history.IsWindows ? "browser.edge.cache" : "mac.system.caches", recreatable: true));
        session.RemoveFile(deleted, trash, ItemOptions.For(history.IsWindows ? "win.system.recyclebin" : "mac.system.trash") with { Data = RecycleData(companion: false) });
        if (history.IsWindows)
        {
            var info = MachinePath.Combine(trash, "$IZ81KQ4.mp4");
            history.Files.AddFile(info, 0, AppClock.UtcNow.AddDays(-10), RecycleBinInfo(original, 540 * MB, AppClock.UtcNow.AddDays(-10)));
            session.RemoveFile(info, trash, ItemOptions.For("win.system.recyclebin") with { Data = RecycleData(companion: true), Kind = RunItemKind.File });
            session.Skip("Microsoft Edge – Cookies", "Microsoft Edge lief – die Cookies wurden übersprungen.", ItemOptions.For("browser.edge.cookies"));
        }

        history.At(0, 9, 2);
        session.Complete();
    }

    /// <summary>Yesterday evening, on the other device: only its summary came through the cloud.</summary>
    private static void RemoteRun(DemoHistory history)
    {
        history.At(1, 19, 2);
        var now = AppClock.Stamp();
        var run = new CleanRun
        {
            Id = RemoteRunId,
            Kind = RunKind.Clean,
            ProfileName = ProfileService.DefaultName,
            Trigger = RunTrigger.Manual,
            StartedAt = now,
            FinishedAt = now.AddMinutes(1),
            DeviceName = history.IsWindows ? MacComputerName : WindowsComputerName,
            ItemCount = 214,
            RemovedBytes = 2_576_980_378,
            BackedUpBytes = 2_576_980_378,
            BackupExpiresAt = now.AddDays(7),
            BackupState = BackupState.Backed,
            Outcome = RunOutcome.Completed,
            Summary = "2,40 GB bereinigt · 214 Elemente",
            IsRemote = true,
            CreateDate = now,
            UpdateDate = now,
        };
        CleanerStore.Save(run, SyncState.Synced);
    }
}

/// <summary>What the history of the demo works with: the moment (<see cref="At"/> pins the clock), the folders, the files in memory.</summary>
public sealed class DemoHistory
{
    internal DemoHistory(DateTimeOffset now, MemoryFileSystem files)
    {
        Now = now;
        Files = files;
    }

    /// <summary>"Now" of the demo (the history lies before it).</summary>
    public DateTimeOffset Now { get; }

    public MemoryFileSystem Files { get; }

    public bool IsWindows => Machine.IsWindows;

    public Random Random { get; } = new(1130);

    /// <summary>Pins the clock to <paramref name="daysAgo"/> days before today at hh:mm (local time).</summary>
    public void At(int daysAgo, int hour, int minute)
    {
        var day = Now.ToLocalTime().Date.AddDays(-daysAgo).AddHours(hour).AddMinutes(minute);
        AppClock.Pin(new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day)));
    }

    public string Path(KnownFolder folder, string relative = "") =>
        Machine.Paths.Resolve(folder, relative) ?? throw new InvalidOperationException($"The demo has no {folder}.");

    /// <summary><paramref name="count"/> files of <paramref name="bytes"/> together in the folder, <paramref name="ageDays"/> old ({0}: the number).</summary>
    public void Junk(string folder, int count, long bytes, string namePattern, double ageDays)
    {
        for (var index = 1; index <= count; index++)
        {
            var name = namePattern.Replace("{0}", index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Files.AddFile(MachinePath.Combine(folder, name), Math.Max(1, bytes / count), AppClock.UtcNow.AddDays(-ageDays));
        }
    }
}
