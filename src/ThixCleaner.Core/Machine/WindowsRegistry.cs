using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The registry of this Windows computer (Microsoft.Win32), opened in the 64-bit view on a 64-bit Windows – the 32-bit part is reached by its
/// name (WOW6432Node), as regedit shows it. Values are read as they are stored (environment variables are not expanded).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistry : IRegistry
{
    private static readonly RegistryView View = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default;

    public bool KeyExists(string key)
    {
        using var opened = Open(key, writable: false);
        return opened is not null;
    }

    public IReadOnlyList<string> SubKeyNames(string key)
    {
        using var opened = Open(key, writable: false);
        return opened?.GetSubKeyNames() ?? [];
    }

    public IReadOnlyList<RegistryValue> Values(string key)
    {
        using var opened = Open(key, writable: false);
        if (opened is null)
        {
            return [];
        }

        return opened.GetValueNames().Select(name => Read(opened, name)).OfType<RegistryValue>().ToList();
    }

    public RegistryValue? GetValue(string key, string name)
    {
        using var opened = Open(key, writable: false);
        return opened is null ? null : Read(opened, name);
    }

    public void SetValue(string key, RegistryValue value)
    {
        using var opened = Create(key);
        switch (value.Kind)
        {
            case RegistryKind.String:
                opened.SetValue(value.Name, value.Text ?? "", RegistryValueKind.String);
                break;
            case RegistryKind.ExpandString:
                opened.SetValue(value.Name, value.Text ?? "", RegistryValueKind.ExpandString);
                break;
            case RegistryKind.MultiString:
                opened.SetValue(value.Name, value.Lines ?? [], RegistryValueKind.MultiString);
                break;
            case RegistryKind.DWord:
                opened.SetValue(value.Name, unchecked((int)(value.Number ?? 0)), RegistryValueKind.DWord);
                break;
            case RegistryKind.QWord:
                opened.SetValue(value.Name, value.Number ?? 0, RegistryValueKind.QWord);
                break;
            case RegistryKind.Binary:
                opened.SetValue(value.Name, value.Bytes ?? [], RegistryValueKind.Binary);
                break;
            default:
                opened.SetValue(value.Name, value.Bytes ?? [], RegistryValueKind.None);
                break;
        }
    }

    public bool DeleteValue(string key, string name)
    {
        using var opened = Open(key, writable: true);
        if (opened?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) != true)
        {
            return false;
        }

        opened.DeleteValue(name, throwOnMissingValue: false);
        return true;
    }

    public void CreateKey(string key)
    {
        using var opened = Create(key);
    }

    public bool DeleteKey(string key)
    {
        var parent = RegistryPath.Parent(key) ?? throw new ArgumentException("A hive cannot be deleted.", nameof(key));
        using var opened = Open(parent, writable: true);
        var name = RegistryPath.Name(key);
        if (opened?.GetSubKeyNames().Contains(name, StringComparer.OrdinalIgnoreCase) != true)
        {
            return false;
        }

        try
        {
            opened.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        }
        catch (ArgumentException exception)
        {
            // a sub key that cannot be opened for writing (owned by TrustedInstaller …): .NET says "does not exist" – it is "not allowed"
            throw new UnauthorizedAccessException(exception.Message, exception);
        }

        return true;
    }

    private static RegistryValue? Read(RegistryKey key, string name)
    {
        object? data;
        RegistryValueKind kind;
        try
        {
            data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (data is null)
            {
                return null;
            }

            kind = key.GetValueKind(name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }

        return kind switch
        {
            RegistryValueKind.String => RegistryValue.String(name, data as string ?? ""),
            RegistryValueKind.ExpandString => RegistryValue.ExpandString(name, data as string ?? ""),
            RegistryValueKind.MultiString => RegistryValue.MultiString(name, data as string[] ?? []),
            RegistryValueKind.DWord => RegistryValue.DWord(name, data is int number ? number : 0),
            RegistryValueKind.QWord => RegistryValue.QWord(name, data is long number ? number : 0),
            RegistryValueKind.Binary => RegistryValue.Binary(name, data as byte[] ?? []),
            _ => new RegistryValue { Name = name, Kind = RegistryKind.None, Bytes = data as byte[] ?? [] },
        };
    }

    private static RegistryKey? Open(string key, bool writable)
    {
        var normalized = RegistryPath.Normalize(key);
        var root = BaseKey(RegistryPath.Hive(normalized));
        var sub = RegistryPath.SubPath(normalized);
        try
        {
            if (sub.Length == 0)
            {
                return root;
            }

            using (root)
            {
                return root.OpenSubKey(sub, writable);
            }
        }
        catch (System.Security.SecurityException exception)
        {
            throw new UnauthorizedAccessException(exception.Message, exception);
        }
    }

    private static RegistryKey Create(string key)
    {
        var normalized = RegistryPath.Normalize(key);
        var root = BaseKey(RegistryPath.Hive(normalized));
        var sub = RegistryPath.SubPath(normalized);
        try
        {
            if (sub.Length == 0)
            {
                return root;
            }

            using (root)
            {
                return root.CreateSubKey(sub, writable: true);
            }
        }
        catch (System.Security.SecurityException exception)
        {
            throw new UnauthorizedAccessException(exception.Message, exception);
        }
    }

    private static RegistryKey BaseKey(string hive) => RegistryKey.OpenBaseKey(hive switch
    {
        "HKCU" => RegistryHive.CurrentUser,
        "HKLM" => RegistryHive.LocalMachine,
        "HKCR" => RegistryHive.ClassesRoot,
        "HKU" => RegistryHive.Users,
        "HKCC" => RegistryHive.CurrentConfig,
        _ => throw new ArgumentException($"Unknown hive {hive}."),
    }, View);
}
