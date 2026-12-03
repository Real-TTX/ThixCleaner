using System.Text;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The demo computer (THIXCLEANER_DEMO=1, the snapshots, the self test, tests that want a full machine): Windows "ANNA-PC" (C:\Users\Anna) or
/// Anna's MacBook (/Users/anna) in memory – temporary files, browser caches with real cookie and history databases of Edge, Chrome and Firefox,
/// crash dumps, logs, a full recycle bin / Trash, registry issues, startup entries with StartupApproved, installed programs, big folders and a
/// few duplicates (DemoMachine.Windows.cs, DemoMachine.Mac.cs). Every time is relative to <see cref="AppClock"/> (the snapshots pin it).
///
/// Extension points (docs/DESIGN.md: one seed file per area): a feature adds what its page needs in a file of its own by implementing one of the
/// partial methods below (e.g. DemoMachine.Registry.cs: <c>static partial void SeedRegistry(DemoBuilder demo) { … }</c>), and runs for the
/// history through <see cref="SeedHistory"/>.
/// </summary>
public static partial class DemoMachine
{
    public const string WindowsComputerName = "ANNA-PC";

    public const string MacComputerName = "Annas MacBook Pro";

    /// <summary>The demo computer of a system, with every seed.</summary>
    public static MachineContext Build(OsPlatform platform)
    {
        var demo = new DemoBuilder(platform, AppClock.UtcNow);
        if (platform == OsPlatform.Windows)
        {
            SeedWindows(demo);
        }
        else
        {
            SeedMac(demo);
        }

        SeedClean(demo);
        SeedRegistry(demo);
        SeedLeftovers(demo);
        SeedStartup(demo);
        SeedPrograms(demo);
        SeedUpdates(demo);
        SeedDisk(demo);
        SeedDuplicates(demo);
        SeedTweaks(demo);
        return demo.ToContext(platform == OsPlatform.Windows ? WindowsComputerName : MacComputerName);
    }

    /// <summary>"Tweaks": the version of the system, the values of some tweaks (applied, in part, managed), the <c>defaults</c> of the Mac.</summary>
    static partial void SeedTweaks(DemoBuilder demo);

    /// <summary>"Reinigung": more temporary files, caches, browser data, application and developer caches.</summary>
    static partial void SeedClean(DemoBuilder demo);

    /// <summary>"Registry" (Windows): more registry issues.</summary>
    static partial void SeedRegistry(DemoBuilder demo);

    /// <summary>"App-Reste" (macOS): more leftovers of removed apps.</summary>
    static partial void SeedLeftovers(DemoBuilder demo);

    /// <summary>"Autostart": more startup entries (Run, startup folders, LaunchAgents, login items via scripted osascript).</summary>
    static partial void SeedStartup(DemoBuilder demo);

    /// <summary>"Programme": more installed programs (uninstall entries, app bundles).</summary>
    static partial void SeedPrograms(DemoBuilder demo);

    /// <summary>"Software-Updates": the scripted answers of winget / brew / mas.</summary>
    static partial void SeedUpdates(DemoBuilder demo);

    /// <summary>"Speicher": more big folders and files.</summary>
    static partial void SeedDisk(DemoBuilder demo);

    /// <summary>"Duplikate": more duplicate files.</summary>
    static partial void SeedDuplicates(DemoBuilder demo);

    /// <summary>What the drive of the backups keeps free in <see cref="NearlyFullBackupDrive"/>: 1,20 GB – 1 GB must stay free, so 200 MB fit.</summary>
    public const long NearlyFullFreeBytes = 1229L * 1024 * 1024;

    /// <summary>
    /// For one picture (the free-space shortfall of a backup, docs/DESIGN.md › Retention): the drive of the backup folder of the demo computer is nearly
    /// full (<see cref="NearlyFullFreeBytes"/>) until the returned scope is disposed – then it is as before. Nothing on another machine.
    /// </summary>
    public static IDisposable NearlyFullBackupDrive()
    {
        if (!Machine.IsDemo || Machine.Files is not MemoryFileSystem files || files.DriveOf(Machine.BackupFolder) is not { } drive)
        {
            return new DriveScope(null, null);
        }

        files.AddDrive(drive with { FreeBytes = Math.Min(drive.FreeBytes, NearlyFullFreeBytes) });
        return new DriveScope(files, drive);
    }

