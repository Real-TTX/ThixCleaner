using System.Runtime.InteropServices;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Platform.Windows;

/// <summary>
/// The elevated helper on Windows 11: the system's redirection guard (ProcessRedirectionTrustPolicy) makes the process refuse junctions and
/// symbolic links a user without administrator rights made – a junction swapped into C:\Windows\Temp or the backup folder after the helper
/// checked it leads nowhere. Older Windows has no such policy: the call fails and the helper's own checks remain.
/// </summary>
public static class RedirectionGuard
{
    private const int ProcessRedirectionTrustPolicy = 16;

    /// <summary>Turns the guard on for this process (only an elevated process of this computer; nothing otherwise).</summary>
    public static void Enable()
    {
        if (!OperatingSystem.IsWindows() || !Machine.IsThisComputer || !Environment.IsPrivilegedProcess)
        {
            return;
        }

        var policy = 1; // EnforceRedirectionTrust
        if (!SetProcessMitigationPolicy(ProcessRedirectionTrustPolicy, ref policy, sizeof(int)))
        {
            Log.Info($"The redirection guard is not available here ({Marshal.GetLastPInvokeError()}).");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int policy, ref int buffer, nint length);
}
