using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>
/// "ThixCleaner.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could
/// break silently: JSON of settings, sync and update manifest, SQLite (the store), a revert with journal.json, a profile run whose administrator
/// part goes as a real job file with its SHA-256 through the elevated helper (in process on the demo) and back, the command line
/// (--health-check), the protected token store, Windows shortcuts (COM) and every window of the app with its bindings. It runs in a fresh temporary data folder (Program sets it) on the demo computer in memory (the backup and
/// revert check works there), never touches the user's data or this computer, runs no program, writes a report and ends with exit code 0 (all
/// passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the self test looks for German words, whatever the language of the machine
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"ThixCleaner {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;
        TokenStore.UseMemoryForTests(true);
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        // the self test cleans and reverts – on the demo computer in memory, never on this one
        Core.Machines.Machine.UseDemo();

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { CheckForUpdates = false, Theme = ThemeChoice.Dark });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { CheckForUpdates: false, Theme: ThemeChoice.Dark }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixCleanerSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixCleanerSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixCleanerSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "profiles", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            return Task.FromResult("");
        });

        await Check("store (SQLite: profiles, exclusions, cookies, runs with items)", () =>
        {
            SampleData.Create();
            Ensure(ProfileService.List().Count >= 3 && ExclusionService.List().Count >= 3 && CookieKeepService.List().Count >= 4, "samples missing");
            var runs = HistoryService.Runs(new RunQuery()).Runs;
            Ensure(runs.Count >= 5 && runs.Any(run => run.IsRemote), "the history of the demo is missing");
            Ensure(HistoryService.Items(runs.First(run => !run.IsRemote).Id).Count > 0, "items of a run not read back");
            Ensure(CleanerStore.SchemaVersion() > 0 && File.Exists(AppPaths.DatabaseFile), "cleaner.db not created");
            return Task.FromResult($"schema {CleanerStore.SchemaVersion()}, {runs.Count} runs");
        });

        await Check("backup and revert (demo computer in memory, journal.json)", () =>
        {
            var run = HistoryService.LastRevertibleRun() ?? throw new InvalidOperationException("no run to revert");
            Ensure(BackupService.ReadJournal(BackupService.FolderOf(run)!) is { Items.Count: > 0 }, "journal.json not read back");
            var result = RevertService.RevertRun(run.Id);
            Ensure(result.Restored > 0 && result.Run.BackupState is BackupState.Restored or BackupState.PartlyRestored, "nothing restored");
            return Task.FromResult($"{result.Restored} items back");
        });

        await Check("profile run with the elevated helper (job JSON + sha256) and its revert", async () =>
        {
            // the administrator cleaners and the recycle bin / Trash of this system: one elevated job (on the demo the helper runs in this process,
            // with the real job file, its hash and its result file), RecycleBinItemData, then the way back through the helper too
            var platform = Core.Machines.Machine.Platform;
            var chosen = CleanerCatalog.For(platform).Where(cleaner => cleaner.RequiresAdmin || cleaner.Action == CleanerAction.RecycleBin).Select(cleaner => cleaner.Id).ToList();
            var profile = ProfileService.Create(new ProfileInput { Name = "Selbsttest", SelectedCleanerIds = chosen });
            var result = await CleanService.RunProfileAsync(profile, RunTrigger.Manual, quiet: false);
            var folder = BackupService.FolderOf(result.Run)!;
            Ensure(result.Items.Count > 0 && RevertService.CanRevert(result.Run), "the profile run removed nothing revertible");
            Ensure(Core.Machines.Machine.Files.List(Core.Machines.MachinePath.Combine(folder, "jobs")).Any(file => file.Name.EndsWith(".result.json", StringComparison.Ordinal)),
                "the elevated helper wrote no result");
            Ensure(result.Items.Any(item => CleanerCatalog.Find(item.CleanerId) is { RequiresAdmin: true } && item.Outcome == RunItemOutcome.Removed),
                "no item of the elevated helper was merged");
            var revert = await RunRevert.AllAsync(result.Run.Id, CancellationToken.None);
            Ensure(revert.Restored > 0 && revert.NeedsAdmin.Count == 0, "the run did not go back");
            return $"{result.Items.Count} items, {revert.Restored} back";
        });

        await Check("command line (--health-check)", () =>
        {
            var output = new StringWriter();
            var code = CleanCommand.Run(["--health-check"], output);
            var text = output.ToString();
            Ensure(code == 0, $"exit code {code}");
            Ensure(new[] { "Datenschutz", "Speicherplatz", "Geschwindigkeit", "Sicherheit" }.All(area => text.Contains(area, StringComparison.Ordinal)),
                "the four areas are missing");
            return Task.FromResult("");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            TokenStore.UseMemoryForTests(false);
            try
            {
                var stored = TokenStore.Save("self-test", "geheim");
                Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
                TokenStore.Delete("self-test");
            }
            finally
            {
                TokenStore.UseMemoryForTests(true);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixCleaner.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            foreach (var section in MainWindow.MenuSections.Append(Section.Settings))
            {
                window.Show(section);
                await Settle();
                Ensure(window.CurrentSection == section && window.CurrentPage is not null, $"{section} not shown");
            }

            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixCleanerSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return $"{MainWindow.MenuSections.Count + 1} sections";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        CleanerStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
