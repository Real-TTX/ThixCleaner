using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>Linux: its folders, what it never touches, and what its cleaners find (a computer in memory).</summary>
public sealed class LinuxTests : IDisposable
{
    private readonly TestData _data = new();

    public LinuxTests() => Machine.Use(MachineContext.InMemory(OsPlatform.Linux));

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    [Fact]
    public void The_folders_follow_the_rules_of_the_desktops()
    {
        Assert.Equal("/home/anna/.cache", Machine.Paths[KnownFolder.LibraryCaches]);
        Assert.Equal("/home/anna/.local/share/Trash/files", Machine.Paths[KnownFolder.Trash]);
        var own = KnownPaths.LinuxLayout("/home/anna", name => name switch { "XDG_CACHE_HOME" => "/fast/cache", "XDG_CONFIG_HOME" => "relative", _ => null });
        Assert.Equal("/fast/cache", own[KnownFolder.LibraryCaches]);
        Assert.Equal("/home/anna/.config", own[KnownFolder.Preferences]); // a relative folder does not count
    }

    [Theory]
    [InlineData("/usr/lib/a.so")]
    [InlineData("/etc/fstab")]
    [InlineData("/boot/vmlinuz")]
    [InlineData("/proc/1/mem")]
    [InlineData("/lib/x")]
    [InlineData("/snap/firefox/1")]
    [InlineData("/run/user/1000/bus")]
    public void Folders_of_the_system_are_never_changed(string path) => Assert.NotNull(SafetyGuard.ProtectionOf(path));

    [Theory]
    [InlineData("/home/anna/.cache/app/a")]
    [InlineData("/run/media/anna/STICK/a.txt")]
    [InlineData("/mnt/data/a.txt")]
    public void Folders_of_the_person_are_not_protected(string path) => Assert.Null(SafetyGuard.ProtectionOf(path));

    [Fact]
    public void Every_cleaner_of_Linux_has_a_rule_for_it()
    {
        var cleaners = CleanerCatalog.Tree(OsPlatform.Linux).SelectMany(category => category.Groups).SelectMany(group => group.Cleaners).ToList();
        Assert.NotEmpty(cleaners);
        Assert.All(cleaners, cleaner => Assert.Contains(cleaner.Rules, rule => rule.Platform is null or OsPlatform.Linux));
        Assert.DoesNotContain(cleaners, cleaner => cleaner.Id.StartsWith("windows.", StringComparison.Ordinal) || cleaner.Id.StartsWith("mac.", StringComparison.Ordinal));
    }

    [Fact]
    public void The_overview_promises_only_what_the_health_check_looks_at_here()
    {
        Assert.Contains("Speicherplatz", Pages.OverviewPage.Intro, StringComparison.Ordinal);
        Assert.DoesNotContain("Geschwindigkeit", Pages.OverviewPage.Intro, StringComparison.Ordinal);
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        Assert.Contains("Geschwindigkeit", Pages.OverviewPage.Intro, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Old_caches_go_new_ones_stay_and_the_trash_comes_back_with_where_it_was()
    {
        var old = DateTimeOffset.Now.AddDays(-60);
        Files.AddFile("/home/anna/.cache/app/old.bin", 100, old);
        Files.AddFile("/home/anna/.cache/app/new.bin", 100, DateTimeOffset.Now);
        Files.AddFile("/home/anna/Dokumente/brief.odt", 100, old);
        Files.AddFile("/home/anna/.local/share/Trash/files/alt.txt", 10, old);
        Files.WriteAllText("/home/anna/.local/share/Trash/info/alt.txt.trashinfo", "[Trash Info]\nPath=/home/anna/Dokumente/alt%20neu.txt\nDeletionDate=2026-01-01T10:00:00\n");

        var scan = ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("linux.system.caches")!, CleanerCatalog.ById("linux.system.trash")!] });
        Assert.Equal(1, scan.Find("linux.system.caches")!.Files);
        var trash = Assert.Single(scan.Find("linux.system.trash")!.Locations);
        Assert.Equal("/home/anna/Dokumente/alt neu.txt", trash.OriginalPath);

        var result = await CleanService.CleanAsync(scan);
        Assert.False(Files.FileExists("/home/anna/.cache/app/old.bin"));
        Assert.True(Files.FileExists("/home/anna/.cache/app/new.bin"));
        Assert.True(Files.FileExists("/home/anna/Dokumente/brief.odt"));
        Assert.False(Files.FileExists("/home/anna/.local/share/Trash/files/alt.txt"));
        Assert.False(Files.FileExists("/home/anna/.local/share/Trash/info/alt.txt.trashinfo"));
        Assert.DoesNotContain(result.Items, item => item.Outcome == RunItemOutcome.Failed);
    }
}
