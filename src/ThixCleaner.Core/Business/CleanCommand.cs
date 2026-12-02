using System.Runtime.InteropServices;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The command line of the cleaning (docs/DESIGN.md › Command line), headless, before any window:
///  - "ThixCleaner --clean [profile]" cleans with the profile (default: the one of this device, "Standard") – without a prompt: what needs
///    administrator rights is skipped unless the program runs with them. Exit code 0 done, 1 with errors, 2 wrong arguments / unknown profile,
///    3 cancelled, 4 busy (another run or revert of ThixCleaner is in progress – nothing was cleaned; a task tries again at its next time).
///  - "ThixCleaner --health-check" prints the four areas of the health check (nothing is changed). Exit code 0.
/// Program.Main hands the arguments here (THIXCLEANER_DEMO works on the demo computer).
///
/// An unexpected error is the command line's own (<see cref="ReportCrash"/>, also for an error on another thread: <see cref="InstallCrashHandling"/>):
/// it goes to stderr and into the log of the command line in the data folder (logs/command-line-yyyyMMdd.log; a run that was cleaning writes it into
/// its protocol and ends "mit Fehlern"), the exit code is 1 – never the window's problem report, which would show it at the next start of the window.
/// </summary>
public static class CleanCommand
{
    public const string CleanArgument = "--clean";

    public const string HealthCheckArgument = "--health-check";

    /// <summary>The exit code of an error (also an unexpected one).</summary>
    public const int ErrorExitCode = 1;

    /// <summary>The exit code when another run or revert of ThixCleaner is in progress (the window, the tray, another "--clean"): nothing was cleaned.</summary>
    public const int BusyExitCode = 4;

    private static int _crashHandling;

    public static bool IsRequested(IReadOnlyList<string> args) => args.Contains(CleanArgument) || args.Contains(HealthCheckArgument);

    /// <summary>Runs the command and writes what happened to <paramref name="output"/>; the exit code comes back. Errors go to <paramref name="output"/>.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter output, CancellationToken cancellationToken = default) => Run(args, output, output, cancellationToken);

