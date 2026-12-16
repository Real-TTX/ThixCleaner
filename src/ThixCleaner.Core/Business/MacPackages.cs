using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Business;

/// <summary>
/// macOS packages: folders the Finder shows as one thing (an app, the Photos library, a disk image bundle, a Pages document …). What lies
/// inside one belongs to it – the duplicate finder never enters one, and neither it nor the disk analyzer removes a single file out of one
/// (half a Photos library or half an app is a broken one); the package goes whole or not at all.
/// </summary>
public static class MacPackages
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".photoslibrary", ".photolibrary", ".musiclibrary", ".tvlibrary", ".imovielibrary", ".fcpbundle", ".logicx", ".band", ".sparsebundle",
        ".bundle", ".framework", ".plugin", ".kext", ".pkg", ".mpkg", ".rtfd", ".pages", ".numbers", ".key", ".xcodeproj", ".xcworkspace",
        ".playground", ".lproj", ".appex", ".saver", ".prefPane", ".qlgenerator", ".mdimporter", ".xpc",
    };

    /// <summary>A folder that is a package (by its extension; only on a Mac path).</summary>
    public static bool IsPackage(string path) => !MachinePath.IsWindowsStyle(path) && Extensions.Contains(MachinePath.GetExtension(path));

    /// <summary>The package the path lies strictly inside (the outermost one), or null.</summary>
    public static string? PackageAbove(string path)
    {
        if (MachinePath.IsWindowsStyle(path))
        {
            return null;
        }

        string? found = null;
        for (var folder = MachinePath.GetParent(path); folder is not null; folder = MachinePath.GetParent(folder))
        {
            if (IsPackage(folder))
            {
                found = folder;
            }
        }

        return found;
    }

    /// <summary>The German reason a path inside a package is not removed alone, or null.</summary>
    public static string? RefusalOf(string path) =>
        PackageAbove(path) is { } package
            ? F("Liegt in „{0}“ – ein Paket wird nur als Ganzes entfernt.", "Lies in “{0}” – a package is only removed as a whole.", MachinePath.GetFileName(package))
            : null;
}
