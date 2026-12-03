using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// What a ThixCleaner with administrator rights (the elevated helper, or the app run as administrator) changed at the features' registry places –
/// HKLM Run, RunOnce, App Paths, Uninstall, SharedDLLs, StartupApproved (<see cref="ElevationService.IsFeaturePlace"/>) –, recorded where only
/// administrators can write: <c>HKLM\SOFTWARE\ThixCleaner\Receipts</c>, one value per change, named by the SHA-256 of what decides its way back
/// (the key, the value name, the data before and after, the key's snapshot, the keys the write made – not the name shown). A process with
/// administrator rights puts back at those places only an item whose receipt is there (<see cref="ElevationService.AllowsRestore"/>): a job or a
/// journal a process of the user forged has none, so it never writes a value or key of its own there as administrator (a Run entry for every user,
/// an App Paths or uninstall entry). A receipt goes with the revert it allowed, or after the longest backup is gone.
/// </summary>
internal static class HelperReceipts
{
    /// <summary>The key of the receipts (HKLM: only administrators write there).</summary>
    internal const string Key = @"HKLM\SOFTWARE\ThixCleaner\Receipts";

    /// <summary>How long a receipt is kept: a little longer than the longest a backup lasts.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(SettingsService.MaxRetentionDays + 10);

    /// <summary>Records the change (after it happened, with administrator rights). A failure is logged: that item then only goes back as the user.</summary>
    public static void Record(RegistryItemData data)
    {
        try
        {
            Prune();
            Machine.Registry.SetValue(Key, RegistryValue.QWord(NameOf(data), AppClock.Now.ToUnixTimeSeconds()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Log.Warning($"The receipt of a change at {data.Key} could not be written: {exception.Message}");
        }
    }

    /// <summary>Whether an elevated ThixCleaner made exactly this change (and it has not gone back since).</summary>
    public static bool Holds(RegistryItemData data)
    {
        try
        {
            return Machine.Registry.GetValue(Key, NameOf(data)) is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The change went back: its receipt goes (a second way back would find the place changed anyway).</summary>
    public static void Forget(RegistryItemData data)
    {
        try
        {
            Machine.Registry.DeleteValue(Key, NameOf(data));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Log.Warning($"The receipt of a change at {data.Key} could not be removed: {exception.Message}");
        }
    }

    /// <summary>The name of the receipt of a change: the SHA-256 of its data as JSON, without the name shown.</summary>
    internal static string NameOf(RegistryItemData data)
    {
        var json = JsonSerializer.Serialize(data with { Name = "" }, CleanerStore.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Receipts older than any backup can be go.</summary>
    private static void Prune()
    {
        if (!Machine.Registry.KeyExists(Key))
        {
            return;
        }

        var oldest = (AppClock.Now - Kept).ToUnixTimeSeconds();
        foreach (var value in Machine.Registry.Values(Key).Where(value => value.Kind != RegistryKind.QWord || value.Number < oldest))
        {
            Machine.Registry.DeleteValue(Key, value.Name);
        }
    }
}
