namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// Where ThixCleaner keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so. Profiles, exclusions, cookies to keep and the history of the runs live in cleaner.db, the backups of
/// the runs in backups/ (docs/DESIGN.md: journal, backup, revert).
///   Windows: %LocalAppData%\ThixCleaner (database, settings, backups, updates, logs)
///   macOS:   ~/Library/Application Support/ThixCleaner
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point ThixCleaner to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "THIXCLEANER_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Profiles, exclusions, cookies to keep and the runs with their items (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "cleaner.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <summary>The backups of the runs: one folder per run (&lt;yyyyMMdd-HHmmss&gt;-&lt;run id&gt;).</summary>
    public static string BackupDirectory => Path.Combine(DataDirectory, "backups");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>True when a developer or a test pointed ThixCleaner to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
