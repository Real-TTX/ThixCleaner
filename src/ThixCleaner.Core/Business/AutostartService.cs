using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// Start at sign-in for the current user. The entry itself is the truth; the settings page shows what it finds.
///   Windows: a value in HKCU\...\Run (the setup writes the same value, uninstalling removes it); switched off in Task Manager or on the page
///            "Autostart" (StartupApproved\Run) it counts as off, and switching it on clears that again.
///   macOS:   a LaunchAgent ~/Library/LaunchAgents/info.schmoldt.thixcleaner.plist (RunAtLoad) that starts the bundle only while it is still
///            there and removes itself when the app went to the Trash; written only for an installed bundle and repaired at the start when the
///            app was moved.
/// </summary>
public static class AutostartService
{
    public const string StartupArgument = "--autostart";

    /// <summary>The name of the Run value (Windows) – the page "Autostart" shows it read only.</summary>
    public const string ValueName = "ThixCleaner";

    /// <summary>The label of the LaunchAgent (macOS) – the page "Autostart" shows it read only.</summary>
    public const string LaunchAgentLabel = "info.schmoldt.thixcleaner";

    /// <summary>The program starts only while it is there; a LaunchAgent whose app is gone removes itself (no failing start at every sign-in).</summary>
    internal const string StartOrRemoveLine = "if [ -x \"$1\" ]; then exec \"$1\" \"$2\"; fi; rm -f \"$3\"";

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static string? _launchAgentFolderForTests;

    /// <summary>Not null: the entry lives only in memory (snapshots) and the system is never asked or changed.</summary>
    private static bool? _inMemoryEntry;

    /// <summary>The LaunchAgent file (macOS).</summary>
    public static string LaunchAgentFile => Path.Combine(
        _launchAgentFolderForTests ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents"),
        LaunchAgentLabel + ".plist");

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    public static bool IsEnabled()
    {
        if (_inMemoryEntry is { } entry)
        {
            return entry;
        }

        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string command && command.Length > 0 && !IsSwitchedOffInWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return File.Exists(LinuxApp.AutostartFile(ValueName));
        }

        return OperatingSystem.IsMacOS() && File.Exists(LaunchAgentFile);
    }

    public static void Enable(string executablePath)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (OperatingSystem.IsMacOS() && MacAppBundle.BundleOf(executablePath) is { } bundle && !MacAppBundle.IsInstalledLocation(bundle))
        {
            throw new BusinessException(T("Zieh ThixCleaner zuerst in „Programme“ – vom Disk-Image aus startet es nicht bei der Anmeldung.",
                "Drag ThixCleaner into “Applications” first – from the disk image, it does not start at sign-in."));
        }

        WriteEntry(executablePath);
    }

    public static void Disable()
    {
        AccessPolicy.EnsureConfigurationEditable();
        RemoveEntry();
    }

    /// <summary>
    /// At the start (macOS): a LaunchAgent written for another place of the bundle (moved, an older ThixCleaner) is written again for this one, so it
    /// starts the bundle that runs now. A bundle started from the disk image or from a translocated copy leaves it as it is.
    /// </summary>
    public static void RepairEntry(string executablePath)
    {
        if (_inMemoryEntry is null && OperatingSystem.IsMacOS())
        {
            RepairLaunchAgent(executablePath);
        }
    }

    internal static void RepairLaunchAgent(string executablePath)
    {
        if (!File.Exists(LaunchAgentFile) || MacAppBundle.BundleOf(executablePath) is not { } bundle || !MacAppBundle.IsInstalledLocation(bundle))
        {
            return;
        }

        var wanted = LaunchAgent(executablePath);
        if (File.ReadAllText(LaunchAgentFile) != wanted)
        {
            File.WriteAllText(LaunchAgentFile, wanted);
        }
    }

    /// <summary>For the setup: installing and uninstalling the user's own program is not a configuration change.</summary>
    internal static void WriteEntry(string executablePath)
    {
        if (_inMemoryEntry is not null)
        {
            _inMemoryEntry = true;
        }
        else if (OperatingSystem.IsWindows())
        {
            WriteRunValue(executablePath);
        }
        else if (OperatingSystem.IsLinux())
        {
            LinuxApp.WriteAutostart(ValueName, executablePath, StartupArgument);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LaunchAgentFile)!);
            File.WriteAllText(LaunchAgentFile, LaunchAgent(executablePath));
        }
    }

    internal static void RemoveEntry()
    {
        if (_inMemoryEntry is not null)
        {
            _inMemoryEntry = false;
        }
        else if (OperatingSystem.IsWindows())
        {
            RemoveRunValue();
        }
        else if (OperatingSystem.IsLinux())
        {
            LinuxApp.RemoveAutostart(ValueName);
        }
        else if (File.Exists(LaunchAgentFile))
        {
            File.Delete(LaunchAgentFile);
        }
    }

    /// <summary>
    /// launchd starts the program at sign-in through a shell line that starts it only while it exists and otherwise removes the LaunchAgent (the
    /// app went to the Trash); it does not restart it when the user ends it (no KeepAlive). The paths are arguments, never part of the shell line.
    /// </summary>
    internal static string LaunchAgent(string executablePath) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
          <key>Label</key>
          <string>{LaunchAgentLabel}</string>
          <key>AssociatedBundleIdentifiers</key>
          <string>{LaunchAgentLabel}</string>
          <key>ProgramArguments</key>
          <array>
            <string>/bin/sh</string>
            <string>-c</string>
            <string>{SecurityElement.Escape(StartOrRemoveLine)}</string>
            <string>{AppInfo.ProductName}</string>
            <string>{SecurityElement.Escape(executablePath)}</string>
            <string>{StartupArgument}</string>
            <string>{SecurityElement.Escape(LaunchAgentFile)}</string>
          </array>
          <key>RunAtLoad</key>
          <true/>
          <key>ProcessType</key>
          <string>Interactive</string>
        </dict>
        </plist>

        """;

    internal static void UseLaunchAgentFolderForTests(string? folder) => _launchAgentFolderForTests = folder;

    /// <summary>Keeps the entry in memory, starting as <paramref name="enabled"/>; null = the real entry again.</summary>
    internal static void UseInMemoryEntry(bool? enabled) => _inMemoryEntry = enabled;

    /// <summary>Task Manager (or the page "Autostart") switched the value off: StartupApproved\Run with an odd first byte.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsSwitchedOffInWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath);
        return key?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
    }

    [SupportedOSPlatform("windows")]
    private static void WriteRunValue(string executablePath)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
        {
            key.SetValue(ValueName, $"\"{executablePath}\" {StartupArgument}");
        }

        // switched on means on: a "switched off" of Task Manager would keep the new value from starting
        ClearSwitchedOff();
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveRunValue()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
        {
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }

        ClearSwitchedOff();
    }

    [SupportedOSPlatform("windows")]
    private static void ClearSwitchedOff()
    {
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
