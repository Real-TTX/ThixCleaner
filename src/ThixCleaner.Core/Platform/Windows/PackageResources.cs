using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ThixCleaner.Core.Platform.Windows;

/// <summary>
/// The text behind a "ms-resource:" name of a packaged app (the name of Windows Terminal is "ms-resource:AppName"), looked up in the resources of the
/// installed package like the shell does it (SHLoadIndirectString with "@{package full name?ms-resource://…}"). Only this computer: the demo's
/// manifests carry their names.
/// </summary>
internal static class PackageResources
{
    /// <summary>The text, or null when the package has no such resource.</summary>
    [SupportedOSPlatform("windows")]
    public static string? Resolve(string packageFullName, string packageName, string reference)
    {
        foreach (var candidate in Candidates(packageName, reference))
        {
            var buffer = new StringBuilder(1024);
            if (SHLoadIndirectString($"@{{{packageFullName}?{candidate}}}", buffer, buffer.Capacity, IntPtr.Zero) == 0 && buffer.ToString().Trim() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>
    /// Where the resource may be: "ms-resource:AppName" lies in the resource map "Resources" of the package, "ms-resource:/Strings/X" and
    /// "ms-resource:Strings/X" below the package, "ms-resource://Package/…" is complete.
    /// </summary>
    internal static IEnumerable<string> Candidates(string packageName, string reference)
    {
        var key = reference.Trim()[Business.AppPackages.ResourcePrefix.Length..];
        if (key.StartsWith("//", StringComparison.Ordinal))
        {
            yield return Business.AppPackages.ResourcePrefix + key;
            yield break;
        }

        if (key.StartsWith('/'))
        {
            yield return $"ms-resource://{packageName}{key}";
            yield break;
        }

        yield return $"ms-resource://{packageName}/Resources/{key}";
        yield return $"ms-resource://{packageName}/{key}";
    }

#pragma warning disable SYSLIB1054 // a plain call with a StringBuilder, like the other calls of the shell here
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder buffer, int bufferLength, IntPtr reserved);
#pragma warning restore SYSLIB1054
}
