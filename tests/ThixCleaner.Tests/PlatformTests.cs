using Avalonia.Headless.XUnit;
using Microsoft.Win32;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>Setup, autostart and updates. Nothing here touches the real program folder, registry values or LaunchAgents.</summary>
public sealed class PlatformTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            InstallService.UseLocationsForTests(null);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\ThixCleanerTests", throwOnMissingSubKey: false);
        }

        AutostartService.UseLaunchAgentFolderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        InstallerOptions.UseConfigForTests(null);
        _data.Dispose();
    }

    [Fact]
    public void The_setup_installs_into_the_program_folder_and_uninstalls_everything()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var program = Path.Combine(_data.Folder, "Programs", "ThixCleaner");
        var shortcuts = Path.Combine(_data.Folder, "StartMenu");
        InstallService.UseLocationsForTests(program, shortcuts, @"Software\ThixCleanerTests\Uninstall");
        var source = Path.Combine(_data.Folder, "Downloads", "ThixCleanerSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[1024 * 8]);

        AutostartService.UseInMemoryEntry(false);
        SettingsService.Update(settings => settings with { MinimizeToTray = false }); // the first install sets the default of installer.json
        var steps = new List<string>();
        InstallService.Install(source, new InstallChoices(DesktopShortcut: true, Autostart: false), steps.Add);

        Assert.True(File.Exists(InstallService.InstalledExecutable));
        Assert.True(File.Exists(InstallService.StartMenuShortcut));
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.True(InstallService.IsInstalled);
        Assert.Equal(AppInfo.Version, InstallService.InstalledVersion);
        Assert.Contains("Installation abgeschlossen", steps);
        Assert.False(AutostartService.IsEnabled());
        Assert.True(SettingsService.Get().InstallUpdatesAutomatically, "not given: the default of installer.json");
        Assert.True(SettingsService.Get().MinimizeToTray, "not given: the default of installer.json");
        Assert.Contains("Läuft nach dem Schließen im Tray weiter", steps);

        // An update keeps the shortcuts as they are; a given option changes it.
        InstallService.Install(source, null, _ => { });
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.False(AutostartService.IsEnabled());
        InstallService.Install(source, new InstallChoices(Autostart: true, AutomaticUpdates: false, MinimizeToTray: false), _ => { });
        Assert.True(AutostartService.IsEnabled());
        Assert.False(SettingsService.Get().InstallUpdatesAutomatically);
        Assert.False(SettingsService.Get().MinimizeToTray);
        Assert.False(InstallerOptions.Current().MinimizeToTray);
        InstallService.Install(source, null, _ => { });
        Assert.False(SettingsService.Get().MinimizeToTray, "an update keeps it");
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.Equal((true, true, false), (InstallerOptions.Current().DesktopShortcut, InstallerOptions.Current().Autostart, InstallerOptions.Current().AutomaticUpdates));

        var removeLater = InstallService.Uninstall(deleteUserData: false, _ => { });
        Assert.False(removeLater);
        Assert.False(InstallService.IsInstalled);
        Assert.False(File.Exists(InstallService.StartMenuShortcut));
        Assert.False(Directory.Exists(program));
        Assert.True(Directory.Exists(AppPaths.DataDirectory), "the history stays unless the user deletes it");
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void The_command_line_carries_the_install_options_and_refuses_what_it_does_not_know()
    {
        var request = InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=Nein", "--start"]);
        Assert.Equal(SetupAction.Install, request.Action);
        Assert.True(request.Start);
        Assert.Equal((true, false, false), (request.Choices.DesktopShortcut, request.Choices.Autostart, request.Choices.AutomaticUpdates));
        Assert.Null(request.Choices.FileTypes);
        Assert.Equal(["--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=no"], InstallerOptions.ToArguments(request.Choices));
        Assert.Equal(SetupAction.Update, InstallerOptions.Parse(["--update", "--autostart=yes"]).Action);
        Assert.True(InstallerOptions.Parse(["--configure", "--minimize-to-tray=yes"]).Choices.MinimizeToTray);
        Assert.False(InstallerOptions.Parse(["--quiet", "--minimize-to-tray=no"]).Choices.MinimizeToTray);
        Assert.Equal(["--minimize-to-tray=no"], InstallerOptions.ToArguments(new InstallChoices(MinimizeToTray: false)));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--minimize-to-tray=vielleicht"]));
        Assert.Empty(InstallerOptions.Parse(["--configure", "--file-types=none"]).Choices.FileTypes!);
        Assert.Empty(InstallerOptions.Parse(["--quiet", "--file-types=default"]).Choices.FileTypes!);
        Assert.Equal(SetupAction.Uninstall, InstallerOptions.Parse(["--uninstall", "--quiet"]).Action);

        // the start at sign-in ("--autostart" without a value) and the other arguments of the app are no setup
        Assert.Equal(SetupAction.None, InstallerOptions.Parse([AutostartService.StartupArgument]).Action);
        Assert.Equal(SetupAction.None, InstallerOptions.Parse(["--tray"]).Action);

        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--autostart=vielleicht"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--file-types=.txt"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--color=blue"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--tray", "--autostart=yes"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--uninstall", "--desktop-shortcut=no"]));

        InstallerOptions.UseConfigForTests(InstallerOptions.Config with { DesktopShortcut = null, MinimizeToTray = null });
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--minimize-to-tray=yes"]));
    }

    [Fact]
    public void The_embedded_installer_json_is_what_the_manifest_publishes()
    {
        var config = InstallerOptions.Config;
        Assert.NotNull(config.Autostart);
        Assert.NotNull(config.DesktopShortcut);
        Assert.NotNull(config.AutomaticUpdates);
        Assert.NotNull(config.MinimizeToTray);
        Assert.Empty(config.FileTypes);
        // the schedule runs in the process of ThixCleaner: autostart and into the tray by default (decided 13.12.2026)
        Assert.Equal((true, true, true), (InstallerOptions.Defaults.DesktopShortcut, InstallerOptions.Defaults.Autostart, InstallerOptions.Defaults.AutomaticUpdates));
        Assert.True(InstallerOptions.Defaults.MinimizeToTray);
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = ThixCleaner.Setup.ThixCleanerSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = true, ["tray"] = true, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, true, true, MinimizeToTray: true), ThixCleaner.Setup.ThixCleanerSetup.Choices(options));
    }

    [Fact]
    public void The_launch_agent_starts_thixcleaner_hidden_at_sign_in()
    {
        var plist = AutostartService.LaunchAgent("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner");
        Assert.Contains("<string>info.schmoldt.thixcleaner</string>", plist);
        Assert.Contains("<string>/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner</string>", plist);
        Assert.Contains($"<string>{AutostartService.StartupArgument}</string>", plist);
        Assert.Contains("<key>RunAtLoad</key>", plist);
    }

    [Fact]
    public void The_launch_agent_starts_the_app_only_while_it_is_there_and_is_repaired_after_a_move()
    {
        var plist = AutostartService.LaunchAgent("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner");
        Assert.Contains("<string>/bin/sh</string>", plist);
        Assert.Contains("rm -f", plist);
        Assert.Contains("<key>AssociatedBundleIdentifiers</key>", plist);
        Assert.Contains($"<string>{System.Security.SecurityElement.Escape(AutostartService.LaunchAgentFile)}</string>", plist);

        Assert.True(MacAppBundle.IsInstalledLocation("/Applications/ThixCleaner.app"));
        Assert.True(MacAppBundle.IsInstalledLocation("/Users/anna/Applications/ThixCleaner.app"));
        Assert.False(MacAppBundle.IsInstalledLocation("/Volumes/ThixCleaner/ThixCleaner.app"));
        Assert.False(MacAppBundle.IsInstalledLocation("/private/var/folders/x/T/AppTranslocation/1234/d/ThixCleaner.app"));

        // a LaunchAgent written for another place of the bundle is written again for the one that runs now
        AutostartService.UseLaunchAgentFolderForTests(_data.Folder);
        File.WriteAllText(AutostartService.LaunchAgentFile, AutostartService.LaunchAgent("/Users/anna/Downloads/ThixCleaner.app/Contents/MacOS/ThixCleaner"));
        AutostartService.RepairLaunchAgent("/Volumes/ThixCleaner/ThixCleaner.app/Contents/MacOS/ThixCleaner"); // the disk image: left as it is
        Assert.Contains("Downloads", File.ReadAllText(AutostartService.LaunchAgentFile));
        AutostartService.RepairLaunchAgent("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner");
        Assert.Equal(AutostartService.LaunchAgent("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner"), File.ReadAllText(AutostartService.LaunchAgentFile));
    }

    [Fact]
    public void A_failed_full_auto_update_is_not_tried_again_until_a_newer_version_or_after_twelve_hours()
    {
        AppInfo.Pin("0.1.40-20261201", "release", 40);
        try
        {
            var failed = new UpdateManifest("0.1.50-20261201", "release", 50, "ThixCleanerSetup.exe", "AB", DateTimeOffset.UtcNow);
            Assert.False(UpdateService.FailedBefore(failed));
            UpdateService.RememberAttempt(failed);

            // the old version came back: not again, no loop of downloads and restarts
            Assert.True(UpdateService.FailedBefore(failed));
            Assert.False(UpdateService.FailedBefore(failed with { BuildNumber = 51 }));
            AppClock.Pin(DateTimeOffset.Now.AddHours(13));
            Assert.False(UpdateService.FailedBefore(failed));
            AppClock.Pin(null);

            // the update worked: the build that runs now forgets the attempt
            AppInfo.Pin("0.1.50-20261201", "release", 50);
            Assert.False(UpdateService.FailedBefore(failed));
            AppInfo.Pin("0.1.40-20261201", "release", 40);
            Assert.False(UpdateService.FailedBefore(failed));
        }
        finally
        {
            AppInfo.Pin(null);
        }
    }

    [Fact]
    public void Autostart_on_macos_writes_and_removes_the_launch_agent()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        AutostartService.UseLaunchAgentFolderForTests(_data.Folder);
        AutostartService.Enable("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner");
        Assert.True(AutostartService.IsEnabled());
        AutostartService.Disable();
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void After_an_update_asked_for_in_the_window_the_window_comes_back_once()
    {
        Assert.False(UpdateService.TakeShowWindowAfterUpdate()); // an update in the background: the tray

        UpdateService.ShowWindowAfterUpdate();
        Assert.True(UpdateService.TakeShowWindowAfterUpdate());
        Assert.False(UpdateService.TakeShowWindowAfterUpdate()); // once: the next autostart stays in the tray

        // A marker left from long ago (an update that never ran) does not show the window.
        UpdateService.ShowWindowAfterUpdate();
        File.SetLastWriteTimeUtc(Directory.GetFiles(AppPaths.UpdateDirectory, "show-window-after-update").Single(), DateTime.UtcNow.AddHours(-1));
        Assert.False(UpdateService.TakeShowWindowAfterUpdate());
    }

    [Fact]
    public void Updates_only_come_from_the_own_channel_and_a_higher_build()
    {
        var manifest = new UpdateManifest("0.1.50-20261201", "release", 50, "ThixCleanerSetup.exe", "AB", DateTimeOffset.UtcNow,
            new Dictionary<string, UpdatePackage> { ["osx-arm64"] = new("ThixCleaner-macOS-arm64.zip", "CD") });

        Assert.True(UpdateService.IsNewer(manifest, "release", 49));
        Assert.False(UpdateService.IsNewer(manifest, "release", 50));
        Assert.False(UpdateService.IsNewer(manifest, "nightly", 1));
        Assert.Equal("ThixCleanerSetup.exe", UpdateService.PackageFor(manifest, "win-x64")!.File);
        Assert.Equal("ThixCleaner-macOS-arm64.zip", UpdateService.PackageFor(manifest, "osx-arm64")!.File);
        Assert.Null(UpdateService.PackageFor(manifest, "osx-x64"));
        Assert.True(UpdateService.IsSafeFileName("ThixCleanerSetup.exe"));
        Assert.True(UpdateService.IsSafeFileName("ThixCleaner-linux-x64.tar.gz"));
        Assert.False(UpdateService.IsSafeFileName("../evil.exe"));
        Assert.False(UpdateService.IsSafeFileName("setup.ps1"));
    }

    [Fact]
    public async Task A_local_build_or_the_policy_stops_updates()
    {
        // CI builds are release or nightly builds; a local build never updates itself.
        if (AppInfo.IsLocalBuild)
        {
            Assert.False(UpdateService.CanUpdate);
        }

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUpdates");
        Assert.False(UpdateService.CanUpdate);
        await Assert.ThrowsAsync<BusinessException>(() => UpdateService.CheckAsync());
    }

    [Fact]
    public void The_mac_update_script_swaps_the_bundle_and_restarts_in_the_menu_bar()
    {
        var script = MacAppBundle.ReplacementScript(42, "/Applications/ThixCleaner.app", "/tmp/new/ThixCleaner.app", "/tmp/update.log");
        Assert.Contains("while kill -0 42", script);
        Assert.Contains("BUNDLE='/Applications/ThixCleaner.app'", script);
        Assert.Contains("--args --tray", script);
        Assert.EndsWith("Applications" + Path.DirectorySeparatorChar + "ThixCleaner.app",
            MacAppBundle.BundleOf("/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner")!.Replace('/', Path.DirectorySeparatorChar));
        Assert.Null(MacAppBundle.BundleOf("/usr/local/bin/ThixCleaner"));
    }

    [AvaloniaFact]
    public async Task An_update_never_cuts_a_run_and_waits_for_the_window_and_the_schedule()
    {
        var now = DateTime.UtcNow;
        Assert.Equal(TimeSpan.FromMinutes(2), UpdateCoordinator.WaitBeforeInstall(busy: true, windowShown: false, DateTime.MinValue, now));
        Assert.Equal(TimeSpan.FromMinutes(10), UpdateCoordinator.WaitBeforeInstall(busy: false, windowShown: true, now.AddMinutes(-1), now));
        Assert.Null(UpdateCoordinator.WaitBeforeInstall(busy: false, windowShown: true, now.AddMinutes(-20), now));
        Assert.Null(UpdateCoordinator.WaitBeforeInstall(busy: false, windowShown: false, now, now));

        // a run in progress: busy until it completed; an install from the settings is refused before anything is downloaded
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        Assert.True(BackupService.HasActiveRuns);
        Assert.False(BackupService.WaitForActiveRuns(TimeSpan.FromMilliseconds(150)));
        var manifest = new UpdateManifest("0.1.50-20261201", "release", 50, "ThixCleanerSetup-50.1.exe", "AB", DateTimeOffset.UtcNow);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => UpdateCoordinator.InstallAsync(manifest));
        Assert.Contains("Reinigung oder Änderung", refused.Message, StringComparison.Ordinal);

        session.Complete();
        Assert.False(BackupService.HasActiveRuns);
        Assert.True(BackupService.WaitForActiveRuns(TimeSpan.Zero));
    }

    [Fact]
    public void A_run_the_program_ended_in_the_middle_of_keeps_what_the_elevated_helper_did_after_it()
    {
        // the program ended (an update, "Beenden") while the elevated helper still worked: its items lie only in the run's jobs folder
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var run = HistoryService.Get(session.RunId)!;
        var folder = BackupService.FolderOf(run)!;
        var helped = new RunItem
        {
            RunId = run.Id,
            Kind = RunItemKind.Files,
            CleanerId = "win.system.wintemp",
            Location = @"C:\Windows\Temp",
            BackupPath = "items/helper/Temp",
            Bytes = 5_000_000,
            FileCount = 12,
            Outcome = RunItemOutcome.Removed,
            BackedUp = true,
            Revertible = true,
        };
        var foreign = helped with { Id = Guid.NewGuid(), RunId = Guid.NewGuid(), Bytes = 1 }; // never an item of another run
        Machine.Files.WriteAllText(MachinePath.Combine(folder, "jobs", $"{Guid.NewGuid():N}.result.json"),
            System.Text.Json.JsonSerializer.Serialize(new ElevationResult { Completed = true, Items = [helped, foreign] }, CleanerStore.Json));
        Machine.Files.WriteAllText(MachinePath.Combine(folder, "jobs", $"{Guid.NewGuid():N}.json"), "{}"); // a job is no result

        BackupService.ForgetActiveRunsForTests(); // the process that ran it is gone
        BackupService.CloseInterruptedRuns();

        var closed = HistoryService.Get(run.Id)!;
        Assert.Equal(RunOutcome.Cancelled, closed.Outcome);
        Assert.Equal(5_000_000, closed.RemovedBytes);
        Assert.Equal(BackupState.Backed, closed.BackupState);
        Assert.Equal([helped.Id], HistoryService.Items(run.Id).Select(item => item.Id));
        Assert.Contains(helped.Id.ToString(), Machine.Files.ReadAllText(MachinePath.Combine(folder, "journal.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_mac_bundle_asks_for_system_events_and_keeps_its_permissions_with_a_stable_signature()
    {
        // CI can only see this in the script: without the purpose string macOS refuses the login items' Apple events (-1743) without asking
        var script = File.ReadAllText(Path.Combine(Repository.Root, "scripts", "package-macos.sh"));
        var plist = script[script.IndexOf("<plist", StringComparison.Ordinal)..script.IndexOf("</plist>", StringComparison.Ordinal)];
        Assert.Contains("<key>NSAppleEventsUsageDescription</key>", plist, StringComparison.Ordinal);
        Assert.Contains("„System Events“", plist, StringComparison.Ordinal);
        Assert.Contains("<key>NSRemovableVolumesUsageDescription</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>NSNetworkVolumesUsageDescription</key>", plist, StringComparison.Ordinal);

        // a certificate of our own keeps the designated requirement (and so Full Disk Access) from build to build; ad hoc only without one
        Assert.Contains("--sign \"$identity\" --identifier info.schmoldt.thixcleaner", script, StringComparison.Ordinal);
        Assert.Contains("*cdhash*", script, StringComparison.Ordinal);
        var workflow = File.ReadAllText(Path.Combine(Repository.Root, ".github", "workflows", "desktop.yml"));
        Assert.Contains("MAC_SIGN_IDENTITY: ${{ steps.signing.outputs.identity }}", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_branch_builds_and_only_main_and_dev_publish_packages_named_after_their_build()
    {
        var workflow = File.ReadAllText(Path.Combine(Repository.Root, ".github", "workflows", "desktop.yml"));
        Assert.Contains("branches: ['**']", workflow, StringComparison.Ordinal);
        Assert.Contains("(github.ref_name == 'main' || github.ref_name == 'dev') && needs.version.outputs.channel != 'local'", workflow, StringComparison.Ordinal);
        Assert.Contains("\"file\": \"ThixCleanerSetup-${id}.exe\"", workflow, StringComparison.Ordinal);
        Assert.Contains("\"file\": \"ThixCleaner-macOS-arm64-${id}.zip\"", workflow, StringComparison.Ordinal);
        Assert.Contains("gh release upload \"v${version}\" \"${files[@]}\" --clobber", workflow, StringComparison.Ordinal);
        // the manifest goes up after the packages it names
        Assert.True(workflow.IndexOf("gh release upload \"$tag\" \"channel/ThixCleanerSetup-${id}.exe\"", StringComparison.Ordinal)
                    < workflow.IndexOf("gh release upload \"$tag\" artifacts/thixcleaner-update.json --clobber", StringComparison.Ordinal));
    }

    [Fact]
    public void The_packages_of_earlier_updates_go_before_the_next_download()
    {
        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        foreach (var name in new[] { "ThixCleanerSetup.exe", "ThixCleanerSetup-41.1.exe", "ThixCleaner-macOS-arm64-42.1.zip", "show-window-after-update", "replace-app.sh" })
        {
            File.WriteAllText(Path.Combine(AppPaths.UpdateDirectory, name), "x");
        }

        UpdateService.RemoveOldPackages("ThixCleaner-macOS-arm64-42.1.zip");

        var left = Directory.GetFiles(AppPaths.UpdateDirectory).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new List<string> { "ThixCleaner-macOS-arm64-42.1.zip", "replace-app.sh", "show-window-after-update" }, left);
        Assert.True(UpdateService.IsSafeFileName("ThixCleanerSetup-43.2.exe"));
    }

    [Fact]
    public void A_rerun_of_an_older_run_neither_publishes_nor_deletes_what_the_manifest_names()
    {
        if (Bash() is not { } bash)
        {
            return; // no bash of its own on this computer (never the WSL one): CI has it on every runner
        }

        // the channel has build 52; a re-run of run 50 must not publish over it
        var newer = ChannelManifest("newer.json", 52, "52.1");
        Assert.Equal("52", RunChannelScript(bash, "", "published-build", newer));
        Assert.Equal("0", RunChannelScript(bash, "", "published-build", Path.Combine(_data.Folder, "none.json")));

        // a re-run of the newest build (50, attempt 2): its own packages and the manifest's stay, also when the others are newer by number
        var assets = string.Join('\n', Packages("50.2").Concat(Packages("51.1")).Concat(Packages("52.1"))
            .Concat(["ThixCleanerSetup.exe", "ThixCleaner-macOS-arm64.dmg", "thixcleaner-update.json"]));
        var live = ChannelManifest("live.json", 50, "50.2");
        var obsolete = RunChannelScript(bash, assets, "cleanup", live, "50.2").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.All(Packages("50.2"), name => Assert.DoesNotContain(name, obsolete));
        Assert.All(Packages("52.1"), name => Assert.DoesNotContain(name, obsolete)); // the newest other build
        Assert.Equal(Packages("51.1").Order(), obsolete.Order());

        // the manifest in the release names an older build than this run (another run won meanwhile): its files stay too
        var other = ChannelManifest("other.json", 51, "51.1");
        obsolete = RunChannelScript(bash, assets, "cleanup", other, "52.1").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(Packages("51.1"), name => Assert.DoesNotContain(name, obsolete));
        Assert.All(Packages("52.1"), name => Assert.DoesNotContain(name, obsolete));
        Assert.Equal(Packages("50.2").Order(), obsolete.Order());

        // a normal run: this build and the one before stay, the fixed names are never touched
        obsolete = RunChannelScript(bash, assets, "cleanup", newer, "52.1").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Packages("50.2").Order(), obsolete.Order());

        // no manifest to compare with: nothing goes
        Assert.Equal("", RunChannelScript(bash, assets, "cleanup", Path.Combine(_data.Folder, "none.json"), "52.1"));
    }

    /// <summary>The packages of one build in the channel: the ones the manifest names and the disk images the store on thixapps.de links.</summary>
    private static string[] Packages(string id) =>
    [
        $"ThixCleanerSetup-{id}.exe", $"ThixCleaner-macOS-arm64-{id}.zip", $"ThixCleaner-macOS-x64-{id}.zip",
        $"ThixCleaner-macOS-arm64-{id}.dmg", $"ThixCleaner-macOS-x64-{id}.dmg",
    ];

    /// <summary>A manifest as the CI writes it (the heredoc of "Write update manifest").</summary>
    private string ChannelManifest(string name, int build, string id)
    {
        var path = Path.Combine(_data.Folder, name);
        File.WriteAllText(path, $$"""
            {
              "version": "nightly-{{build}}-20261202",
              "channel": "nightly",
              "buildNumber": {{build}},
              "setup": "ThixCleanerSetup-{{id}}.exe",
              "sha256": "00",
              "installer": { "autostart": { "default": true }, "fileTypes": [] },
              "packages": {
                "win-x64": { "file": "ThixCleanerSetup-{{id}}.exe", "sha256": "00" },
                "osx-arm64": { "file": "ThixCleaner-macOS-arm64-{{id}}.zip", "sha256": "00" },
                "osx-x64": { "file": "ThixCleaner-macOS-x64-{{id}}.zip", "sha256": "00" }
              }
            }
            """.Replace("\r\n", "\n"));
        return path;
    }

    /// <summary>A bash of its own: Git's on Windows (never System32\bash.exe, which is WSL), /bin/bash elsewhere.</summary>
    private static string? Bash()
    {
        var candidate = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
            : "/bin/bash";
        return File.Exists(candidate) ? candidate : null;
    }

    private static string RunChannelScript(string bash, string input, params string[] arguments)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo(bash)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(Path.Combine(Repository.Root, "scripts", "update-channel.sh").Replace('\\', '/'));
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument.Replace('\\', '/'));
        }

        using var process = System.Diagnostics.Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.Write(input + "\n");
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // the script had its answer without reading the input, and was gone already
        }

        Assert.True(process.WaitForExit(30_000), "the channel script did not end");
        Assert.True(process.ExitCode == 0, $"the channel script failed ({process.ExitCode}): {errors.Result}");
        return output.Result.Replace("\r\n", "\n").Trim();
    }
}
