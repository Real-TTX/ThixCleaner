using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;

namespace ThixCleaner;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup.
    /// The application ends through "Beenden" (tray / menu bar) – when its window closes only with "Anwendung ins Tray minimieren" off
    /// (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // A restart (the language of the settings): wait until the old process has ended, so this one is the first instance.
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // The elevated helper run (docs/DESIGN.md › Elevation): executes the job of the normal process, writes its result and ends – no window.
        var job = Array.IndexOf(args, ElevationService.JobArgument);
        if (job >= 0)
        {
            ProblemReports.Install(showMessageBox: false);
            // its messages (the items of the run) follow the language of the system: the helper reads no settings, it may run as another account
            MatDesktop.MatLanguage.Apply(null);
            return job + 2 < args.Length ? ElevationService.ExecuteJobFile(args[job + 1], args[job + 2]) : 2;
        }

        // First of all: no error ends ThixCleaner without a report (and on Windows a message box). The command line has its own: stderr, its log,
        // exit code 1 – never the window's problem report.
        var isSnapshot = args.Contains(Snapshot.Argument);
        var isCommandLine = CleanCommand.IsRequested(args);
        if (isCommandLine)
        {
            CleanCommand.InstallCrashHandling(args, CleanCommand.ConsoleError);
        }
        else
        {
            ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);
        }

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "thixcleaner-snapshot" : "thixcleaner-self-test", Guid.NewGuid().ToString("N")));
        }
        else if (Machine.DemoRequested() is { } demo && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.DataDirectoryVariable)))
        {
            // THIXCLEANER_DEMO: the demo computer with a data folder of its own (its history never mixes with the real one). The demo lives in
            // memory, so its history starts fresh with it: the folder of the last demo goes (unless a demo still runs and holds it).
            var folder = Path.Combine(Path.GetTempPath(), demo == OsPlatform.MacOS ? "thixcleaner-demo-mac" : "thixcleaner-demo-windows");
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, folder);
        }

        // "--clean [profile]" and "--health-check": the cleaning without a window (on the demo computer with THIXCLEANER_DEMO)
        if (isCommandLine)
        {
            var output = CleanCommand.ConsoleOutput();
            var error = CleanCommand.ConsoleError();
            if (Machine.DemoRequested() is { } demoMachine)
            {
                Machine.UseDemo(demoMachine);
            }

            // German or English as the window (the setting Language, else the system)
            MatDesktop.MatLanguage.Apply(SettingsService.Get().Language);

            // Ctrl+C ends the run as "Abgebrochen" with what it did (exit code 3), never in the middle of a file
            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, press) =>
            {
                press.Cancel = true;
                cancel.Cancel();
            };
            return CleanCommand.Run(args, output, error, cancel.Token);
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off: an ordinary app in the Dock. The menu of the program has its own items in German (ausblenden, beenden …: MatAppMenu reads
            // DisableDefaultApplicationMenuItems; no UseMatAppMenu, whose options would replace these).
            .With(new MacOSPlatformOptions { ShowInDock = !ThixCleaner.Core.Business.SettingsService.Get().MinimizeToTray, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