    /// <summary>The drive as it was, given back once.</summary>
    private sealed class DriveScope(MemoryFileSystem? files, DriveSpace? before) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (files is not null && before is not null && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                files.AddDrive(before);
            }
        }
    }

    /// <summary>The structure of a Windows recycle bin entry ($I file, version 2): size, deletion time, original path.</summary>
    public static byte[] RecycleBinInfo(string originalPath, long size, DateTimeOffset deleted)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        writer.Write(2L);
        writer.Write(size);
        writer.Write(deleted.ToFileTime());
        writer.Write(originalPath.Length + 1);
        writer.Write(Encoding.Unicode.GetBytes(originalPath + "\0"));
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>An Info.plist of an app bundle (XML).</summary>
    public static string InfoPlist(string bundleId, string name, string version, string executable) => Plist(
        ("CFBundleIdentifier", bundleId), ("CFBundleName", name), ("CFBundleDisplayName", name), ("CFBundleShortVersionString", version),
        ("CFBundleVersion", version), ("CFBundleExecutable", executable), ("CFBundlePackageType", "APPL"));

    /// <summary>A LaunchAgent plist (XML) that starts a program at log-in.</summary>
    public static string LaunchAgentPlist(string label, string program) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
        	<key>Label</key>
        	<string>{label}</string>
        	<key>ProgramArguments</key>
        	<array>
        		<string>{program}</string>
        	</array>
        	<key>RunAtLoad</key>
        	<true/>
        </dict>
        </plist>
        """;

    private static string Plist(params (string Key, string Value)[] entries)
    {
        var text = new StringBuilder("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>

            """);
        foreach (var (key, value) in entries)
        {
            text.Append("\t<key>").Append(key).Append("</key>\n\t<string>").Append(value).Append("</string>\n");
        }

        return text.Append("</dict>\n</plist>\n").ToString();
    }
}

/// <summary>
/// What the seeds of <see cref="DemoMachine"/> fill: the machine in memory (files, registry, processes, programs) and helpers that keep a seed
/// short – sizes (<see cref="MB"/>, <see cref="GB"/>), ages in days, many files at once (<see cref="Junk"/>), the same content for duplicates
/// (<c>sameAs</c>). Random numbers come from a fixed seed: the demo is the same every time.
/// </summary>
public sealed class DemoBuilder
{
    public const long KB = 1024;
    public const long MB = 1024 * KB;
    public const long GB = 1024 * MB;

    private readonly MemoryFileSystem _files = new();
    private readonly MemoryRegistry _registry = new();
    private readonly MemoryProcessList _processes = new();
    private readonly ScriptedCommandRunner _commands = new();

    internal DemoBuilder(OsPlatform platform, DateTimeOffset now)
    {
        Platform = platform;
        Now = now;
        Paths = KnownPaths.ForDemo(platform);
        _files.Clock = () => AppClock.UtcNow;
    }

    public OsPlatform Platform { get; }

    public bool IsWindows => Platform == OsPlatform.Windows;

    /// <summary>"Now" of the demo (the clock when it was built).</summary>
    public DateTimeOffset Now { get; }

    public KnownPaths Paths { get; }

    public MemoryFileSystem Files => _files;

    public MemoryRegistry Registry => _registry;

    public MemoryProcessList Processes => _processes;

    public ScriptedCommandRunner Commands => _commands;

    /// <summary>Random numbers of a fixed seed (the same demo every time).</summary>
    public Random Random { get; } = new(20261130);

    /// <summary>A known folder of the demo with a path below it ('/' or '\').</summary>
    public string Path(KnownFolder folder, string relative = "") =>
        Paths.Resolve(folder, relative) ?? throw new InvalidOperationException($"The demo {Platform} has no {folder}.");

    /// <summary>The moment <paramref name="days"/> days before now.</summary>
    public DateTimeOffset Ago(double days) => Now - TimeSpan.FromDays(days);

