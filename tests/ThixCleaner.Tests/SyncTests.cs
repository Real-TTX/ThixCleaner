using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The connection to MatCloud's general sync against <see cref="FakeCloud"/>: the sign-in with a password, in the browser and from the
/// hand-over of ThixLauncher, as the app "clean"; the sync round that applies what it knows and leaves the rest; signing out. The rows of the
/// features (profiles, exclusions, cookies, runs) add their tests of two computers when they come.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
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
        if (!MatCloud.Contract.CloudApps.IsKnown(AppInfo.CloudAppId))
        {
            // the copied contract (1.11.0) does not know "clean" yet: there is no hand-over, and asking for one at the start never throws
            Assert.Null(await SyncService.ConnectFromLauncherAsync());
            Assert.False(SettingsService.Get().Cloud.IsConnected);
            return;
        }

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