    /// <summary>Runs the command: what happened to <paramref name="output"/>, an unexpected error to <paramref name="error"/> (stderr); the exit code comes back.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        try
        {
            return args.Contains(HealthCheckArgument) ? HealthCheck(output, cancellationToken) : Clean(args, output, cancellationToken);
        }
        catch (BusinessException exception)
        {
            output.WriteLine(exception.Message);
            return 2;
        }
        catch (OperationCanceledException)
        {
            output.WriteLine("Abgebrochen.");
            return 3;
        }
        catch (Exception exception)
        {
            return ReportCrash(exception, args, error);
        }
    }

    /// <summary>
    /// From now on an error on any thread of the command line ends it like <see cref="ReportCrash"/> (stderr, the log of the command line, exit code 1)
    /// – instead of the window's problem report. Program.Main calls it first for "--clean" and "--health-check".
    /// </summary>
    public static void InstallCrashHandling(IReadOnlyList<string> args, Func<TextWriter> error)
    {
        if (Interlocked.Exchange(ref _crashHandling, 1) == 1)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var exception = e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString() ?? "unknown error");
            Environment.Exit(ReportCrash(exception, args, error()));
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task error (command line)", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>
    /// An unexpected error of the command line: the message to <paramref name="error"/>, the whole error (with its stack) into the log of the command
    /// line and the app's log; the exit code is <see cref="ErrorExitCode"/>.
    /// </summary>
    public static int ReportCrash(Exception exception, IReadOnlyList<string> args, TextWriter error)
    {
        Log.Error($"The command line ({string.Join(' ', args)}) ended by an unexpected error", exception);
        var logFile = ProblemReports.WriteCommandLineError(exception, $"{string.Join(' ', args)} – Exit-Code {ErrorExitCode}");
        try
        {
            error.WriteLine($"Unerwarteter Fehler: {exception.GetType().Name}: {exception.Message.Trim()}");
            error.WriteLine(logFile is null ? "Der Fehler steht im Protokoll von ThixCleaner." : $"Die Einzelheiten stehen in {logFile}.");
            error.Flush();
        }
        catch (Exception writing) when (writing is IOException or ObjectDisposedException)
        {
            // stderr is gone (a closed pipe): the log keeps the error
        }

        return ErrorExitCode;
    }

    /// <summary>
    /// Where the command writes: on Windows the console it was started from (cmd, PowerShell; the program itself has none); into a file or a pipe
    /// as UTF-8 (the umlauts stay umlauts in a log), into a console in its own code page.
    /// </summary>
    public static TextWriter ConsoleOutput()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = AttachConsole(-1);
        }

        return Console.IsOutputRedirected
            ? new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true }
            : Console.Out;
    }

    /// <summary>Where the command writes its errors (stderr), the same way as <see cref="ConsoleOutput"/>: into a file or a pipe as UTF-8.</summary>
    public static TextWriter ConsoleError()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = AttachConsole(-1);
        }

        return Console.IsErrorRedirected
            ? new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true }
            : Console.Error;
    }

    private static int Clean(IReadOnlyList<string> args, TextWriter output, CancellationToken cancellationToken)
    {
        var index = args.ToList().IndexOf(CleanArgument);
        var name = index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? args[index + 1].Trim() : null;
        var profile = name is null
            ? ProfileService.ForThisDevice()
            : ProfileService.List().FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (profile is null)
        {
            output.WriteLine($"Das Profil „{name}“ gibt es nicht. Vorhanden: {string.Join(", ", ProfileService.List().Select(candidate => $"„{candidate.Name}“"))}.");
            return 2;
        }

        output.WriteLine($"ThixCleaner reinigt {Machine.ComputerName} mit dem Profil „{profile.Name}“ …");
        CleanResult result;
        try
        {
            // runs another start ended in the middle of are closed, expired backups released – before the new run (not while another run or revert
            // holds the lock of runs and reverts)
            BackupService.Housekeeping();
            if (BackupService.IsAnyRunActive())
            {
                // one run or revert at a time: the window, the tray or another "--clean" is at work now – no analysis for nothing
                output.WriteLine(RunBusyException.Text);
                return BusyExitCode;
            }

            result = CleanService.RunProfileAsync(profile, RunTrigger.CommandLine, quiet: true, cancellationToken).GetAwaiter().GetResult();
        }
        catch (RunBusyException exception)
        {
            // another run or revert began during the analysis: its lock decides, nothing was cleaned
            output.WriteLine(exception.Message);
            return BusyExitCode;
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // the profile was found: what fails now is an error of the clean (1), not of the arguments (2)
            Log.Error("The clean of the command line failed", exception);
            output.WriteLine($"Fehler: {exception.Message}");
            return 1;
        }

        var run = result.Run;
        output.WriteLine(run.Summary);
        if (run.HasBackup && run.BackupExpiresAt is { } expiry)
        {
            output.WriteLine($"{GermanText.Size(run.BackedUpBytes)} liegen bis {GermanText.Date(expiry)} in der Sicherung – rückgängig machen im Verlauf.");
        }

        foreach (var item in result.Items.Where(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed && item.Message != "Nichts zu entfernen."))
        {
            output.WriteLine($"  {(item.Outcome == RunItemOutcome.Failed ? "Fehlgeschlagen" : "Übersprungen")}: {item.Location} – {item.Message}");
        }

        return run.Outcome switch
        {
            RunOutcome.Completed => 0,
            RunOutcome.Cancelled => 3,
            _ => 1,
        };
    }

    private static int HealthCheck(TextWriter output, CancellationToken cancellationToken)
    {
        var report = HealthCheckService.Check(cancellationToken: cancellationToken);
        output.WriteLine($"Zustandsprüfung von {Machine.ComputerName} ({GermanText.Stamp(report.CheckedAt)}):");
        foreach (var section in report.Sections)
        {
            var title = section.Area switch
            {
                HealthArea.Privacy => "Datenschutz",
                HealthArea.Space => "Speicherplatz",
                HealthArea.Speed => "Geschwindigkeit",
                _ => "Sicherheit",
            };
            output.WriteLine($"  {title}: {section.Headline}{(section.Detail.Length > 0 ? " – " + section.Detail : "")}");
            foreach (var line in section.Lines)
            {
                output.WriteLine($"    {line}");
            }
        }

        output.WriteLine($"„Alles bereinigen“ (Profil „{report.ProfileName}“, nur Sicheres): {GermanText.Size(report.SafePart.TotalBytes)} – ThixCleaner {CleanArgument}");
        return 0;
    }

#pragma warning disable SYSLIB1054 // one call at start-up
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
#pragma warning restore SYSLIB1054
}
