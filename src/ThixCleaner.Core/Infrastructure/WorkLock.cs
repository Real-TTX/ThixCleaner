namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// The one lock that makes runs and reverts exclusive (docs/DESIGN.md › The golden rule): "work.lock" in the data folder, opened with FileShare.None
/// (Windows: no sharing; macOS: flock) by the process that runs, reverts or releases backups now, and held until that is done. No second run, revert
/// or pruning of any ThixCleaner process with the same data folder (the window and its tray, "--clean" of a task; an own instance with
/// THIXCLEANER_DATA_DIR has its own) can take it meanwhile – and in the process one holder at a time as well. The system lets go of the lock when
/// the process ends, also when it crashed, so the lock of a dead process never blocks. The file itself stays: deleting it on release would let two
/// processes lock two different files of the same name.
/// One instance per data folder and process (<see cref="For"/>); a second instance on the same folder is what another process is (tests).
/// </summary>
public sealed class WorkLock
{
    public const string FileName = "work.lock";

    /// <summary>A quick look of another process (<see cref="IsHeld"/>) holds the lock for a moment: taking it tries a few times before it gives up.</summary>
    private const int Attempts = 5;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(40);

    private static readonly Dictionary<string, WorkLock> Instances = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly object _gate = new();
    private Holder? _holder;

    /// <summary>A lock of its own on the data folder <paramref name="folder"/> – what another process would hold (tests); the program uses <see cref="Current"/>.</summary>
    public WorkLock(string folder) => LockFile = Path.Combine(Path.GetFullPath(folder), FileName);

    /// <summary>The file whose exclusive opening is the lock.</summary>
    public string LockFile { get; }

    /// <summary>The lock of this process for the data folder in use (<see cref="AppPaths.DataDirectory"/>).</summary>
    public static WorkLock Current => For(AppPaths.DataDirectory);

    /// <summary>The lock of this process for a data folder (one instance per folder).</summary>
    public static WorkLock For(string folder)
    {
        var key = Path.GetFullPath(folder);
        lock (Instances)
        {
            if (!Instances.TryGetValue(key, out var instance))
            {
                instance = new WorkLock(key);
                Instances[key] = instance;
            }

            return instance;
        }
    }

    /// <summary>What holds the lock in this process ("Reinigung", "Rückgängig" …); null when nothing here holds it.</summary>
    public string? HeldFor
    {
        get
        {
            lock (_gate)
            {
                return _holder?.What;
            }
        }
    }

    /// <summary>
    /// Whether the lock is held – here, or by another process (a quick look: the file is opened exclusively and closed at once). Only a hint: what decides
    /// is <see cref="TryTake"/>.
    /// </summary>
    public bool IsHeld
    {
        get
        {
            lock (_gate)
            {
                if (_holder is not null)
                {
                    return true;
                }

                if (!File.Exists(LockFile))
                {
                    return false;
                }

                try
                {
                    using var probe = new FileStream(LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1);
                    return false;
                }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
                {
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
            }
        }
    }

    /// <summary>
    /// Takes the lock for <paramref name="what"/> until the returned holder is disposed; null when it is held – in this process or in another one. When the
    /// file may not be opened at all (the data folder's rights), the run still goes, held in this process only (a warning in the log).
    /// </summary>
    public IDisposable? TryTake(string what)
    {
        lock (_gate)
        {
            if (_holder is not null)
            {
                return null;
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LockFile)!);
                    var stream = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
                    _holder = new Holder(this, stream, what);
                    return _holder;
                }
                catch (UnauthorizedAccessException exception)
                {
                    Log.Warning($"The lock of runs and reverts ({LockFile}) could not be taken: {exception.Message} – held in this process only");
                    _holder = new Holder(this, null, what);
                    return _holder;
                }
                catch (IOException) when (attempt < Attempts)
                {
                    Thread.Sleep(RetryDelay);
                }
                catch (IOException)
                {
                    // another ThixCleaner process holds it
                    return null;
                }
            }
        }
    }

    /// <summary>Tests: the program "ended" – every lock of this process is given back.</summary>
    internal static void ReleaseAllForTests()
    {
        List<WorkLock> instances;
        lock (Instances)
        {
            instances = [.. Instances.Values];
        }

        foreach (var instance in instances)
        {
            Holder? holder;
            lock (instance._gate)
            {
                holder = instance._holder;
            }

            holder?.Dispose();
        }
    }

    private void Release(Holder holder)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_holder, holder))
            {
                return;
            }

            _holder = null;
            holder.Stream?.Dispose();
        }
    }

    private sealed class Holder(WorkLock owner, FileStream? stream, string what) : IDisposable
    {
        public string What { get; } = what;

        public FileStream? Stream { get; } = stream;

        public void Dispose() => owner.Release(this);
    }
}
