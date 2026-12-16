using System.ComponentModel;
using System.Diagnostics;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The external programs ThixCleaner steers (<see cref="Machine.Commands"/>): winget, brew, mas, ipconfig /flushdns, osascript, launchctl,
/// mdfind … with their output. <see cref="ProcessCommandRunner"/> runs them on this computer, <see cref="ScriptedCommandRunner"/> answers from a
/// table and records every call (demo, tests).
/// </summary>
public interface ICommandRunner
{
    /// <summary>The exit code of <see cref="RunElevatedAsync"/> when the person declined the prompt (Windows' ERROR_CANCELLED).</summary>
    const int DeclinedExitCode = 1223;

    /// <summary>The full path of a program (null when it is not installed).</summary>
    string? Find(string program);

    Task<ProcessResult> RunAsync(string program, IReadOnlyList<string> arguments, Action<string>? onLine = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a program with administrator rights after the system asked the person (Windows: UAC via "runas"; macOS: osascript "with administrator
    /// privileges"). Only the exit code comes back; a declined prompt is <see cref="DeclinedExitCode"/>.
    /// </summary>
    Task<ProcessResult> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
}

/// <summary>One call of a program (what <see cref="ScriptedCommandRunner"/> records).</summary>
public sealed record CommandCall(string Program, IReadOnlyList<string> Arguments, bool Elevated)
{
    public string CommandLine => Business.CommandLine.Join([Program, .. Arguments]);
}

/// <summary>The programs of this computer, through <see cref="ProcessRunner"/> (so the self test and the snapshots answer instead of real programs).</summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    public string? Find(string program) => Path.IsPathFullyQualified(program) ? File.Exists(program) ? program : null : ProcessRunner.Find(program);

    public Task<ProcessResult> RunAsync(string program, IReadOnlyList<string> arguments, Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ProcessRunner.RunAsync(Find(program) ?? program, arguments, onLine, cancellationToken: cancellationToken);

    public async Task<ProcessResult> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (ProcessRunner.ForTests is { } fake)
        {
            return fake(program, arguments);
        }

        if (OperatingSystem.IsMacOS())
        {
            return await RunWithOsascriptAsync(program, arguments, cancellationToken).ConfigureAwait(false);
        }

        var startInfo = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The program did not start.");
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // the elevated helper cannot be ended from here: it stops between its operations (its cancel file) and its result is merged first
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return new ProcessResult(process.ExitCode, "", "");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == ICommandRunner.DeclinedExitCode)
        {
            return new ProcessResult(ICommandRunner.DeclinedExitCode, "", T("Administratorrechte abgelehnt.", "Administrator rights declined."));
        }
        catch (Win32Exception exception)
        {
            return new ProcessResult(-1, "", exception.Message);
        }
    }

    /// <summary>macOS: the system asks for an administrator's password; "User canceled" (-128) is a declined prompt.</summary>
    private static async Task<ProcessResult> RunWithOsascriptAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var shell = string.Join(' ', new[] { program }.Concat(arguments).Select(ShellQuote));
        var script = $"do shell script \"{shell.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" with administrator privileges";
        // never killed on a cancel (a root child cannot be signalled from here): the helper stops at its cancel file and its result is merged first
        _ = cancellationToken;
        var result = await ProcessRunner.RunAsync("/usr/bin/osascript", ["-e", script], cancellationToken: CancellationToken.None).ConfigureAwait(false);
        return result.ExitCode != 0 && result.Error.Contains("-128", StringComparison.Ordinal)
            ? new ProcessResult(ICommandRunner.DeclinedExitCode, "", T("Administratorrechte abgelehnt.", "Administrator rights declined."))
            : result;
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}

