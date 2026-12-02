using System.Text.Json;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The connection to MatCloud's general sync against <see cref="FakeCloud"/>: the sign-in with a password, in the browser and from the
/// hand-over of ThixLauncher, as the app "clean"; the sync round that applies what it knows and leaves the rest; signing out; two computers that
/// share their profiles, exclusions, cookies to keep and the summaries of their runs (never a path, never an item).
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP");
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
    }

    [Fact]
    public async Task Two_computers_share_profiles_exclusions_cookies_and_the_summaries_of_their_runs_but_never_a_path()
    {
        _anna.Use();
        var profile = ProfileService.Create(new ProfileInput
        {
            Name = "Abends",
            SelectedCleanerIds = ["browser.edge.cache"],
            Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(19, 0) },
        });
        var exclusion = ExclusionService.Create(new ExclusionInput("*.kdbx", ExclusionKind.Pattern, "Passwörter"));
        CookieKeepService.Create(new CookieKeepInput("github.com"));
        var annaRun = CleanSomething("a.tmp", "Abends");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // the cloud has the summary of the run: no backup folder, no item, no path
        var item = Assert.Single(_cloud.Live("runs"));
        Assert.Equal(annaRun.Id.ToString("D"), item.Key);
        Assert.DoesNotContain("Users", item.Data!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("a.tmp", item.Data!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(annaRun.BackupFolder, item.Data!, StringComparison.Ordinal);
        using (var json = JsonDocument.Parse(item.Data!))
        {
            Assert.Equal("", json.RootElement.GetProperty("backupFolder").GetString());
            Assert.Equal("ANNA-PC", json.RootElement.GetProperty("deviceName").GetString());
            Assert.Equal("Clean", json.RootElement.GetProperty("kind").GetString());
            Assert.False(json.RootElement.TryGetProperty("syncState", out _));
        }

        Assert.Single(_cloud.Live("profiles"), candidate => candidate.Key == profile.Id.ToString("D"));
        Assert.Single(_cloud.Live("exclusions"));
        Assert.Single(_cloud.Live("cookies"));

        // the laptop gets everything; Anna's run is a summary there: no items, not revertible
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(19, ProfileService.Get(profile.Id)!.Schedule.Time.Hour);
        Assert.Equal("Passwörter", Assert.Single(ExclusionService.List()).Note);
        Assert.Equal("github.com", Assert.Single(CookieKeepService.List()).Domain);
        var remote = HistoryService.Get(annaRun.Id)!;
        Assert.True(remote.IsRemote);
        Assert.Equal(("", "ANNA-PC", annaRun.RemovedBytes), (remote.BackupFolder, remote.DeviceName, remote.RemovedBytes));
        Assert.Empty(HistoryService.Items(annaRun.Id));
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(annaRun.Id));

        // changed and deleted on the laptop, a run of its own
        ProfileService.Update(profile.Id, ProfileInput.From(ProfileService.Get(profile.Id)!) with { Name = "Am Abend" });
        ExclusionService.Delete(exclusion.Id);
        var laptopRun = CleanSomething("b.tmp", "Am Abend");
        await _laptop.SyncAsync();
        Assert.Equal(2, _cloud.Live("runs").Count); // Anna's run did not go back up from the laptop

        await _anna.SyncAsync();
        Assert.Equal("Am Abend", ProfileService.Get(profile.Id)!.Name);
        Assert.Empty(ExclusionService.List());
        var own = HistoryService.Get(annaRun.Id)!;
        Assert.False(own.IsRemote);
        Assert.Equal(annaRun.BackupFolder, own.BackupFolder);
        Assert.Single(HistoryService.Items(annaRun.Id));
        Assert.True(HistoryService.Get(laptopRun.Id)!.IsRemote);
        Assert.Equal(["ANNA-PC", "LAPTOP"], HistoryService.Devices());
        Assert.Equal(laptopRun.Id, Assert.Single(HistoryService.Runs(new RunQuery { Local = false }).Runs).Id);

        // a revert on Anna's computer changes the state of the run; the laptop sees it, the run stays Anna's
        RevertService.RevertRun(annaRun.Id);
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Equal(BackupState.Restored, HistoryService.Get(annaRun.Id)!.BackupState);
        Assert.True(HistoryService.Get(annaRun.Id)!.IsRemote);
    }

    /// <summary>A small clean on the machine in memory (the device that is used now).</summary>
    private static CleanRun CleanSomething(string name, string profile)
    {
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        ((MemoryFileSystem)Machine.Files).AddFile(MachinePath.Combine(temp, name), 4096);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { ProfileName = profile });
        session.RemoveFile(MachinePath.Combine(temp, name), temp);
        return session.Complete();
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task Signing_in_with_a_password_connects_as_the_app_clean_and_keeps_the_token_protected()
    {
        await _anna.ConnectAsync();
        var cloud = SettingsService.Get().Cloud;
        Assert.True(cloud.IsConnected);
        Assert.Equal(FakeCloud.UserName, cloud.UserName);
        Assert.Equal("ANNA-PC", cloud.DeviceName);
        Assert.NotEmpty(cloud.ProtectedToken);
        Assert.Equal("clean", AppInfo.CloudAppId); // FakeCloud refuses every other app, as MatCloud does
        Assert.All(_cloud.UserAgents, agent => Assert.StartsWith("ThixCleaner/", agent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Signing_in_in_the_browser_waits_for_the_code_to_be_confirmed()
    {
        _anna.Use();
        var codes = new List<string>();
        var opened = new List<string>();
        var task = SyncService.ConnectInBrowserAsync(Server, "ANNA-PC", start => codes.Add(start.Code), opened.Add);
        while (codes.Count == 0)
        {
            await Task.Delay(10);
        }

        _cloud.Approve(codes[0]);
        Assert.True(await task);
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Single(opened);
        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task A_wrong_password_shows_at_its_field_and_the_policy_keeps_the_cloud_off()
    {
        _anna.Use();
        var error = await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, "falsch", "ANNA-PC"));
        Assert.Equal("Password", error.Field);
        var empty = await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(" ", FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
        Assert.Equal(nameof(CloudSettings.ServerUrl), empty.Field);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
        SyncService.Start();
        Assert.Equal(CloudState.Off, SyncService.Status.State);
        Assert.Equal("Durch Richtlinie deaktiviert", SyncService.Status.Message);
    }

    [Fact]
    public async Task A_round_takes_the_revision_of_the_account_and_leaves_collections_it_does_not_know()
    {
        // another device (a later version) has items this one does not know: they stay in the cloud, untouched, and nothing goes up
        var latest = _cloud.Put("profiles", Guid.NewGuid().ToString("D"), "{\"name\":\"Standard\"}");
        _cloud.Put("future", "x", "{}");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        Assert.Equal(_cloud.Revision, SettingsService.Get().Cloud.LastRevision);
        Assert.True(SettingsService.Get().Cloud.LastRevision > latest);
        Assert.Equal(2, _cloud.Items.Count);
        Assert.Empty(CleanerStore.Pending(10));
    }

    [Fact]
    public async Task The_sign_in_of_ThixLauncher_connects_once_and_is_used_up()
    {
        _anna.Use();
        Assert.True(MatCloud.Contract.CloudApps.IsKnown(AppInfo.CloudAppId));

        var pollToken = _cloud.LeaveHandoff("ANNA-PC");
        MatCloud.Contract.CloudHandoff.Write(AppInfo.CloudAppId,
            new MatCloud.Contract.DeviceHandoff(Server, pollToken, FakeCloud.UserName, DateTimeOffset.UtcNow.AddMinutes(10)));

        Assert.Equal(FakeCloud.DisplayName, await SyncService.ConnectFromLauncherAsync());
        SyncService.Stop();
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.False(MatCloud.Contract.CloudHandoff.Exists(AppInfo.CloudAppId));
    }

    [Fact]
    public async Task A_device_removed_in_the_cloud_is_signed_out_with_a_message()
    {
        await _anna.ConnectAsync();
        _cloud.RemoveAllDevices();
        SyncService.Start();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (SyncService.Status.State != CloudState.SignedOut && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20);
        }

        SyncService.Stop();
        Assert.Equal(CloudState.SignedOut, SyncService.Status.State);
        Assert.False(SettingsService.Get().Cloud.IsConnected);
        Assert.Equal(Server, SettingsService.Get().Cloud.ServerUrl); // the address stays for the next sign-in
    }

    [Fact]
    public void A_delete_made_while_a_push_reads_its_rows_still_goes_up_and_an_own_run_the_cloud_holds_newer_wins_next_time()
    {
        // the push listed the profile (live, pending); before it reads its data the person deletes it: the tombstone stays pending (it goes up)
        var profile = ProfileService.Create(new ProfileInput { Name = "Abend" });
        var pending = CleanerStore.Pending(100);
        Assert.Contains(pending, row => row.Id == profile.Id && !row.IsDeleted);
        ProfileService.Delete(profile.Id);
        var batch = SyncService.TakeBatch(pending);
        Assert.DoesNotContain(batch, entry => entry.Row.Id == profile.Id);
        Assert.Contains(CleanerStore.Pending(100), row => row.Id == profile.Id && row.IsDeleted);
        Assert.Equal(SyncState.Pending, CleanerStore.StateOf(EntityKind.Profile, profile.Id)!.Value.State);

        // a run of this device that the cloud holds with a later stamp (the clock of this device was ahead once): re-stamped after it, still pending
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var run = session.Complete();
        var later = run.UpdateDate.AddHours(2);
        CleanerSyncItems.Apply(new MatCloud.Contract.SyncItemDto { Collection = "runs", Key = run.Id.ToString("D"), Data = "{}", UpdatedAt = later });
        var state = CleanerStore.StateOf(EntityKind.Run, run.Id)!.Value;
        Assert.Equal(SyncState.Pending, state.State);
        Assert.True(state.Updated > later);
        Assert.False(CleanerStore.Find<CleanRun>(run.Id)!.IsRemote);
    }

    [Fact]
    public void The_token_goes_into_the_keychain_through_the_input_of_security_never_its_command_line()
    {
        var command = TokenStore.KeychainAddCommand("anna@https://cloud.example.test", "geheimes-token");
        Assert.DoesNotContain("geheimes-token", command, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(System.Text.Encoding.UTF8.GetBytes("geheimes-token")), command, StringComparison.Ordinal);
        Assert.Contains("-a \"anna@https://cloud.example.test\"", command, StringComparison.Ordinal);
        Assert.Equal("\"a\\\"b\\\\c\"", TokenStore.QuoteForSecurity("a\"b\\c"));
        // a line break would be a second command of "security -i": refused, and the message never names the value
        var refused = Assert.Throws<InvalidOperationException>(() => TokenStore.KeychainAddCommand("anna\ndelete-keychain", "x"));
        Assert.DoesNotContain("delete-keychain", refused.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => TokenStore.KeychainAddCommand("anna", "geheim\n"));
    }

    /// <summary>One computer: its own data folder and name. <see cref="Use"/> switches the process over to it.</summary>
    private sealed class Device(string folder, string name)
    {
        public void Use()
        {
            SyncService.Stop();
            CleanerStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
