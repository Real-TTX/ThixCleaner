using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict ThixCleaner with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\ThixCleaner (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.thixcleaner (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration       the settings, profiles, exclusions and cookies are read-only (cleaning with them stays possible)
///   DisableCloud            no connection to MatCloud (nothing leaves the computer)
///   DisableUpdates          no update check, no update installation
///   DisableRegistryCleaner  no registry fix (Windows): the page "Registry" only shows
///   DisableUninstall        no program is uninstalled and no uninstall entry removed
///   RequireBackup           everything goes into the backup first: the setting BackupMode is "All" and cannot be changed
///   DisableTweaks           no tweak is applied, set back or taken over: the page "Tweaks" only shows (Verlauf still reverts a run that applied
///                           tweaks, never one that set them to the standard – that would apply them again)
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixcleaner";

    /// <summary>Every policy an administrator can set (the settings page lists them).</summary>
    public static readonly IReadOnlyList<string> Names =
        ["LockConfiguration", "DisableCloud", "DisableUpdates", "DisableRegistryCleaner", "DisableUninstall", "RequireBackup", "DisableTweaks"];

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixCleaner";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (string Written, Dictionary<string, bool> Values) _macPolicies = ("", []);

    /// <summary>The Windows key of the policies (HKLM).</summary>
    public static string WindowsPolicyKey => $@"HKLM\{PolicyKeyPath}";

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsRegistryCleanerDisabled => _readPolicy("DisableRegistryCleaner");

    public static bool IsUninstallDisabled => _readPolicy("DisableUninstall");

    /// <summary>Everything is backed up before it is removed (BackupMode "All", fixed).</summary>
    public static bool IsBackupRequired => _readPolicy("RequireBackup");

    /// <summary>No tweak is changed: the page "Tweaks" only shows.</summary>
    public static bool AreTweaksDisabled => _readPolicy("DisableTweaks");

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).",
                "The settings were locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).",
                "Cloud sync was turned off by an administrator (policy DisableCloud)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).",
                "Updates were turned off by an administrator (policy DisableUpdates)."));
        }
    }

    public static void EnsureRegistryCleanerAllowed()
    {
        if (IsRegistryCleanerDisabled)
        {
            throw new BusinessException(T("Die Registry-Reinigung wurde von einem Administrator deaktiviert (Richtlinie DisableRegistryCleaner).",
                "Registry cleaning was turned off by an administrator (policy DisableRegistryCleaner)."));
        }
    }

    public static void EnsureUninstallAllowed()
    {
        if (IsUninstallDisabled)
        {
            throw new BusinessException(T("Das Deinstallieren von Programmen wurde von einem Administrator deaktiviert (Richtlinie DisableUninstall).",
                "Uninstalling programs was turned off by an administrator (policy DisableUninstall)."));
        }
    }

    public static void EnsureTweaksAllowed()
    {
        if (AreTweaksDisabled)
        {
            throw new BusinessException(T("Tweaks wurden von einem Administrator deaktiviert (Richtlinie DisableTweaks).",
                "Tweaks were turned off by an administrator (policy DisableTweaks)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>
    /// The policies that count as set when a policy file of macOS cannot be read at all: it locks down instead of opening up – every policy that keeps
    /// a change from happening (the cloud and the updates stay as they are, the registry cleaner is Windows only).
    /// </summary>
    internal static readonly IReadOnlyList<string> LockedWhenUnreadable = ["LockConfiguration", "RequireBackup", "DisableUninstall", "DisableTweaks"];

    /// <summary>
    /// The managed preferences of the device and of the user (a profile installed for the user lands in /Library/Managed Preferences/&lt;user&gt;/):
    /// both count. A (binary) plist; plutil turns it into XML, <see cref="Plist"/> reads it (dates, data, real numbers never break it). A policy
    /// file that cannot be read at all locks down instead of opening up: <see cref="LockedWhenUnreadable"/> count as set.
    /// Read again only after a change.
    /// </summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var files = new[] { MacPolicyFile, $"/Library/Managed Preferences/{Environment.UserName}/{MacPolicyDomain}.plist" };
        var written = string.Join("|", files.Select(file => File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-"));
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        foreach (var file in files.Where(File.Exists))
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "xml1", "-o", "-", file })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var xml = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                foreach (var (name, value) in Plist.Parse(xml) ?? throw new InvalidDataException("no plist"))
                {
                    values[name] = values.GetValueOrDefault(name) || IsOn(value);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // a policy file that cannot be read never turns the policies off
                Log.Warning($"Could not read the policies in {file}: {exception.Message} – {string.Join(", ", LockedWhenUnreadable)} apply");
                foreach (var name in LockedWhenUnreadable)
                {
                    values[name] = true;
                }
            }
        }

        _macPolicies = (written, values);
        return values;
    }

    /// <summary>A policy is on as true, 1 or 1.0 (whatever a profile tool wrote).</summary>
    internal static bool IsOn(object? value) => value switch
    {
        bool flag => flag,
        long number => number == 1,
        int number => number == 1,
        double number => Math.Abs(number - 1) < 1e-9,
        string text => text.Trim() is "1" or "true" or "YES" or "yes",
        _ => false,
    };
}
