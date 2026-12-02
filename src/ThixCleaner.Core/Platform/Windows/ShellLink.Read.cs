using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace ThixCleaner.Core.Platform.Windows;

/// <summary>Reads where a Windows shortcut (.lnk) points, through the same ShellLink object that writes them (the broken shortcuts of the registry scan).</summary>
internal static partial class ShellLink
{
    private const uint ReadOnly = 0; // STGM_READ
    private const uint RawPath = 0x4; // SLGP_RAWPATH: the path as stored, variables not expanded
    private const int MaxPath = 32768;

    /// <summary>The target path of the shortcut as stored (variables kept), or null when it has none or cannot be read.</summary>
    [SupportedOSPlatform("windows")]
    public static string? ReadTarget(string path)
    {
        var initialized = CoInitializeEx(IntPtr.Zero, 0 /* COINIT_MULTITHREADED */);
        var buffer = Marshal.AllocHGlobal(MaxPath * sizeof(char));
        var instance = IntPtr.Zero;
        try
        {
            var interfaceId = typeof(IShellLinkW).GUID;
            if (CoCreateInstance(ShellLinkClass, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, interfaceId, out instance) != 0)
            {
                return null;
            }

            var link = (IShellLinkW)Wrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
            ((IPersistFile)link).Load(path, ReadOnly);
            Marshal.WriteInt16(buffer, 0);
            link.GetPath(buffer, MaxPath, IntPtr.Zero, RawPath);
            var target = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(target) ? null : target.Trim();
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException or IOException or ArgumentException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (instance != IntPtr.Zero)
            {
                Marshal.Release(instance);
            }

            Marshal.FreeHGlobal(buffer);
            // S_OK / S_FALSE need their CoUninitialize; RPC_E_CHANGED_MODE (the thread is in another apartment already) does not
            if (initialized >= 0)
            {
                CoUninitialize();
            }
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(IntPtr reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
}
