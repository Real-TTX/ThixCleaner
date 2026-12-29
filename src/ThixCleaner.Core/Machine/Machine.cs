using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>The system of the machine ThixCleaner works on (the demo and a test may simulate the other one).</summary>
public enum OsPlatform
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>
/// Everything that makes up a machine for <see cref="Machine"/>: its system, files, registry, processes, programs, folders, rights and name.
/// <see cref="ThisComputer"/> is the real one, <see cref="InMemory"/> an empty one for tests, <see cref="DemoMachine"/> builds the demo.
/// </summary>
public sealed record MachineContext
{
    public required OsPlatform Platform { get; init; }

    public required IFileSystem Files { get; init; }

    public required IRegistry Registry { get; init; }

    public required IProcessList Processes { get; init; }

    public required ICommandRunner Commands { get; init; }

    public required KnownPaths Paths { get; init; }

    /// <summary>Whether the process runs with administrator rights on this machine.</summary>
    public Func<bool> IsElevated { get; init; } = () => false;

    /// <summary>macOS: the user id this process runs as (the owner of what it makes); null on Windows or when owners are not played.</summary>
    public Func<int?> UserId { get; init; } = () => null;

    /// <summary>The name of the computer (null: the name of this computer, <see cref="AppInfo.MachineName"/>).</summary>
    public string? ComputerName { get; init; }

    /// <summary>The demo computer (THIXCLEANER_DEMO=1, the snapshots).</summary>
    public bool IsDemo { get; init; }

    /// <summary>The real computer.</summary>
    public bool IsThisComputer { get; init; }

    /// <summary>This computer: its files, registry (Windows), processes, programs and folders.</summary>
    public static MachineContext ThisComputer()
    {
        var platform = OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OperatingSystem.IsLinux() ? OsPlatform.Linux : OsPlatform.Windows;
        return new MachineContext
        {
            Platform = platform,
            Files = new PhysicalFileSystem(),
            Registry = OperatingSystem.IsWindows() ? new WindowsRegistry() : new MemoryRegistry(),
            Processes = new SystemProcessList(),
            Commands = new ProcessCommandRunner(),
            Paths = KnownPaths.ForThisComputer(),
            IsElevated = ElevationCheck.IsProcessElevated,
            UserId = ElevationCheck.CurrentUserId,
            IsThisComputer = true,
        };
    }

    /// <summary>
    /// An empty machine in memory (tests): the folders of the demo layout (C:\Users\Anna or /Users/anna, the backups below its ThixCleaner folder)
    /// but no file, value, process or program.
    /// </summary>
    public static MachineContext InMemory(OsPlatform? platform = null)
    {
        var system = platform ?? (OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows);
        var files = new MemoryFileSystem();
        var registry = new MemoryRegistry();
        return new MachineContext
        {
            Platform = system,
            Files = files,
            Registry = registry,
            Processes = new MemoryProcessList(),
            Commands = new ScriptedCommandRunner(),
            Paths = KnownPaths.ForDemo(system),
            IsElevated = () => files.IsElevated,
            UserId = () => files.UserId,
        };
    }
}

/// <summary>
/// The machine ThixCleaner works on – the business layer's only way to files, registry, processes and programs (docs/DESIGN.md › Machine
/// abstraction). This computer by default; <see cref="UseDemo"/> the demo computer (THIXCLEANER_DEMO=1, the snapshots), <see cref="Use"/> a test's
/// machine. Never called from the UI to change something: the business layer does that.
/// </summary>
public static class Machine
{
    /// <summary>"1" runs the app on the demo computer of this system; "windows" / "mac" on that one.</summary>
    public const string DemoVariable = "THIXCLEANER_DEMO";

    private static MachineContext? _current;

    /// <summary>Raised after the machine was switched (any thread).</summary>
    public static event EventHandler? Changed;

    public static MachineContext Current => _current ??= MachineContext.ThisComputer();

    public static IFileSystem Files => Current.Files;

    public static IRegistry Registry => Current.Registry;

    public static IProcessList Processes => Current.Processes;

    public static ICommandRunner Commands => Current.Commands;

    public static KnownPaths Paths => Current.Paths;

    public static OsPlatform Platform => Current.Platform;

    public static bool IsWindows => Platform == OsPlatform.Windows;

    public static bool IsMacOS => Platform == OsPlatform.MacOS;

    /// <summary>Linux: cleaning, the disk and duplicates; what belongs to the registry, launchd or an app store is not there.</summary>
    public static bool IsLinux => Platform == OsPlatform.Linux;

    /// <summary>The process has administrator rights on this machine.</summary>
    public static bool IsElevated => Current.IsElevated();

    /// <summary>macOS: the user id of this process (null on Windows or when owners are not played).</summary>
    public static int? UserId => Current.UserId();

    /// <summary>The name of the computer (the title bar, the history).</summary>
    public static string ComputerName => Current.ComputerName ?? AppInfo.MachineName;

    public static bool IsDemo => Current.IsDemo;

    public static bool IsThisComputer => Current.IsThisComputer;

    /// <summary>The backups of the runs on this machine.</summary>
    public static string BackupFolder => Paths.BackupFolder;

    /// <summary>Works on this computer.</summary>
    public static void UseThisComputer() => Use(MachineContext.ThisComputer());

    /// <summary>Works on the demo computer (default: one of the system ThixCleaner runs on).</summary>
    public static void UseDemo(OsPlatform? platform = null) =>
        Use(DemoMachine.Build(platform ?? (OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows)));

    /// <summary>Works on the given machine (tests).</summary>
    public static void Use(MachineContext machine)
    {
        _current = machine;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The platform of the demo THIXCLEANER_DEMO asks for (null: no demo).</summary>
    public static OsPlatform? DemoRequested(string? value = null)
    {
        value ??= Environment.GetEnvironmentVariable(DemoVariable);
        return value?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" => OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows,
            "windows" or "win" => OsPlatform.Windows,
            "mac" or "macos" => OsPlatform.MacOS,
            _ => null,
        };
    }
}

/// <summary>Whether this process runs with administrator rights (Windows: the Administrators role of an elevated token; macOS: root).</summary>
internal static class ElevationCheck
{
    public static bool IsProcessElevated()
    {
        if (OperatingSystem.IsWindows())
        {
            return IsWindowsAdministrator();
        }

        try
        {
            return geteuid() == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>The user id of this process on macOS (the owner of the backups; null on Windows).</summary>
    public static int? CurrentUserId()
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return (int)getuid();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

#pragma warning disable SYSLIB1054 // single calls without marshalling
    [DllImport("libc")]
    private static extern uint geteuid();

    [DllImport("libc")]
    private static extern uint getuid();
#pragma warning restore SYSLIB1054
}