/// <summary>
/// Programs that answer from a table (demo, tests): <see cref="Answer(string, string, string, int, string)"/> gives the output of a program for
/// arguments that start like the given ones (the longest match wins), <see cref="Calls"/> records every call. A program without any answer is
/// not installed (unless <see cref="Install"/>ed). An elevated start runs <see cref="Elevated"/> – a test executes the job in-process there; null
/// is a declined prompt.
/// </summary>
public sealed class ScriptedCommandRunner : ICommandRunner
{
    private readonly object _gate = new();
    private readonly List<(string Program, string Arguments, ProcessResult Result)> _answers = [];
    private readonly Dictionary<string, string> _installed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<IReadOnlyList<string>, ProcessResult>> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CommandCall> _calls = [];

    /// <summary>What an elevated start does (program, arguments → result); null: the person declines the prompt.</summary>
    public Func<string, IReadOnlyList<string>, ProcessResult>? Elevated { get; set; }

    public IReadOnlyList<CommandCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public void Answer(string program, string arguments, string output, int exitCode = 0, string error = "") =>
        Answer(program, arguments, new ProcessResult(exitCode, output, error));

    public void Answer(string program, string arguments, ProcessResult result)
    {
        lock (_gate)
        {
            _answers.Add((NameOf(program), arguments.Trim(), result));
            _missing.Remove(NameOf(program));
        }
    }

    /// <summary>The program is installed at <paramref name="path"/> (it answers "done" to everything without an answer).</summary>
    public void Install(string program, string? path = null)
    {
        lock (_gate)
        {
            _installed[NameOf(program)] = path ?? program;
            _missing.Remove(NameOf(program));
        }
    }

    /// <summary>
    /// The program is installed and a handler answers every call of it (a program with a state of its own, like <c>defaults</c> in
    /// <see cref="MemoryDefaults"/>); its calls are recorded like every other.
    /// </summary>
    public void Route(string program, Func<IReadOnlyList<string>, ProcessResult> handler)
    {
        lock (_gate)
        {
            _routes[NameOf(program)] = handler;
            _installed.TryAdd(NameOf(program), program);
            _missing.Remove(NameOf(program));
        }
    }

    /// <summary>The program is not installed (also when it has answers).</summary>
    public void Missing(string program)
    {
        lock (_gate)
        {
            _missing.Add(NameOf(program));
        }
    }

    public string? Find(string program)
    {
        var name = NameOf(program);
        lock (_gate)
        {
            if (_missing.Contains(name))
            {
                return null;
            }

            if (_installed.TryGetValue(name, out var path))
            {
                return path;
            }

            return _answers.Any(answer => answer.Program.Equals(name, StringComparison.OrdinalIgnoreCase)) ? program : null;
        }
    }

    public Task<ProcessResult> RunAsync(string program, IReadOnlyList<string> arguments, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProcessResult result;
        lock (_gate)
        {
            _calls.Add(new CommandCall(program, [.. arguments], Elevated: false));
        }

        Func<IReadOnlyList<string>, ProcessResult>? route;
        lock (_gate)
        {
            route = _routes.GetValueOrDefault(NameOf(program));
        }

        if (Find(program) is null)
        {
            result = new ProcessResult(-1, "", F("{0} wurde nicht gefunden.", "{0} was not found.", NameOf(program)));
        }
        else if (route is not null)
        {
            result = route(arguments);
        }
        else
        {
            var joined = CommandLine.Join(arguments);
            lock (_gate)
            {
                result = _answers
                    .Where(answer => answer.Program.Equals(NameOf(program), StringComparison.OrdinalIgnoreCase)
                                     && joined.StartsWith(answer.Arguments, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(answer => answer.Arguments.Length)
                    .Select(answer => answer.Result)
                    .FirstOrDefault() ?? new ProcessResult(0, "", "");
            }
        }

        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            onLine?.Invoke(line.TrimEnd('\r'));
        }

        return Task.FromResult(result);
    }

    public Task<ProcessResult> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _calls.Add(new CommandCall(program, [.. arguments], Elevated: true));
        }

        var run = Elevated;
        return Task.FromResult(run is null
            ? new ProcessResult(ICommandRunner.DeclinedExitCode, "", T("Administratorrechte abgelehnt.", "Administrator rights declined."))
            : run(program, arguments));
    }

    private static string NameOf(string program)
    {
        var name = program.Trim();
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}

