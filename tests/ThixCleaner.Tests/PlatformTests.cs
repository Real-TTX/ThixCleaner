using Microsoft.Win32;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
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

        // An update keeps the shortcuts as they are; a given option changes it.
        InstallService.Install(source, null, _ => { });
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.False(AutostartService.IsEnabled());
        InstallService.Install(source, new InstallChoices(Autostart: true, AutomaticUpdates: false), _ => { });
        Assert.True(AutostartService.IsEnabled());
        Assert.False(SettingsService.Get().InstallUpdatesAutomatically);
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

        InstallerOptions.UseConfigForTests(InstallerOptions.Config with { DesktopShortcut = null });
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes"]));
    }

    [Fact]
    public void The_embedded_installer_json_is_what_the_manifest_publishes()
    {
        var config = InstallerOptions.Config;
        Assert.NotNull(config.Autostart);
        Assert.NotNull(config.DesktopShortcut);
        Assert.NotNull(config.AutomaticUpdates);
        Assert.Empty(config.FileTypes);
        Assert.Equal((true, true, true), (InstallerOptions.Defaults.DesktopShortcut, InstallerOptions.Defaults.Autostart, InstallerOptions.Defaults.AutomaticUpdates));
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = ThixCleaner.Setup.ThixCleanerSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = true, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, true, true), ThixCleaner.Setup.ThixCleanerSetup.Choices(options));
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
}