    /// <summary>A file of a size, <paramref name="ageDays"/> old; files with the same <paramref name="sameAs"/> have the same content (duplicates).</summary>
    public void File(string path, long bytes, double ageDays = 3, string? sameAs = null, FileAttributes attributes = FileAttributes.Normal) =>
        _files.AddFile(path, bytes, Ago(ageDays), contentSeed: sameAs, attributes: attributes);

    public void Text(string path, string text, double ageDays = 3) => _files.AddFile(path, 0, Ago(ageDays), Encoding.UTF8.GetBytes(text));

    public void Bytes(string path, byte[] bytes, double ageDays = 3) => _files.AddFile(path, 0, Ago(ageDays), bytes);

    public void Folder(string path, double ageDays = 30) => _files.AddFolder(path, Ago(ageDays));

    /// <summary>A junction / symbolic link (never entered by ThixCleaner).</summary>
    public void Link(string path, string target, bool toFolder = true) => _files.AddLink(path, target, toFolder);

    /// <summary>Only an administrator can read or change it.</summary>
    public void NeedsAdmin(string path) => _files.NeedsAdmin(path);

    /// <summary>A program holds the file open.</summary>
    public void InUse(string path) => _files.SetInUse(path);

    /// <summary>
    /// <paramref name="count"/> files in <paramref name="folder"/> with <paramref name="totalBytes"/> together and ages between the two values. The name
    /// pattern takes {0} (the number), {x} / {X} (8 hex digits) and {guid}.
    /// </summary>
    public void Junk(string folder, int count, long totalBytes, string namePattern, double minAgeDays, double maxAgeDays)
    {
        var weights = Enumerable.Range(0, count).Select(_ => 0.2 + Random.NextDouble()).ToList();
        var sum = weights.Sum();
        for (var index = 0; index < count; index++)
        {
            var name = namePattern
                .Replace("{0}", (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{x}", Hex(8).ToLowerInvariant())
                .Replace("{X}", Hex(8))
                .Replace("{guid}", "{" + new Guid(Enumerable.Range(0, 16).Select(_ => (byte)Random.Next(256)).ToArray()).ToString("D").ToUpperInvariant() + "}");
            var bytes = Math.Max(1, (long)(totalBytes * weights[index] / sum));
            var age = minAgeDays + Random.NextDouble() * (maxAgeDays - minAgeDays);
            File(MachinePath.Combine(folder, name), bytes, age);
        }
    }

    /// <summary>A registry value (and its key).</summary>
    public void Value(string key, RegistryValue value) => _registry.Seed(key, value);

    public void StringValue(string key, string name, string text) => _registry.Seed(key, RegistryValue.String(name, text));

    public void DWordValue(string key, string name, int number) => _registry.Seed(key, RegistryValue.DWord(name, number));

    public void Key(string key) => _registry.SeedKey(key);

    public void Running(params string[] processes) => _processes.Start(processes);

    /// <summary>What a program answers (arguments: how its arguments start).</summary>
    public void Answer(string program, string arguments, string output, int exitCode = 0) => _commands.Answer(program, arguments, output, exitCode);

    /// <summary>8 random hex digits.</summary>
    public string Hex(int digits) => string.Concat(Enumerable.Range(0, digits).Select(_ => "0123456789ABCDEF"[Random.Next(16)]));

    internal MachineContext ToContext(string computerName)
    {
        var files = _files;
        var registry = _registry;
        // the demo's elevation: the helper runs in this process with the rights of an administrator (nobody is asked)
        _commands.Elevated = (_, arguments) =>
        {
            files.IsElevated = true;
            registry.IsElevated = true;
            try
            {
                var code = arguments.Count >= 3 ? ElevationService.ExecuteJobFile(arguments[1], arguments[2]) : 2;
                return new ProcessResult(code, "", "");
            }
            finally
            {
                files.IsElevated = false;
                registry.IsElevated = false;
            }
        };
        return new MachineContext
        {
            Platform = Platform,
            Files = files,
            Registry = registry,
            Processes = _processes,
            Commands = _commands,
            Paths = Paths,
            IsElevated = () => files.IsElevated,
            UserId = () => files.UserId,
            ComputerName = computerName,
            IsDemo = true,
        };
    }
}
