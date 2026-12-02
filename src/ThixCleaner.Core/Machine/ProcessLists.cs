using System.Diagnostics;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The programs that run on the machine (<see cref="Machine.Processes"/>): a browser that must be closed before its cookies or history are
/// cleaned. Names are process names without ".exe" ("msedge", "firefox", "Safari"), compared case-insensitively.
/// </summary>
public interface IProcessList
{
    IReadOnlyList<string> RunningNames();

    bool IsRunning(string name);
}

/// <summary>The processes of this computer (only their names are read).</summary>
public sealed class SystemProcessList : IProcessList
{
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

    private static string Strip(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}

/// <summary>Processes in memory (demo, tests): <see cref="Start"/> and <see cref="Stop"/> them.</summary>
public sealed class MemoryProcessList : IProcessList
{
    private readonly object _gate = new();
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);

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
        }
    }

    public IReadOnlyList<string> RunningNames()
    {
        lock (_gate)
        {
            return [.. _running.Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    public bool IsRunning(string name)
    {
        lock (_gate)
        {
            return _running.Contains(Strip(name));
        }
    }

    private static string Strip(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
