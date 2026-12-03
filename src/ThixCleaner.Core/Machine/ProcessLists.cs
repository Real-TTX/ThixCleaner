using System.Diagnostics;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The programs that run on the machine (<see cref="Machine.Processes"/>): a browser that must be closed before its cookies or history are
/// cleaned. Names are process names without ".exe" ("msedge", "firefox", "Safari"), compared case-insensitively.
/// </summary>
public interface IProcessList
{
    /// <summary>The session of this process (Windows: the session of the signed-in person it runs in; null where there is none).</summary>
    int? ThisSession { get; }

    IReadOnlyList<string> RunningNames();

    /// <summary>Whether a process of that name runs – in any session, of any user.</summary>
    bool IsRunning(string name);

    /// <summary>Whether a process of that name runs in the session of this process (another signed-in user's does not count).</summary>
    bool IsRunningInThisSession(string name);
}

/// <summary>The processes of this computer (only their names and sessions are read).</summary>
public sealed class SystemProcessList : IProcessList
{
    public int? ThisSession
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            using var current = Process.GetCurrentProcess();
            return current.SessionId;
        }
    }

    public IReadOnlyList<string> RunningNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    names.Add(process.ProcessName);
                }
                catch (InvalidOperationException)
                {
                    // it ended meanwhile
                }
            }
        }

        return [.. names.Order(StringComparer.OrdinalIgnoreCase)];
    }

    public bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(Strip(name));
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    public bool IsRunningInThisSession(string name)
    {
        if (ThisSession is not { } session)
        {
            return IsRunning(name);
        }

        var running = false;
        foreach (var process in Process.GetProcessesByName(Strip(name)))
        {
            using (process)
            {
                try
                {
                    running |= process.SessionId == session;
                }
                catch (InvalidOperationException)
                {
                    // it ended meanwhile
                }
            }
        }

        return running;
    }

    private static string Strip(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}

/// <summary>
/// Processes in memory (demo, tests): <see cref="Start"/> and <see cref="Stop"/> them – in this session, or with <see cref="StartElsewhere"/> in
/// another signed-in user's.
/// </summary>
public sealed class MemoryProcessList : IProcessList
{
    private readonly object _gate = new();
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _elsewhere = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The session of the process in memory (null: none, like a Mac).</summary>
    public int? ThisSession { get; set; } = 1;

    /// <summary>The processes run in another signed-in user's session (they count for <see cref="IsRunning"/> only).</summary>
    public void StartElsewhere(params string[] names)
    {
        lock (_gate)
        {
            _elsewhere.UnionWith(names.Select(Strip));
        }
    }

    public bool IsRunningInThisSession(string name)
    {
        lock (_gate)
        {
            return _running.Contains(Strip(name));
        }
    }

    public void Start(params string[] names)
    {
        lock (_gate)
        {
            _running.UnionWith(names.Select(Strip));
        }
    }

    public void Stop(params string[] names)
    {
        lock (_gate)
        {
            _running.ExceptWith(names.Select(Strip));
            _elsewhere.ExceptWith(names.Select(Strip));
        }
    }

    public IReadOnlyList<string> RunningNames()
    {
        lock (_gate)
        {
            return [.. _running.Union(_elsewhere, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    public bool IsRunning(string name)
    {
        lock (_gate)
        {
            return _running.Contains(Strip(name)) || _elsewhere.Contains(Strip(name));
        }
    }

    private static string Strip(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
