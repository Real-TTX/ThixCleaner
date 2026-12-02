using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The registry of this Windows computer (Microsoft.Win32), opened in the 64-bit view on a 64-bit Windows – the 32-bit part is reached by its
/// name (WOW6432Node), as regedit shows it. Values are read as they are stored (environment variables are not expanded); the kinds .NET cannot
/// read (REG_LINK, the resource lists, REG_DWORD_BIG_ENDIAN …) are read and written as they are through RegQueryValueEx / RegSetValueEx
/// (<see cref="RegistryKind.Raw"/>), so a snapshot and its way back keep them.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistry : IRegistry
{
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorMoreData = 234;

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

    public IReadOnlyList<string> ValueNames(string key)
    {
        using var opened = Open(key, writable: false);
        return opened?.GetValueNames() ?? [];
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
            case RegistryKind.Raw:
                WriteRaw(opened, value.Name, value.RawType ?? 0, value.Bytes ?? []);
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

    /// <summary>
    /// A value as it is stored, or null when it is missing or cannot be read (<see cref="ValueNames"/> still names it, so a snapshot is refused). What
    /// .NET reads as another kind than stored – an unknown type number, REG_NONE, a DWORD or QWORD of another size – is read raw.
    /// </summary>
    private static RegistryValue? Read(RegistryKey key, string name)
    {
        try
        {
            var kind = key.GetValueKind(name);
            var data = kind is RegistryValueKind.Unknown or RegistryValueKind.None ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return kind switch
            {
                RegistryValueKind.String when data is string text => RegistryValue.String(name, text),
                RegistryValueKind.ExpandString when data is string text => RegistryValue.ExpandString(name, text),
                RegistryValueKind.MultiString when data is string[] lines => RegistryValue.MultiString(name, lines),
                RegistryValueKind.DWord when data is int number => RegistryValue.DWord(name, number),
                RegistryValueKind.QWord when data is long number => RegistryValue.QWord(name, number),
                RegistryValueKind.Binary when data is byte[] bytes => RegistryValue.Binary(name, bytes),
                _ => ReadRaw(key.Handle, name),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The type number and the bytes of a value (RegQueryValueEx); null when it is missing. A value that grows meanwhile is read again.</summary>
    private static RegistryValue? ReadRaw(SafeRegistryHandle key, string name)
    {
        var size = 0;
        var result = RegQueryValueEx(key, name, IntPtr.Zero, out _, null, ref size);
        for (var attempt = 0; attempt < 4 && result is ErrorSuccess or ErrorMoreData; attempt++)
        {
            var buffer = new byte[size];
            var length = size;
            result = RegQueryValueEx(key, name, IntPtr.Zero, out var type, buffer, ref length);
            if (result == ErrorSuccess)
            {
                var bytes = buffer[..Math.Min(length, buffer.Length)];
                return type == 0 ? new RegistryValue { Name = name, Kind = RegistryKind.None, Bytes = bytes } : RegistryValue.Raw(name, type, bytes);
            }

            size = length;
        }

        return result == ErrorFileNotFound ? null : throw new IOException(new Win32Exception(result).Message);
    }

    /// <summary>Writes a value of any type number with its bytes (RegSetValueEx).</summary>
    private static void WriteRaw(RegistryKey key, string name, int type, byte[] bytes)
    {
        var result = RegSetValueEx(key.Handle, name, 0, type, bytes, bytes.Length);
        if (result == ErrorSuccess)
        {
            return;
        }

        var message = new Win32Exception(result).Message;
        throw result == ErrorAccessDenied ? new UnauthorizedAccessException(message) : new IOException(message);
    }

#pragma warning disable SYSLIB1054 // two plain calls of the registry, like the other calls of Windows here
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryValueExW")]
    private static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved, out int type, byte[]? data, ref int size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW")]
    private static extern int RegSetValueEx(SafeRegistryHandle key, string name, int reserved, int type, byte[] data, int size);
#pragma warning restore SYSLIB1054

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
