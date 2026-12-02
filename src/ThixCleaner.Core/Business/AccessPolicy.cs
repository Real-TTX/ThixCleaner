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
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixcleaner";

    /// <summary>Every policy an administrator can set (the settings page lists them).</summary>
    public static readonly IReadOnlyList<string> Names =
        ["LockConfiguration", "DisableCloud", "DisableUpdates", "DisableRegistryCleaner", "DisableUninstall", "RequireBackup"];

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixCleaner";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    /// <summary>The Windows key of the policies (HKLM).</summary>
    public static string WindowsPolicyKey => $@"HKLM\{PolicyKeyPath}";

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsRegistryCleanerDisabled => _readPolicy("DisableRegistryCleaner");

    public static bool IsUninstallDisabled => _readPolicy("DisableUninstall");

    /// <summary>Everything is backed up before it is removed (BackupMode "All", fixed).</summary>
    public static bool IsBackupRequired => _readPolicy("RequireBackup");

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).");
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).");
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).");
        }
    }

    public static void EnsureRegistryCleanerAllowed()
    {
        if (IsRegistryCleanerDisabled)
        {
            throw new BusinessException("Die Registry-Reinigung wurde von einem Administrator deaktiviert (Richtlinie DisableRegistryCleaner).");
        }
    }

    public static void EnsureUninstallAllowed()
    {
        if (IsUninstallDisabled)
        {
            throw new BusinessException("Das Deinstallieren von Programmen wurde von einem Administrator deaktiviert (Richtlinie DisableUninstall).");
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

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
