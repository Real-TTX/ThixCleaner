namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// The lock of a run in progress: "running.lock" in the run's backup folder, held exclusively by the process that runs it (Windows: no sharing;
/// macOS: flock through FileShare.None) until the run is complete. Another ThixCleaner process (the tray, the window, "--clean") sees the run is
/// alive and never closes it as interrupted, prunes or deletes it. A process that crashed leaves no lock: the file can be opened again.
/// Only on this computer (the demo and the tests keep their runs in memory: one process).
/// </summary>
public static class RunLock
{
    public const string FileName = "running.lock";

    private static readonly Dictionary<Guid, FileStream> Held = [];

    /// <summary>Takes the lock of a run (nothing when it cannot be made: the run still runs, only other processes cannot see it).</summary>
    public static void Take(Guid runId, string backupFolder)
    {
        try
        {
            var stream = new FileStream(Path.Combine(backupFolder, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            lock (Held)
            {
                Held[runId] = stream;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The lock of run {runId} could not be taken: {exception.Message}");
        }
    }

    public static void Release(Guid runId)
    {
        FileStream? stream;
        lock (Held)
        {
            if (!Held.Remove(runId, out stream))
            {
                return;
            }
        }

        stream.Dispose();
    }

    /// <summary>Whether another process holds the lock of the run in <paramref name="backupFolder"/> (it runs there now).</summary>
    public static bool IsHeldElsewhere(Guid runId, string backupFolder)
    {
        lock (Held)
        {
            if (Held.ContainsKey(runId))
            {
                return false;
            }
        }

        var file = Path.Combine(backupFolder, FileName);
        if (!File.Exists(file))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
