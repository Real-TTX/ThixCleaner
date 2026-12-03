using System.Text.Json;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// "Tweaks" (docs/DESIGN.md › Tweaks): the catalog (exactly the vetted tweaks, a standard for every change, nothing SafetyGuard protects or that
/// lowers security, German texts), the states on a registry in memory and with <c>defaults</c> in memory, applying and setting back as one run with
/// one item per change and the way back through Verlauf (keys the tweak made go again, a newer value is never overwritten, the exact type of a
/// macOS value comes back), the backup modes, the policy DisableTweaks, managed and forged tweaks, HKLM through the in-process elevated helper and
/// its allow-list, a protected HKCU key never escalated, the restarts, the sync of the tweak sets between two computers, and both demo computers.
/// Nothing here touches this computer: every machine is in memory.
/// </summary>
public sealed class TweakTests : IDisposable
{
    private const string VersionKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string CurrentVersion = @"HKCU\Software\Microsoft\Windows\CurrentVersion";
    private const string Advanced = CurrentVersion + @"\Explorer\Advanced";
    private const string ContentDelivery = CurrentVersion + @"\ContentDeliveryManager";
    private const string ClassicMenu = @"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string ClassicMenuNew = @"HKCU\Software\Classes\CLSID\{51668040-5e31-4023-bbe3-149163bd80f1}";
    private const string ErrorReporting = @"HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting";
    private const string Server = "https://cloud.example.test";

    /// <summary>The ids that passed the vetting (the Windows ones that SafetyGuard allows: no Policies key, no HKU).</summary>
    private static readonly string[] VettedWindows =
    [
        "win.privacy.advertising-id", "win.privacy.tailored-experiences", "win.privacy.language-list", "win.privacy.app-launch-tracking",
        "win.privacy.settings-suggestions", "win.privacy.feedback-frequency", "win.privacy.inking-typing", "win.privacy.online-speech",
        "win.start.recommendations", "win.start.silent-app-installs", "win.tips.windows-tips", "win.tips.setup-nags", "win.tips.lock-screen",
        "win.explorer.file-extensions", "win.explorer.hidden-files", "win.explorer.open-this-pc", "win.explorer.compact-view", "win.explorer.full-path",
        "win.explorer.hide-gallery", "win.explorer.hide-home", "win.explorer.sync-provider-ads", "win.explorer.recent-files", "win.contextmenu.classic",
        "win.taskbar.align-left", "win.taskbar.task-view", "win.taskbar.end-task", "win.performance.startup-delay", "win.performance.menu-show-delay",
        "win.input.mouse-acceleration", "win.input.sticky-keys-shortcut",
    ];

    private static readonly string[] VettedMac =
    [
        "mac.finder.show-all-extensions", "mac.finder.show-hidden-files", "mac.finder.show-path-bar", "mac.finder.show-status-bar",
        "mac.finder.posix-path-in-title", "mac.finder.folders-first", "mac.finder.folders-first-on-desktop", "mac.finder.search-current-folder",
        "mac.finder.no-extension-change-warning", "mac.finder.no-ds-store-network", "mac.dock.hide-recents", "mac.dock.autohide-fast",
        "mac.dock.minimize-scale", "mac.dock.no-rearrange-spaces", "mac.screenshot.location-pictures", "mac.screenshot.no-shadow",
        "mac.screenshot.no-thumbnail", "mac.screenshot.format-jpg", "mac.privacy.siri-dictation-sharing-off", "mac.privacy.save-local-not-icloud",
        "mac.system.expand-save-panel", "mac.system.press-and-hold-off", "mac.system.click-wallpaper-no-desktop",
    ];

    /// <summary>A tweak of HKLM for the tests of the elevated helper (the vetted catalog has none: Windows' error reporting stays on).</summary>
    private static readonly TweakDefinition MachineTweak = new()
    {
        Id = "win.test.machine-value",
        Category = TweakCategory.Privacy,
        Name = "Ein Wert für alle Benutzer",
        Description = "Nur für die Tests des Hilfsprozesses mit Administratorrechten.",
        Platform = OsPlatform.Windows,
        Changes = [new RegistryChange { Place = ErrorReporting, Name = "Disabled", Applied = RegistryValue.DWord("Disabled", 1) }],
    };

    private readonly TestData _data = new();

    public TweakTests() => UseWindows();

    public void Dispose()
    {
        TweakCatalog.UseForTests(null);
        TweakService.ExplorerRestartWait = TimeSpan.FromSeconds(5);
        AppInfo.Pin(null);
        _data.Dispose();
    }

    private static MemoryRegistry Registry => (MemoryRegistry)Machine.Registry;

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    // ---- The catalog ----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_catalog_holds_exactly_the_vetted_tweaks_with_stable_ids_and_German_texts()
    {
        Assert.Equal(VettedWindows.Order(), TweakCatalog.For(OsPlatform.Windows).Select(tweak => tweak.Id).Order());
        Assert.Equal(VettedMac.Order(), TweakCatalog.For(OsPlatform.MacOS).Select(tweak => tweak.Id).Order());
        Assert.Equal(TweakCatalog.All.Count, TweakCatalog.All.Select(tweak => tweak.Id).Distinct().Count());
        foreach (var tweak in TweakCatalog.All)
        {
            Assert.StartsWith(tweak.Platform == OsPlatform.Windows ? "win." : "mac.", tweak.Id, StringComparison.Ordinal);
            Assert.Matches("^[a-z]+(\\.[a-z0-9-]+)+$", tweak.Id);
            Assert.Equal("tweak." + tweak.Id, tweak.CleanerId);
            Assert.Same(tweak, TweakCatalog.FromCleanerId(tweak.CleanerId));
            Assert.True(tweak.Name.Length is > 3 and < 60 && char.IsUpper(tweak.Name.TrimStart('„')[0]), tweak.Id);
            Assert.True(tweak.Description.Length > 30 && tweak.Description.EndsWith('.'), tweak.Id);
            // German quotes, never the straight ones; no English left in the texts
            foreach (var text in new[] { tweak.Name, tweak.Description, tweak.Note })
            {
                Assert.DoesNotContain("\"", text, StringComparison.Ordinal);
                Assert.DoesNotMatch("\\b(the|and|with|setting)\\b", text);
            }

            Assert.NotEmpty(tweak.Changes);
            Assert.NotEqual("", TweakCatalog.CategoryName(tweak.Category));
            var effects = tweak.Platform == OsPlatform.Windows
                ? new[] { TweakEffect.Immediately, TweakEffect.ExplorerRestart, TweakEffect.SignOut, TweakEffect.Restart }
                : [TweakEffect.Immediately, TweakEffect.FinderRestart, TweakEffect.DockRestart, TweakEffect.MenuBarRestart, TweakEffect.SignOut];
            Assert.Contains(tweak.Effect, effects);
        }

        Assert.Contains(TweakCatalog.All, tweak => tweak.Description.Contains('ä') || tweak.Description.Contains('ü') || tweak.Description.Contains('ö'));
        // the vetted 13 without the web search and the language list (today's browsers keep a list of their own: its effect is not shown)
        Assert.Equal(11, TweakCatalog.For(OsPlatform.Windows).Count(tweak => tweak.Recommended));
        // the tweaks only the community documents say that their effect is not guaranteed – on both systems
        Assert.All(new[] { "win.contextmenu.classic", "win.performance.startup-delay", "win.privacy.language-list", "mac.finder.posix-path-in-title" },
            id => Assert.True(TweakCatalog.ById(id)!.EffectUncertain, id));
        Assert.False(TweakCatalog.ById("mac.finder.folders-first-on-desktop")!.EffectUncertain); // Apple's own switch
        Assert.Null(TweakCatalog.ById("win.explorer.unknown"));
        Assert.Null(TweakCatalog.FromCleanerId("win.explorer.file-extensions"));
    }

    [Fact]
    public void Every_change_has_a_standard_that_differs_from_the_applied_value()
    {
        foreach (var tweak in TweakCatalog.All)
        {
            foreach (var change in tweak.Changes)
            {
                switch (change)
                {
                    case RegistryChange { KeyToRemove: { } top } key:
                        Assert.NotNull(key.Applied);
                        Assert.True(RegistryPath.IsAtOrInside(key.Place, top), tweak.Id);
                        break;
                    case RegistryChange { AnyIsDefault: true } any:
                        // a value the tweak only removes: "Standard" leaves whatever is there
                        Assert.Null(any.Applied);
                        break;
                    case RegistryChange value:
                        // absent both ways only for a value whose other data tell the sides apart (the feedback's period: 0 is applied, any other its own)
                        Assert.False(RegistrySnapshots.SameData(value.Applied, value.Default) && value.AlsoApplied.Count == 0, tweak.Id);
                        Assert.False(value.Applied is null && (value.Default is null || value.AbsentIsDefault) && value.AlsoApplied.Count == 0, tweak.Id);
                        Assert.DoesNotContain(value.AlsoDefault, standard => RegistrySnapshots.SameData(standard, value.Applied));
                        Assert.DoesNotContain(value.AlsoApplied, applied => RegistrySnapshots.SameData(applied, value.Default)
                                                                            || value.AlsoDefault.Any(standard => RegistrySnapshots.SameData(standard, applied)));
                        Assert.All(new[] { value.Applied, value.Default }.OfType<RegistryValue>(), data => Assert.Equal(value.Name, data.Name));
                        break;
                    case RegistryBitChange bits:
                        Assert.NotEqual(bits.AppliedHasBit, (bits.DefaultNumber & bits.Mask) != 0);
                        break;
                    case PreferenceChange preference:
                        // the screenshots' folder: a path of this Mac (its standard is "not set", the Desktop)
                        Assert.True(preference.Applied is not null || preference is { AppliedHomeFolder.Length: > 0, Default: null }, tweak.Id);
                        Assert.False(preference.Applied is not null && PreferenceValue.SameMeaning(preference.Applied, preference.Default), tweak.Id);
                        Assert.DoesNotContain(preference.AlsoDefault, standard => PreferenceValue.SameMeaning(standard, preference.Applied));
                        break;
                    default:
                        Assert.Fail($"{tweak.Id}: a change of an unknown kind");
                        break;
                }
            }
        }
    }

    [Fact]
    public void No_tweak_writes_what_SafetyGuard_protects_or_what_lowers_security()
    {
        string[] excludedWindows =
        [
            @"\Policies", "PolicyManager", @"\Search", "SearchSettings", "TaskbarDa", "SearchboxTaskbarMode", "ShellFeeds", "Winlogon", "EnableLUA",
            "Defender", "SmartScreen", "WindowsUpdate", "DataCollection", "GameDVR", "GameConfigStore", "Windows Error Reporting", "SoftLandingEnabled",
            "Start_TrackDocs", "ShowSuperHidden", "BingSearchEnabled",
        ];
        foreach (var tweak in TweakCatalog.For(OsPlatform.Windows))
        {
            foreach (var change in tweak.Changes)
            {
                Assert.True(change is RegistryChange or RegistryBitChange, tweak.Id);
                Assert.Equal("HKCU", RegistryPath.Hive(change.Place));
                Assert.Null(SafetyGuard.CheckRegistryValue(change.Place, change.Name));
                if (change is RegistryChange { KeyToRemove: { } top })
                {
                    Assert.Null(SafetyGuard.CheckRegistryKey(top));
                }

                Assert.DoesNotContain(excludedWindows, excluded => (change.Place + "\\" + change.Name).Contains(excluded, StringComparison.OrdinalIgnoreCase));
            }

            // a policy is only ever read, and only in a Policies or PolicyManager tree
            Assert.All(tweak.Policies, policy => Assert.True(policy.Place.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase)
                                                             || policy.Place.Contains("PolicyManager", StringComparison.OrdinalIgnoreCase)));
            Assert.False(tweak.RequiresAdmin, tweak.Id);
        }

        string[] deniedDomains = ["com.apple.LaunchServices", "com.apple.security", "com.apple.SoftwareUpdate", "com.apple.screensaver", "com.apple.TimeMachine",
            "com.apple.AdLib", "com.apple.frameworks.diskimages", "com.apple.CrashReporter", "com.apple.Safari", "com.apple.mail", "com.apple.universalaccess"];
        string[] deniedKeys = ["LSQuarantine", "DSDontWriteUSBStores", "WarnOnEmptyTrash", "FXRemoveOldTrashItems", "askForPassword", "AutomaticCheckEnabled",
            "PMPrintingExpandedStateForPrint", "allowApplePersonalizedAdvertising", "Search Queries Data Sharing Status"];
        foreach (var tweak in TweakCatalog.For(OsPlatform.MacOS))
        {
            foreach (var change in tweak.Changes.Cast<PreferenceChange>())
            {
                Assert.True(MacDefaults.IsValidDomain(change.Place) && MacDefaults.IsValidKey(change.Name), $"{tweak.Id}: {change.Place} {change.Name}");
                Assert.DoesNotContain(deniedDomains, denied => change.Place.StartsWith(denied, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(deniedKeys, denied => change.Name.Equals(denied, StringComparison.OrdinalIgnoreCase));
            }

            Assert.Empty(tweak.Policies);
            Assert.False(tweak.RequiresAdmin);
        }

        // what the arguments of defaults may never be: an option, a path, a shell's word
        Assert.False(MacDefaults.IsValidDomain("-g"));
        Assert.False(MacDefaults.IsValidDomain("/Library/Preferences/com.apple.TimeMachine"));
        Assert.False(MacDefaults.IsValidKey("-bool"));
        Assert.False(MacDefaults.IsValidKey("a;rm -rf ~"));
    }

    [Fact]
    public void The_elevated_helper_takes_exactly_the_HKLM_places_of_the_catalog_and_nothing_beside_them()
    {
        // the vetted catalog changes nothing below HKLM: the helper takes none of a tweak's places
        Assert.DoesNotContain(TweakCatalog.All, tweak => tweak.RequiresAdmin);
        Assert.False(TweakCatalog.IsElevatedPlace(ErrorReporting));
        Assert.False(TweakCatalog.IsElevatedPlace(Advanced));
        Assert.False(ElevationService.IsJobRegistryKey(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection"));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(Advanced, RegistryValue.DWord("HideFileExt", 0), ItemOptions.For("tweak.win.explorer.file-extensions"))));

        TweakCatalog.UseForTests([.. TweakCatalog.All, MachineTweak]);
        var options = ItemOptions.For(MachineTweak.CleanerId);
        Assert.True(TweakCatalog.IsElevatedPlace(ErrorReporting));
        Assert.True(ElevationService.IsJobRegistryKey(ErrorReporting));
        Assert.False(TweakCatalog.IsElevatedPlace(ErrorReporting + @"\Consent"));
        Assert.False(TweakCatalog.IsElevatedPlace(@"HKLM\SOFTWARE\Microsoft\Windows"));
        Assert.True(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 1), options)));
        Assert.True(TweakCatalog.AllowsElevated(JobOperation.RemoveRegistryValue(ErrorReporting, "Disabled", options))); // the standard: absent
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 7), options)));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.String("Disabled", "1"), options)));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("DontShowUI", 1), options)));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.RemoveRegistryKey(ErrorReporting, options)));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 1), ItemOptions.For("tweak.win.explorer.file-extensions"))));
        Assert.False(TweakCatalog.AllowsElevated(JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 1), ItemOptions.For("registry.apppaths"))));
    }

    [Fact]
    public void The_helper_refuses_a_forged_job_for_a_tweaks_place()
    {
        TweakCatalog.UseForTests([.. TweakCatalog.All, MachineTweak]);
        var options = ItemOptions.For(MachineTweak.CleanerId);
        Registry.IsElevated = true;
        var session = BackupService.BeginRun(new RunStart(RunKind.Tweak));
        var job = ElevationService.CreateJob(session,
        [
            JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 5), options), // data not in the catalog
            JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("DontShowUI", 1), options), // another value in the key
            JobOperation.SetRegistryValue(ErrorReporting + @"\Consent", RegistryValue.DWord("Disabled", 1), options), // another key
            JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 1), ItemOptions.For("tweak.win.explorer.file-extensions")),
            JobOperation.RemoveRegistryKey(ErrorReporting, options), // no key to remove
            JobOperation.SetRegistryValue(ErrorReporting, RegistryValue.DWord("Disabled", 1), options), // exactly the tweak
        ]);
        var result = ElevationService.Execute(job);
        Registry.IsElevated = false;
        session.Complete();

        Assert.Equal(5, result.Items.Count(item => item.Outcome == RunItemOutcome.Skipped));
        Assert.Single(result.Items, item => item.Outcome == RunItemOutcome.Removed);
        Assert.Equal(1, Registry.GetValue(ErrorReporting, "Disabled")!.Number);
        Assert.Null(Registry.GetValue(ErrorReporting, "DontShowUI"));
        Assert.False(Registry.KeyExists(ErrorReporting + @"\Consent"));
    }

    // ---- States ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_states_on_the_registry_in_memory_follow_the_catalog_and_their_precedence()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("LaunchTo", 2)); // the other standard value
        Registry.Seed(CurrentVersion + @"\Privacy", RegistryValue.DWord("TailoredExperiencesWithDiagnosticDataEnabled", 5)); // neither Windows' nor the tweak's
        Registry.Seed(ContentDelivery, RegistryValue.DWord("SubscribedContent-338393Enabled", 0));
        Registry.Seed(Advanced, RegistryValue.DWord("ShowTaskViewButton", 0));
        Registry.Seed(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", RegistryValue.DWord("HideTaskViewButton", 1));
        Registry.SeedUnreadable(Advanced, "Hidden");
        Registry.Seed(ClassicMenu + @"\InprocServer32", RegistryValue.String("", ""));

        var list = await TweakService.ListAsync();

        TweakEntry Entry(string id) => list.Entries.Single(entry => entry.Id == id);
        Assert.Equal(new Version(10, 0, 26100, 4349), list.SystemVersion);
        Assert.Equal(TweakCatalog.For(OsPlatform.Windows).Count, list.Entries.Count);
        Assert.True(Entry("win.explorer.file-extensions") is { State: TweakState.Default, CanApply: true, CanReset: false, IsRecommended: true });
        Assert.Equal(TweakState.Default, Entry("win.explorer.open-this-pc").State);
        Assert.True(Entry("win.privacy.tailored-experiences") is { State: TweakState.Unknown, CanApply: true, CanReset: true });
        Assert.Contains("Eigener Wert", Entry("win.privacy.tailored-experiences").Reason, StringComparison.Ordinal);
        Assert.Contains(": 5", Entry("win.privacy.tailored-experiences").Reason, StringComparison.Ordinal);
        Assert.Equal(TweakState.Partial, Entry("win.privacy.settings-suggestions").State);
        Assert.Equal("1 von 3 Änderungen angewendet.", Entry("win.privacy.settings-suggestions").Reason);
        Assert.True(Entry("win.taskbar.task-view") is { State: TweakState.Managed, CanApply: false, CanReset: false });
        Assert.Contains("HideTaskViewButton", Entry("win.taskbar.task-view").Reason, StringComparison.Ordinal);
        Assert.True(Entry("win.explorer.hidden-files") is { State: TweakState.Unknown, CanApply: false, CanReset: false });
        Assert.Contains("lässt sich nicht lesen", Entry("win.explorer.hidden-files").Reason, StringComparison.Ordinal);
        Assert.Equal(TweakState.Applied, Entry("win.contextmenu.classic").State);
        Assert.Single(Entry("win.contextmenu.classic").Changes); // this build does not register the second class
        Assert.True(Entry("win.explorer.hide-gallery") is { State: TweakState.NotAvailable, Reason: "Die „Galerie“ gibt es auf diesem Windows nicht." });
        Assert.Equal(TweakState.Default, Entry("win.privacy.feedback-frequency").State); // the period of its own is both: absent
        Assert.Equal(2, Entry("win.start.recommendations").Changes.Count); // the values of Windows 11
        Assert.Equal(2, Entry("win.performance.startup-delay").Changes.Count); // WaitForIdleState from 24H2
        Assert.Single(Entry("win.privacy.advertising-id").Changes); // the CPSS mirror only where its key is

        // the page: never what this system does not have
        Assert.Equal(list.Entries.Count(entry => entry.State == TweakState.NotAvailable), list.NotAvailable);
        Assert.DoesNotContain(TweakService.Query(list, new TweakQuery()), entry => entry.State == TweakState.NotAvailable);
    }

    [Fact]
    public async Task The_version_of_Windows_decides_what_is_available()
    {
        UseWindows("19045", 5000);
        var windows10 = await TweakService.ListAsync();
        Assert.Equal(TweakState.NotAvailable, windows10.Entries.Single(entry => entry.Id == "win.explorer.compact-view").State);
        Assert.Equal("Gibt es erst ab Windows 11.", windows10.Entries.Single(entry => entry.Id == "win.explorer.compact-view").Reason);
        var start = windows10.Entries.Single(entry => entry.Id == "win.start.recommendations");
        Assert.Equal(["SubscribedContent-338388Enabled", "SystemPaneSuggestionsEnabled"], start.Changes.Select(change => change.Change.Name));

        UseWindows("22631", 2000);
        Assert.Equal(TweakState.NotAvailable, (await TweakService.GetAsync("win.taskbar.end-task")).State);
        UseWindows("22631", 2715);
        Assert.Equal(TweakState.Default, (await TweakService.GetAsync("win.taskbar.end-task")).State);

        // a version that cannot be read: nothing is offered, the page says why
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        var unknown = await TweakService.ListAsync();
        Assert.All(unknown.Entries, entry => Assert.Equal(TweakState.NotAvailable, entry.State));
        Assert.Contains(unknown.Notes, note => note.Contains("Windows-Version", StringComparison.Ordinal));
        Assert.Null(unknown.SystemVersion);
        Assert.Equal("Windows 11 23H2 (Build 22631.2715)", TweakService.VersionName(new Version(10, 0, 22631, 2715), OsPlatform.Windows));
        Assert.Equal("macOS 14 Sonoma", TweakService.VersionName(new Version(14, 0), OsPlatform.MacOS));
    }

    // ---- Applying, the standard and the way back on Windows ----------------------------------------------------------------

    [Fact]
    public async Task Applying_is_one_run_with_one_item_per_change_and_Verlauf_puts_every_value_back()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Registry.Seed(ContentDelivery, RegistryValue.DWord("SubscribedContent-338393Enabled", 0));
        var plan = await TweakService.PlanAsync(["win.explorer.file-extensions", "win.privacy.settings-suggestions"], TweakSide.Applied);

        // only what is not at its target yet: the value already applied is left out
        Assert.Equal(3, plan.Steps.Count);
        Assert.DoesNotContain(plan.Steps, step => step.Name == "SubscribedContent-338393Enabled");
        var step = plan.Steps.Single(candidate => candidate.Name == "HideFileExt");
        Assert.Equal((Advanced, "1", "0", false), (step.Place, step.Before, step.After, step.NeedsAdmin));
        Assert.Equal("nicht gesetzt", plan.Steps.Single(candidate => candidate.Name == "SubscribedContent-353694Enabled").Before);
        Assert.Equal([TweakEffect.ExplorerRestart], plan.Effects);
        Assert.False(plan.NeedsAdmin || plan.IsFinal);
        Assert.Empty(plan.Skipped);

        var result = await TweakService.ApplyAsync(plan);

        Assert.True(result.Succeeded);
        Assert.Equal(RunKind.Tweak, result.Run.Kind);
        Assert.Equal("2 Tweaks angewendet", result.Run.Summary);
        Assert.DoesNotContain('\\', result.Run.Summary);
        Assert.Equal(3, result.Items.Count);
        Assert.All(result.Items, item => Assert.True(item is { Kind: RunItemKind.RegistryValue, Outcome: RunItemOutcome.Removed, Revertible: true, BackedUp: true, Bytes: 0 }));
        Assert.Equal(["tweak.win.explorer.file-extensions", "tweak.win.privacy.settings-suggestions"], result.Items.Select(item => item.CleanerId).Distinct().Order());
        var data = JsonSerializer.Deserialize<RegistryItemData>(result.Items.Single(item => item.CleanerId.EndsWith("file-extensions", StringComparison.Ordinal)).Data, CleanerStore.Json)!;
        Assert.Equal(("Dateiendungen anzeigen", 1L, 0L), (data.Name, data.Before!.Number!.Value, data.After!.Number!.Value));
        Assert.Contains("Wirkt nach einem Neustart des Explorers.", result.Items[0].Message, StringComparison.Ordinal);
        Assert.Equal([TweakEffect.ExplorerRestart], result.PendingEffects);
        Assert.Equal(0, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(0, Registry.GetValue(ContentDelivery, "SubscribedContent-353696Enabled")!.Number);
        var reg = TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(result.Run)!, "registry.reg"));
        Assert.Contains("\"HideFileExt\"=dword:00000001", reg, StringComparison.Ordinal);
        var list = await TweakService.ListAsync();
        Assert.Equal(TweakState.Applied, list.Entries.Single(entry => entry.Id == "win.explorer.file-extensions").State);
        Assert.Equal(TweakState.Applied, list.Entries.Single(entry => entry.Id == "win.privacy.settings-suggestions").State);
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(plan)); // nothing left to do

        var reverted = await TweakService.RevertAsync(result.Run.Id);

        Assert.Equal(3, reverted.Restored);
        Assert.Equal(BackupState.Restored, reverted.Run.BackupState);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Null(Registry.GetValue(ContentDelivery, "SubscribedContent-353694Enabled"));
        Assert.Equal(0, Registry.GetValue(ContentDelivery, "SubscribedContent-338393Enabled")!.Number);
        var history = Assert.Single(TweakService.HistoryOf("win.explorer.file-extensions"));
        Assert.Equal((TweakSide.Applied, RunItemOutcome.Restored, "Angewendet – rückgängig gemacht"), (history.Side, history.Outcome, history.Message));
        Assert.Empty(TweakService.HistoryOf("win.explorer.hidden-files"));
    }

    [Fact]
    public async Task Standard_writes_the_default_or_deletes_an_absent_default_and_both_go_back()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("Hidden", 1));
        Registry.Seed(Advanced, RegistryValue.DWord("LaunchTo", 1));
        Registry.Seed(@"HKCU\Control Panel\Desktop", RegistryValue.String("MenuShowDelay", "200"));

        var result = await TweakService.ResetAsync(["win.explorer.hidden-files", "win.explorer.open-this-pc", "win.performance.menu-show-delay"]);

        Assert.Equal("3 Tweaks auf Standard zurückgesetzt", result.Run.Summary);
        Assert.Equal(2, Registry.GetValue(Advanced, "Hidden")!.Number);
        Assert.Null(Registry.GetValue(Advanced, "LaunchTo"));
        Assert.Equal("400", Registry.GetValue(@"HKCU\Control Panel\Desktop", "MenuShowDelay")!.Text);
        Assert.All(result.Items, item => Assert.StartsWith("Auf Standard gesetzt", item.Message, StringComparison.Ordinal));
        Assert.Equal(TweakSide.Default, Assert.Single(TweakService.HistoryOf("win.explorer.open-this-pc")).Side);

        await TweakService.RevertAsync(result.Run.Id);

        Assert.Equal(1, Registry.GetValue(Advanced, "Hidden")!.Number);
        Assert.Equal(1, Registry.GetValue(Advanced, "LaunchTo")!.Number);
        Assert.Equal("200", Registry.GetValue(@"HKCU\Control Panel\Desktop", "MenuShowDelay")!.Text);
    }

    [Fact]
    public async Task The_classic_context_menu_makes_its_keys_and_the_way_back_removes_them_unless_something_was_written_since()
    {
        UseWindows("26200", 9974);
        Registry.SeedKey(@"HKCU\Software\Classes\CLSID");
        Registry.SeedKey(@"HKLM\SOFTWARE\Classes\CLSID\{51668040-5e31-4023-bbe3-149163bd80f1}\InprocServer32");

        var applied = await TweakService.ApplyAsync(["win.contextmenu.classic"]);

        Assert.Equal(2, applied.Items.Count);
        Assert.Equal("", Registry.GetValue(ClassicMenu + @"\InprocServer32", "")!.Text);
        Assert.Equal("", Registry.GetValue(ClassicMenuNew + @"\InprocServer32", "")!.Text);
        var data = applied.Items.Select(item => JsonSerializer.Deserialize<RegistryItemData>(item.Data, CleanerStore.Json)!).ToList();
        Assert.Equal([ClassicMenu, ClassicMenu + @"\InprocServer32"], data[0].CreatedKeys);
        Assert.Equal([ClassicMenuNew, ClassicMenuNew + @"\InprocServer32"], data[1].CreatedKeys);

        await TweakService.RevertAsync(applied.Run.Id);

        Assert.False(Registry.KeyExists(ClassicMenu));
        Assert.False(Registry.KeyExists(ClassicMenuNew));
        Assert.True(Registry.KeyExists(@"HKCU\Software\Classes\CLSID"));

        // another program wrote into the key since: our value goes, the key stays
        var again = await TweakService.ApplyAsync(["win.contextmenu.classic"]);
        Registry.Seed(ClassicMenu + @"\InprocServer32", RegistryValue.String("ThreadingModel", "Apartment"));
        var reverted = await TweakService.RevertAsync(again.Run.Id);
        Assert.Equal(2, reverted.Restored);
        Assert.Null(Registry.GetValue(ClassicMenu + @"\InprocServer32", ""));
        Assert.Equal("Apartment", Registry.GetValue(ClassicMenu + @"\InprocServer32", "ThreadingModel")!.Text);
        Assert.False(Registry.KeyExists(ClassicMenuNew));

        // our value itself was changed since: never overwritten, and final
        Registry.DeleteKey(ClassicMenu);
        var third = await TweakService.ApplyAsync(["win.contextmenu.classic"]);
        Registry.SetValue(ClassicMenu + @"\InprocServer32", RegistryValue.String("", @"C:\Tools\menu.dll"));
        var refused = await TweakService.RevertAsync(third.Run.Id);
        var item = refused.Items.Single(candidate => candidate.Location.StartsWith(ClassicMenu, StringComparison.OrdinalIgnoreCase));
        Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed, Revertible: false });
        Assert.StartsWith("Seit der Änderung verändert", item.Message, StringComparison.Ordinal);
        Assert.Equal(@"C:\Tools\menu.dll", Registry.GetValue(ClassicMenu + @"\InprocServer32", "")!.Text);
    }

    [Fact]
    public async Task Standard_of_the_classic_context_menu_removes_its_key_with_a_snapshot_that_comes_back()
    {
        Registry.Seed(ClassicMenu + @"\InprocServer32", RegistryValue.String("", ""));

        var reset = await TweakService.ResetAsync(["win.contextmenu.classic"]);

        var item = Assert.Single(reset.Items);
        Assert.Equal(RunItemKind.RegistryKey, item.Kind);
        Assert.False(Registry.KeyExists(ClassicMenu));
        Assert.Equal(TweakState.Default, (await TweakService.GetAsync("win.contextmenu.classic")).State);

        await TweakService.RevertAsync(reset.Run.Id);

        Assert.Equal("", Registry.GetValue(ClassicMenu + @"\InprocServer32", "")!.Text);
    }

    [Fact]
    public async Task Keys_a_tweak_made_for_several_values_go_again_whatever_value_goes_back_last()
    {
        const string serialize = CurrentVersion + @"\Explorer\Serialize";
        Registry.SeedKey(CurrentVersion + @"\Explorer");

        var applied = await TweakService.ApplyAsync(["win.performance.startup-delay"]);

        Assert.Equal(2, applied.Items.Count);
        Assert.All(applied.Items, item => Assert.Contains(serialize, JsonSerializer.Deserialize<RegistryItemData>(item.Data, CleanerStore.Json)!.CreatedKeys));
        Assert.Equal("„Autostart ohne Verzögerung“ angewendet", applied.Run.Summary);

        // only the second value goes back first – the key stays while the other value is in it, and goes with the last one
        RevertService.RevertItems(applied.Run.Id, [applied.Items[1].Id]);
        Assert.True(Registry.KeyExists(serialize));
        RevertService.RevertItems(applied.Run.Id, [applied.Items[0].Id]);
        Assert.False(Registry.KeyExists(serialize));
        Assert.True(Registry.KeyExists(CurrentVersion + @"\Explorer"));
    }

    [Fact]
    public async Task Feedback_removes_a_period_of_its_own_and_the_way_back_restores_it()
    {
        const string rules = @"HKCU\Software\Microsoft\Siuf\Rules";
        Registry.Seed(rules, RegistryValue.DWord("NumberOfSIUFInPeriod", 1));
        Registry.Seed(rules, RegistryValue.QWord("PeriodInNanoSeconds", 864_000_000_000));
        Assert.Equal(TweakState.Unknown, (await TweakService.GetAsync("win.privacy.feedback-frequency")).State);

        var applied = await TweakService.ApplyAsync(["win.privacy.feedback-frequency"]);

        Assert.Equal(2, applied.Items.Count);
        Assert.Equal(0, Registry.GetValue(rules, "NumberOfSIUFInPeriod")!.Number);
        Assert.Null(Registry.GetValue(rules, "PeriodInNanoSeconds"));
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("win.privacy.feedback-frequency")).State);
        Assert.Equal(TweakSide.Applied, TweakService.HistoryOf("win.privacy.feedback-frequency").Single().Side);

        await TweakService.RevertAsync(applied.Run.Id);

        Assert.Equal(1, Registry.GetValue(rules, "NumberOfSIUFInPeriod")!.Number);
        Assert.Equal(864_000_000_000, Registry.GetValue(rules, "PeriodInNanoSeconds")!.Number);

        // "Standard" from Windows' own "einmal am Tag" is Microsoft's "Automatisch": both values go – never a period left without its number
        var daily = await TweakService.ResetAsync(["win.privacy.feedback-frequency"]);
        Assert.Equal(2, daily.Items.Count);
        Assert.Null(Registry.GetValue(rules, "NumberOfSIUFInPeriod"));
        Assert.Null(Registry.GetValue(rules, "PeriodInNanoSeconds"));
        Assert.Equal(TweakSide.Default, TweakService.HistoryOf("win.privacy.feedback-frequency").Single(entry => entry.Run.Id == daily.Run.Id).Side);
        await TweakService.RevertAsync(daily.Run.Id);
        Assert.Equal(864_000_000_000, Registry.GetValue(rules, "PeriodInNanoSeconds")!.Number);

        // Microsoft's documented "Nie" keeps the period at 0: applied as well, never "Teilweise" – and its "Standard" removes both
        Registry.SetValue(rules, RegistryValue.DWord("NumberOfSIUFInPeriod", 0));
        Registry.SetValue(rules, RegistryValue.QWord("PeriodInNanoSeconds", 0));
        var never = await TweakService.GetAsync("win.privacy.feedback-frequency");
        Assert.True(never is { State: TweakState.Applied, CanApply: false, CanReset: true });
        Assert.Equal("nicht gesetzt oder 0", never.Changes.Single(change => change.Change.Name == "PeriodInNanoSeconds").AppliedText);
        await TweakService.ResetAsync(["win.privacy.feedback-frequency"]);
        Assert.Empty(Registry.Values(rules));

        // a new profile: the keys the tweak made go again
        Registry.DeleteKey(@"HKCU\Software\Microsoft\Siuf");
        Registry.SeedKey(@"HKCU\Software\Microsoft");
        var fresh = await TweakService.ApplyAsync(["win.privacy.feedback-frequency"]);
        Assert.Single(fresh.Items);
        await TweakService.RevertAsync(fresh.Run.Id);
        Assert.False(Registry.KeyExists(@"HKCU\Software\Microsoft\Siuf"));
    }

    [Fact]
    public async Task A_value_of_another_type_or_flags_that_are_no_number_are_never_written()
    {
        const string sticky = @"HKCU\Control Panel\Accessibility\StickyKeys";
        Registry.Seed(Advanced, RegistryValue.Binary("HideFileExt", 1, 0, 0, 0));
        Registry.Seed(@"HKCU\Control Panel\Desktop", RegistryValue.DWord("MenuShowDelay", 200)); // the catalog knows a text
        Registry.Seed(sticky, RegistryValue.String("Flags", "0x1FE"));

        var extensions = await TweakService.GetAsync("win.explorer.file-extensions");
        var menus = await TweakService.GetAsync("win.performance.menu-show-delay");
        var keys = await TweakService.GetAsync("win.input.sticky-keys-shortcut");

        // neither the tweak's nor Windows' own: "Unbekannt", nothing to choose, the reason names the type
        Assert.True(extensions is { State: TweakState.Unknown, CanApply: false, CanReset: false });
        Assert.Equal("„HideFileExt“ hat einen anderen Typ (REG_BINARY) – ThixCleaner ändert diesen Wert nicht.", extensions.Reason);
        Assert.Contains("(REG_DWORD)", menus.Reason, StringComparison.Ordinal);
        Assert.True(keys is { State: TweakState.Unknown, CanApply: false, CanReset: false });
        Assert.Equal("„Flags“ ist keine Zahl (\"0x1FE\") – ThixCleaner ändert diesen Wert nicht.", keys.Reason);

        // planned either way: left out with that reason, never "Schon so eingestellt"
        string[] ids = ["win.explorer.file-extensions", "win.performance.menu-show-delay", "win.input.sticky-keys-shortcut"];
        foreach (var side in new[] { TweakSide.Applied, TweakSide.Default })
        {
            var plan = await TweakService.PlanAsync(ids, side);
            Assert.Empty(plan.Steps);
            Assert.All(plan.Skipped, skip => Assert.EndsWith("ThixCleaner ändert diesen Wert nicht.", skip.Reason, StringComparison.Ordinal));
            await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(plan));
        }

        Assert.Equal(RegistryKind.Binary, Registry.GetValue(Advanced, "HideFileExt")!.Kind);
        Assert.Equal(200, Registry.GetValue(@"HKCU\Control Panel\Desktop", "MenuShowDelay")!.Number);
        Assert.Equal("0x1FE", Registry.GetValue(sticky, "Flags")!.Text);
        Assert.Equal(0, HistoryService.Runs(new RunQuery()).Total);
    }

    [Fact]
    public async Task The_sticky_keys_shortcut_changes_only_its_bit_and_the_way_back_writes_the_exact_text()
    {
        const string sticky = @"HKCU\Control Panel\Accessibility\StickyKeys";
        Registry.Seed(sticky, RegistryValue.String("Flags", "511"));
        var plan = await TweakService.PlanAsync(["win.input.sticky-keys-shortcut"], TweakSide.Applied);
        Assert.Equal(("\"511\"", "\"507\""), (plan.Steps[0].Before, plan.Steps[0].After));

        var applied = await TweakService.ApplyAsync(plan);

        Assert.Equal("507", Registry.GetValue(sticky, "Flags")!.Text);
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("win.input.sticky-keys-shortcut")).State);
        await TweakService.RevertAsync(applied.Run.Id);
        Assert.Equal("511", Registry.GetValue(sticky, "Flags")!.Text);

        // absent: Windows' 510, written as text
        Registry.DeleteValue(sticky, "Flags");
        await TweakService.ApplyAsync(["win.input.sticky-keys-shortcut"]);
        Assert.Equal(RegistryValue.String("Flags", "506").Text, Registry.GetValue(sticky, "Flags")!.Text);
        await TweakService.ResetAsync(["win.input.sticky-keys-shortcut"]);
        Assert.Equal("510", Registry.GetValue(sticky, "Flags")!.Text);
    }

    [Fact]
    public async Task A_newer_value_is_never_overwritten_by_the_way_back()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        var applied = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        Registry.SetValue(Advanced, RegistryValue.DWord("HideFileExt", 1)); // the person switched it back in Explorer

        var reverted = await TweakService.RevertAsync(applied.Run.Id);

        var item = Assert.Single(reverted.Items);
        Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed, Revertible: false });
        Assert.StartsWith("Seit der Änderung verändert", item.Message, StringComparison.Ordinal);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
    }

    // ---- Backup modes, policies, forged and managed tweaks -----------------------------------------------------------------

    [Fact]
    public async Task Without_a_backup_the_change_is_final_and_Standard_stays_possible_RequireBackup_forces_the_backup()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var plan = await TweakService.PlanAsync(["win.explorer.file-extensions"], TweakSide.Applied);
        Assert.True(plan.IsFinal);

        var result = await TweakService.ApplyAsync(plan);

        var item = Assert.Single(result.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Removed, Revertible: false, BackedUp: false });
        Assert.Contains("„Auf Standard zurücksetzen“ bleibt möglich", item.Message, StringComparison.Ordinal);
        Assert.False(result.Run.HasBackup);
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RevertAsync(result.Run.Id));
        await TweakService.ResetAsync(["win.explorer.file-extensions"]);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);

        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        var required = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        Assert.True(Assert.Single(required.Items) is { Revertible: true, BackedUp: true });
    }

    [Fact]
    public async Task A_full_drive_of_the_backup_is_the_reason_every_item_names_and_the_Mac_keeps_to_the_confirmation_too()
    {
        const long MB = 1024 * 1024;
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Files.AddDrive(new DriveSpace(Machine.Paths.DataFolder, "Windows", 476L * 1024 * MB, 500 * MB)); // 1 GB must stay free: nothing fits

        var plan = await TweakService.PlanAsync(["win.explorer.file-extensions"], TweakSide.Applied);
        Assert.True(plan.Backup.NeedsDecision);
        var applied = await TweakService.ApplyAsync(plan, allowWithoutBackup: true);

        // the person went on without a backup because the drive is full – never "Nichts sichern", which nobody chose
        var item = Assert.Single(applied.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: false, Revertible: false });
        Assert.Contains("kein Platz mehr für die Sicherung", item.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Nichts sichern", item.Message, StringComparison.Ordinal);
        Assert.Contains("„Auf Standard zurücksetzen“ bleibt möglich", item.Message, StringComparison.Ordinal);

        // the other way names the other button: after "Standard" it is "Anwenden"
        var reset = await TweakService.ApplyAsync(await TweakService.PlanAsync(["win.explorer.file-extensions"], TweakSide.Default), allowWithoutBackup: true);
        Assert.Contains("„Anwenden“ bleibt möglich", Assert.Single(reset.Items).Message, StringComparison.Ordinal);
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var none = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        Assert.Contains("(Einstellung „Nichts sichern“); „Auf Standard zurücksetzen“ bleibt möglich", Assert.Single(none.Items).Message, StringComparison.Ordinal);
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.All });

        // macOS decides the backup of a preference as the registry does: what the confirmation said is what the run does
        var defaults = UseMac();
        Files.AddDrive(new DriveSpace(Machine.Paths.DataFolder, "Macintosh HD", 494L * 1024 * MB, 500 * MB));
        var macPlan = await TweakService.PlanAsync(["mac.finder.show-hidden-files"], TweakSide.Applied);
        Assert.True(macPlan.Backup.NeedsDecision);
        var mac = await TweakService.ApplyAsync(macPlan, allowWithoutBackup: true);
        var preference = Assert.Single(mac.Items);
        Assert.True(preference is { Outcome: RunItemOutcome.Removed, BackedUp: false, Revertible: false });
        Assert.Contains("kein Platz mehr für die Sicherung", preference.Message, StringComparison.Ordinal);
        Assert.True(defaults.Has("com.apple.finder", "AppleShowAllFiles"));

        // without the decision, or under RequireBackup, the value stays as it is
        var refused = await TweakService.ApplyAsync(await TweakService.PlanAsync(["mac.finder.show-path-bar"], TweakSide.Applied));
        Assert.True(Assert.Single(refused.Items) is { Outcome: RunItemOutcome.Skipped, Message: var reason } && reason.StartsWith("Nicht entfernt", StringComparison.Ordinal));
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        var required = await TweakService.ApplyAsync(await TweakService.PlanAsync(["mac.finder.show-path-bar"], TweakSide.Applied));
        Assert.Equal(RunItemOutcome.Skipped, Assert.Single(required.Items).Outcome);
        Assert.False(defaults.Has("com.apple.finder", "ShowPathbar"));
        Assert.DoesNotContain(Commands.Calls, call => call.Arguments.SequenceEqual(["write", "com.apple.finder", "ShowPathbar", "-bool", "true"]));
    }

    [Fact]
    public async Task DisableTweaks_refuses_every_change_without_a_run_but_the_page_reads_and_Verlauf_reverts()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        var before = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        var plan = await TweakService.PlanAsync(["win.explorer.hidden-files"], TweakSide.Applied);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableTweaks");
        var runs = HistoryService.Runs(new RunQuery()).Total;

        var refused = await Assert.ThrowsAsync<BusinessException>(() => TweakService.PlanAsync(["win.explorer.hidden-files"], TweakSide.Applied));
        Assert.Contains("DisableTweaks", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(plan));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.ResetAsync(["win.explorer.file-extensions"]));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.PlanOfferAsync(new TweakOffer(Guid.NewGuid(), "LAPTOP", DateTimeOffset.UtcNow, ["win.explorer.hidden-files"], 0)));
        Assert.Equal(runs, HistoryService.Runs(new RunQuery()).Total);
        Assert.False(AccessGuard.CanApplyTweaks);
        Assert.Contains("DisableTweaks", AccessPolicy.Names);

        Assert.Equal(TweakState.Applied, (await TweakService.ListAsync()).Entries.Single(entry => entry.Id == "win.explorer.file-extensions").State);
        Assert.Equal(1, (await TweakService.RevertAsync(before.Run.Id)).Restored);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
    }

    [Fact]
    public async Task Forged_ids_and_plans_and_managed_tweaks_are_never_written()
    {
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.PlanAsync(["win.explorer.everything"], TweakSide.Applied));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.PlanAsync([], TweakSide.Applied));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.GetAsync("../../etc"));

        // a managed tweak named in a plan: left out with the organisation's reason
        Registry.Seed(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", RegistryValue.DWord("DoNotShowFeedbackNotifications", 1));
        var plan = await TweakService.PlanAsync(["win.privacy.feedback-frequency"], TweakSide.Applied);
        Assert.Empty(plan.Steps);
        Assert.Contains("Organisation", Assert.Single(plan.Skipped).Reason, StringComparison.Ordinal);

        // a forged plan names the managed tweak's change as confirmed – the service reads it again and refuses
        var tweak = TweakCatalog.ById("win.privacy.feedback-frequency")!;
        var forged = plan with { Steps = [new TweakStep(tweak, tweak.Changes[0], "", "0", false)] };
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(forged));
        Assert.False(Registry.KeyExists(@"HKCU\Software\Microsoft\Siuf"));

        // a plan whose steps name a change of another tweak writes only what was confirmed for its own tweaks
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        var extensions = await TweakService.PlanAsync(["win.explorer.file-extensions"], TweakSide.Applied);
        var hidden = TweakCatalog.ById("win.explorer.hidden-files")!;
        var mixed = extensions with { Steps = [.. extensions.Steps, new TweakStep(hidden, hidden.Changes[0], "", "1", false)] };
        var result = await TweakService.ApplyAsync(mixed);
        Assert.Single(result.Items);
        Assert.Null(Registry.GetValue(Advanced, "Hidden"));
        Assert.Equal(0, Registry.GetValue(Advanced, "HideFileExt")!.Number);
    }

    [Fact]
    public async Task A_BusinessException_of_BeginRun_or_BeginRevert_goes_to_the_caller_and_leaves_no_run()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Registry.Seed(Advanced, RegistryValue.DWord("LaunchTo", 1)); // "Explorer öffnet „Dieser PC“" applied: something to set back
        var plan = await TweakService.PlanAsync(["win.explorer.file-extensions"], TweakSide.Applied);
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");

        var refused = await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(plan, allowWithoutBackup: true));

        Assert.Contains("RequireBackup", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, HistoryService.Runs(new RunQuery()).Total);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // another ThixCleaner process with this data folder holds the lock of runs and reverts ("--clean" of a task, a revert in its tray): applying,
        // "Standard" and the way back wait for it – nothing changed, no run, nothing of this process holds the lock afterwards
        var other = new WorkLock(AppPaths.DataDirectory);
        using (other.TryTake("Reinigung") ?? throw new InvalidOperationException("The lock of the test's own folder is taken."))
        {
            var busy = await Assert.ThrowsAsync<RunBusyException>(() => TweakService.ApplyAsync(plan));
            Assert.Equal(RunBusyException.Text, busy.Message);
            await Assert.ThrowsAsync<RunBusyException>(() => TweakService.ResetAsync(["win.explorer.open-this-pc"]));
            Assert.Equal(0, HistoryService.Runs(new RunQuery()).Total);
            Assert.False(BackupService.HasActiveRuns);
            Assert.Null(WorkLock.Current.HeldFor);
        }

        Assert.False(WorkLock.Current.IsHeld);
        Assert.False(BackupService.IsAnyRunActive());
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(1, Registry.GetValue(Advanced, "LaunchTo")!.Number);

        var applied = await TweakService.ApplyAsync(plan);
        Assert.False(WorkLock.Current.IsHeld); // the run gave it back when it completed
        using (other.TryTake("Rückgängig") ?? throw new InvalidOperationException("The lock of the test's own folder is taken."))
        {
            // the result card, Verlauf and the tray: the same refusal, the value stays
            await Assert.ThrowsAsync<RunBusyException>(() => TweakService.RevertAsync(applied.Run.Id));
            Assert.Throws<RunBusyException>(() => RevertService.RevertRun(applied.Run.Id));
            await Assert.ThrowsAsync<RunBusyException>(() => RunRevert.AsUserAsync(applied.Run.Id));
            Assert.Null(WorkLock.Current.HeldFor);
        }

        Assert.Equal(0, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(BackupState.Backed, HistoryService.Get(applied.Run.Id)!.BackupState);
        Assert.Equal(1, (await TweakService.RevertAsync(applied.Run.Id)).Restored);
        Assert.False(WorkLock.Current.IsHeld);
    }

    [Fact]
    public async Task A_cancelled_or_failing_run_of_tweaks_is_completed_and_leaves_no_run_in_progress_and_no_lock()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Registry.Seed(Advanced, RegistryValue.DWord("Hidden", 2));
        var memory = Machine.Current;
        void NothingInProgress()
        {
            Assert.False(BackupService.HasActiveRuns); // an update would wait for it for ever
            Assert.False(WorkLock.Current.IsHeld); // every run and revert of every process would be refused until a restart
            Assert.False(BackupService.IsAnyRunActive()); // the schedule would wait for ever, "--clean" would end "busy"
        }

        // cancelled after the first value: what was changed is recorded, the run is "Abgebrochen" and can go back
        using (var cancel = new CancellationTokenSource())
        {
            Machine.Use(memory with { Registry = new WatchedRegistry(memory.Registry, () => cancel.Cancel()) });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TweakService.ApplyAsync(["win.explorer.file-extensions", "win.explorer.hidden-files"], cancel.Token));
        }

        var cancelled = Assert.Single(HistoryService.Runs(new RunQuery()).Runs);
        Assert.Equal((RunOutcome.Cancelled, RunKind.Tweak), (cancelled.Outcome, cancelled.Kind));
        Assert.EndsWith("abgebrochen", cancelled.Summary, StringComparison.Ordinal);
        Assert.Single(HistoryService.Items(cancelled.Id), item => item.Outcome == RunItemOutcome.Removed);
        NothingInProgress();
        // what it changed until then is applied: this device's tweak set says so at once (the sync tells the other devices)
        var own = TweakService.ThisDeviceSetId;
        Assert.Equal(["win.explorer.file-extensions"], CleanerStore.Find<TweakSet>(own)!.Applied);

        // an error nobody expected in the middle of the run: completed with errors, the error goes to the caller – and the tweak set is written
        CleanerStore.Delete(EntityKind.TweakSet, own, AppClock.Stamp(), keepTombstone: false);
        Machine.Use(memory with { Registry = new WatchedRegistry(memory.Registry, () => throw new InvalidOperationException("The registry went away.")) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => TweakService.ResetAsync(["win.explorer.file-extensions"]));
        var failed = HistoryService.Runs(new RunQuery()).Runs.Single(run => run.Id != cancelled.Id);
        Assert.Equal(RunOutcome.CompletedWithErrors, failed.Outcome);
        NothingInProgress();
        Assert.Equal(["win.explorer.file-extensions"], CleanerStore.Find<TweakSet>(own)!.Applied);

        // the way back of the cancelled run works as always
        Machine.Use(memory);
        Assert.Equal(1, (await TweakService.RevertAsync(cancelled.Id)).Restored);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        NothingInProgress();
    }

    [Fact]
    public async Task Every_way_back_of_a_run_of_tweaks_writes_this_devices_tweak_set_again()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        var applied = await TweakService.ApplyAsync(["win.explorer.file-extensions", "win.taskbar.align-left"]);
        var own = TweakService.ThisDeviceSetId;
        Assert.Equal(["win.explorer.file-extensions", "win.taskbar.align-left"], CleanerStore.Find<TweakSet>(own)!.Applied);

        // Verlauf: chosen items, the rest after the question of administrator rights
        var left = applied.Items.Single(item => item.CleanerId == "tweak.win.taskbar.align-left");
        await RunRevert.RestOfAsync(RevertService.RevertItems(applied.Run.Id, [left.Id]), _ => Task.FromResult(true));
        Assert.Equal(["win.explorer.file-extensions"], CleanerStore.Find<TweakSet>(own)!.Applied);

        // the tray's "Letzten Lauf rückgängig machen" and "Rückgängig" of a notification: as the user
        var reverted = await RunRevert.AsUserAsync(applied.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Empty(CleanerStore.Find<TweakSet>(own)!.Applied);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
    }

    [Fact]
    public async Task HKLM_goes_through_the_in_process_elevated_helper_and_a_declined_prompt_changes_nothing()
    {
        TweakCatalog.UseForTests([.. TweakCatalog.All, MachineTweak]);
        RunElevatedInProcess();
        var plan = await TweakService.PlanAsync([MachineTweak.Id], TweakSide.Applied);
        Assert.True(plan.NeedsAdmin && plan.Steps.Single().NeedsAdmin);

        var applied = await TweakService.ApplyAsync(plan);

        Assert.True(applied.Succeeded);
        Assert.Single(Commands.Calls, call => call.Elevated && call.Arguments[0] == ElevationService.JobArgument);
        Assert.Equal(1, Registry.GetValue(ErrorReporting, "Disabled")!.Number);
        Assert.Equal(MachineTweak.Name, JsonSerializer.Deserialize<RegistryItemData>(applied.Items.Single().Data, CleanerStore.Json)!.Name);

        // the way back needs the rights too: the helper puts it back
        var reverted = await TweakService.RevertAsync(applied.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Null(Registry.GetValue(ErrorReporting, "Disabled"));
        Assert.Equal(2, Commands.Calls.Count(call => call.Elevated));

        Commands.Elevated = null; // the person declines
        var declined = await TweakService.ApplyAsync([MachineTweak.Id]);
        var item = Assert.Single(declined.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Skipped, Message: "Administratorrechte abgelehnt." });
        Assert.Equal("Kein Tweak angewendet · 1 Wert übersprungen", declined.Run.Summary);
        Assert.Null(Registry.GetValue(ErrorReporting, "Disabled"));
    }

    [Fact]
    public async Task A_value_Windows_protects_from_programs_is_skipped_with_its_own_reason_and_never_escalated()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Registry.DenyWrites(Advanced);
        RunElevatedInProcess();

        var result = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);

        var item = Assert.Single(result.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Skipped, Message: TweakService.ProtectedByWindows });
        Assert.False(result.Succeeded);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(TweakService.ProtectedByWindows, result.Problem);
    }

    [Fact]
    public async Task Restarting_the_Explorer_is_two_fixed_commands_never_elevated_and_other_effects_are_refused()
    {
        TweakService.ExplorerRestartWait = TimeSpan.Zero;
        Commands.Install("taskkill", @"C:\Windows\System32\taskkill.exe");
        Commands.Install("cmd", @"C:\Windows\System32\cmd.exe");

        var processes = (MemoryProcessList)Machine.Processes;
        // another signed-in user's Explorer: never ended (taskkill only in this session), never counted as this session's shell
        processes.StartElsewhere("explorer");

        await TweakService.RestartAsync(TweakEffect.ExplorerRestart);

        Assert.Equal(2, Commands.Calls.Count);
        Assert.Equal(["/f", "/fi", "SESSION eq 1", "/im", "explorer.exe"], Commands.Calls[0].Arguments);
        Assert.EndsWith("taskkill.exe", Commands.Calls[0].Program, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["/c", "start", "", "explorer.exe"], Commands.Calls[1].Arguments);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);

        // Windows started it again by itself in this session: nothing more
        processes.Start("explorer");
        await TweakService.RestartAsync(TweakEffect.ExplorerRestart);
        Assert.Equal(3, Commands.Calls.Count);

        // ThixCleaner itself runs with administrator rights: taskkill would reach every session and a shell it starts would be elevated – refused
        Files.IsElevated = true;
        var elevated = await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.ExplorerRestart));
        Files.IsElevated = false;
        Assert.Contains("Administratorrechten", elevated.Message, StringComparison.Ordinal);
        Assert.Equal(3, Commands.Calls.Count);

        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.SignOut));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.FinderRestart));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.Immediately));
    }

    [Fact]
    public async Task A_value_Windows_protects_is_never_escalated_on_the_way_back_either()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        var applied = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        Registry.DenyWrites(Advanced); // a Windows update protects the value since
        RunElevatedInProcess();

        var reverted = await TweakService.RevertAsync(applied.Run.Id);

        var item = Assert.Single(reverted.Items);
        Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed, Revertible: true, Message: TweakService.ProtectedByWindows });
        Assert.Empty(reverted.NeedsAdmin);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
        Assert.Equal(0, Registry.GetValue(Advanced, "HideFileExt")!.Number);

        // trying again asks for nothing either – and once Windows lets it, the value comes back
        await TweakService.RevertAsync(applied.Run.Id);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
        Registry.AllowWrites(Advanced);
        Assert.Equal(1, (await TweakService.RevertAsync(applied.Run.Id)).Restored);
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);
    }

    [Fact]
    public void The_helper_puts_back_at_a_tweaks_place_only_what_the_catalog_changed()
    {
        const string top = @"HKLM\SOFTWARE\ThixCleanerTests\Handler";
        var keyTweak = MachineTweak with
        {
            Id = "win.test.machine-key",
            Changes = [new RegistryChange { Place = top + @"\InprocServer32", Name = "", Applied = RegistryValue.String("", ""), KeyToRemove = top }],
        };
        TweakCatalog.UseForTests([.. TweakCatalog.All, MachineTweak, keyTweak]);
        static RegistryItemData Value(string name, RegistryValue? before) => new() { Key = ErrorReporting, ValueName = name, Before = before };
        RegistryItemData Key(params RegistryValue[] values) => new()
        {
            Key = top,
            KeyBefore = new RegistryKeySnapshot { Key = top, SubKeys = [new RegistryKeySnapshot { Key = top + @"\InprocServer32", Values = [.. values] }] },
        };

        // what the catalog changed: the value with its own data or absent where absent is its standard, the key holding its own value
        Assert.True(TweakCatalog.AllowsElevatedRestore(MachineTweak.CleanerId, Value("Disabled", RegistryValue.DWord("Disabled", 1))));
        Assert.True(TweakCatalog.AllowsElevatedRestore(MachineTweak.CleanerId, Value("Disabled", null)));
        Assert.True(TweakCatalog.AllowsElevatedRestore(keyTweak.CleanerId, Key(RegistryValue.String("", ""))));
        // anything else: another value name, other data, another tweak, a key with a value of its own or a key beside the way down
        Assert.False(TweakCatalog.AllowsElevatedRestore(MachineTweak.CleanerId, Value("DontShowUI", RegistryValue.DWord("DontShowUI", 7))));
        Assert.False(TweakCatalog.AllowsElevatedRestore(MachineTweak.CleanerId, Value("Disabled", RegistryValue.DWord("Disabled", 7))));
        Assert.False(TweakCatalog.AllowsElevatedRestore("tweak.win.explorer.file-extensions", Value("Disabled", RegistryValue.DWord("Disabled", 1))));
        Assert.False(TweakCatalog.AllowsElevatedRestore(keyTweak.CleanerId, Key(RegistryValue.String("", @"C:\Users\Anna\evil.dll"))));
        Assert.False(TweakCatalog.AllowsElevatedRestore(keyTweak.CleanerId, Key(RegistryValue.String("", ""), RegistryValue.String("ThreadingModel", "Both"))));
        Assert.False(TweakCatalog.AllowsElevatedRestore(keyTweak.CleanerId, new RegistryItemData
        {
            Key = top,
            KeyBefore = new RegistryKeySnapshot { Key = top, SubKeys = [new RegistryKeySnapshot { Key = top + @"\Other", Values = [RegistryValue.String("", "")] }] },
        }));

        // a forged job of the helper: only the item the catalog knows goes back
        static RunItem Item(string cleanerId, RegistryItemData data) => new()
        {
            Kind = data.KeyBefore is null ? RunItemKind.RegistryValue : RunItemKind.RegistryKey,
            CleanerId = cleanerId,
            Location = data.Key,
            Outcome = RunItemOutcome.Removed,
            Revertible = true,
            Data = JsonSerializer.Serialize(data, CleanerStore.Json),
        };
        Registry.IsElevated = true;
        var session = BackupService.BeginRun(new RunStart(RunKind.Tweak));
        var job = ElevationService.CreateJob(session,
        [
            new JobOperation
            {
                Kind = JobOperationKind.Restore,
                Items =
                [
                    Item(MachineTweak.CleanerId, Value("DontShowUI", RegistryValue.DWord("DontShowUI", 7))),
                    Item(MachineTweak.CleanerId, Value("Disabled", RegistryValue.DWord("Disabled", 7))),
                    Item(keyTweak.CleanerId, Key(RegistryValue.String("", @"C:\Users\Anna\evil.dll"))),
                    Item(MachineTweak.CleanerId, Value("Disabled", RegistryValue.DWord("Disabled", 1))),
                ],
            },
        ]);
        var result = ElevationService.Execute(job);
        Registry.IsElevated = false;
        session.Complete();

        Assert.Equal(3, result.Items.Count(item => item.Outcome == RunItemOutcome.RestoreFailed));
        Assert.Equal(1, Registry.GetValue(ErrorReporting, "Disabled")!.Number);
        Assert.Null(Registry.GetValue(ErrorReporting, "DontShowUI"));
        Assert.False(Registry.KeyExists(top));
    }

    [Fact]
    public async Task Under_DisableTweaks_a_run_that_set_tweaks_to_their_standard_never_goes_back()
    {
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        Registry.Seed(Advanced, RegistryValue.DWord("Hidden", 2));
        await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        var standard = await TweakService.ResetAsync(["win.explorer.file-extensions"]);
        var applied = await TweakService.ApplyAsync(["win.explorer.hidden-files"]);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableTweaks");

        // putting back what was there before "Standard" would apply the tweak again: refused in the business layer, every way
        var refused = await Assert.ThrowsAsync<BusinessException>(() => TweakService.RevertAsync(standard.Run.Id));
        Assert.Contains("DisableTweaks", refused.Message, StringComparison.Ordinal);
        Assert.Contains("„Dateiendungen anzeigen“ bleibt auf Standard", refused.Message, StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(standard.Run.Id));
        Assert.Throws<BusinessException>(() => RevertService.RevertItems(standard.Run.Id, [standard.Items[0].Id]));
        Assert.Equal(1, Registry.GetValue(Advanced, "HideFileExt")!.Number);

        // a run that applied a tweak still goes back: that only puts back the system's value
        Assert.Equal(1, (await TweakService.RevertAsync(applied.Run.Id)).Restored);
        Assert.Equal(2, Registry.GetValue(Advanced, "Hidden")!.Number);

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Assert.Equal(1, (await TweakService.RevertAsync(standard.Run.Id)).Restored);
        Assert.Equal(0, Registry.GetValue(Advanced, "HideFileExt")!.Number);

        // an unreadable policy file of macOS locks DisableTweaks too
        Assert.Contains("DisableTweaks", AccessPolicy.LockedWhenUnreadable);
        Assert.Equal(["LockConfiguration", "RequireBackup", "DisableUninstall", "DisableTweaks"], AccessPolicy.LockedWhenUnreadable);
    }

    [Fact]
    public async Task Windows_own_2_of_tailored_experiences_is_standard_and_never_set_back_to_1()
    {
        const string privacy = CurrentVersion + @"\Privacy";
        Registry.Seed(privacy, RegistryValue.DWord("TailoredExperiencesWithDiagnosticDataEnabled", 2));

        var entry = await TweakService.GetAsync("win.privacy.tailored-experiences");

        Assert.True(entry is { State: TweakState.Default, CanApply: true, CanReset: false, IsChanged: false });
        var plan = await TweakService.PlanAsync([entry.Id], TweakSide.Applied);
        Assert.Equal(("2", "0"), (plan.Steps.Single().Before, plan.Steps.Single().After));
        Assert.Empty((await TweakService.PlanAsync([entry.Id], TweakSide.Default)).Steps); // Windows' own value stays
        Assert.Equal(2, Registry.GetValue(privacy, "TailoredExperiencesWithDiagnosticDataEnabled")!.Number);
    }

    [Fact]
    public async Task A_tweak_applied_in_part_says_so_and_counts_values_not_tweaks()
    {
        const string cpss = CurrentVersion + @"\CPSS\Store\AdvertisingInfo";
        Registry.Seed(CurrentVersion + @"\AdvertisingInfo", RegistryValue.DWord("Enabled", 1));
        Registry.Seed(cpss, RegistryValue.DWord("Value", 1));
        Registry.DenyWrites(cpss); // Windows protects the mirror

        var result = await TweakService.ApplyAsync(["win.privacy.advertising-id", "win.explorer.file-extensions"]);

        var name = TweakCatalog.ById("win.privacy.advertising-id")!.Name;
        Assert.Equal($"„Dateiendungen anzeigen“ angewendet · „{name}“ teilweise angewendet · 1 Wert übersprungen", result.Run.Summary);
        Assert.Null(TweakService.DoneOf(TweakCatalog.ById("win.privacy.advertising-id")!, result.Items));
        Assert.True(TweakService.DoneOf(TweakCatalog.ById("win.explorer.file-extensions")!, result.Items));
    }

    // ---- macOS ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_export_of_defaults_keeps_every_type_and_writes_take_typed_arguments()
    {
        var values = MacDefaults.Parse("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
            	<key>flag</key><true/>
            	<key>number</key><integer>2</integer>
            	<key>real</key><real>0.25</real>
            	<key>text</key><string>SCcf</string>
            	<key>list</key><array><string>a</string></array>
            </dict>
            </plist>
            """)!;

        Assert.True(PreferenceValue.SameData(PreferenceValue.Bool(true), values["flag"]));
        Assert.True(PreferenceValue.SameData(PreferenceValue.Int(2), values["number"]));
        Assert.True(PreferenceValue.SameData(PreferenceValue.Float(0.25), values["real"]));
        Assert.True(PreferenceValue.SameData(PreferenceValue.String("SCcf"), values["text"]));
        Assert.True(values.ContainsKey("list") && values["list"] is null); // another type: there, never changed
        Assert.Equal(["-bool", "true"], PreferenceValue.Bool(true).WriteArguments);
        Assert.Equal(["-int", "2"], PreferenceValue.Int(2).WriteArguments);
        Assert.Equal(["-float", "0.25"], PreferenceValue.Float(0.25).WriteArguments);
        Assert.Equal(["-string", "png"], PreferenceValue.String("png").WriteArguments);
        Assert.True(PreferenceValue.SameMeaning(PreferenceValue.String("YES"), PreferenceValue.Bool(true)));
        Assert.False(PreferenceValue.SameData(PreferenceValue.String("YES"), PreferenceValue.Bool(true)));
        Assert.False(PreferenceValue.SameMeaning(PreferenceValue.String("SCcf"), PreferenceValue.String("SCev")));
        // a real written as a 32-bit float reads back a little off: still the same number (the Dock's 0.2), never another one
        Assert.True(PreferenceValue.SameMeaning(PreferenceValue.Float(0.2), PreferenceValue.Float(0.20000000298023224)));
        Assert.False(PreferenceValue.SameMeaning(PreferenceValue.Float(0.2), PreferenceValue.Float(0.25)));
        Assert.False(PreferenceValue.SameMeaning(PreferenceValue.Float(0), PreferenceValue.Float(0.001)));
        Assert.Null(MacDefaults.Parse("no plist"));
    }

    [Fact]
    public async Task On_macOS_a_tweak_writes_typed_defaults_in_one_run_and_Verlauf_puts_each_value_back_in_its_type()
    {
        var defaults = UseMac();
        defaults.Seed("com.apple.finder", "FXDefaultSearchScope", PreferenceValue.String("SCev"));

        var plan = await TweakService.PlanAsync(["mac.finder.show-path-bar", "mac.finder.search-current-folder", "mac.dock.autohide-fast"], TweakSide.Applied);
        Assert.Equal(("com.apple.finder", "ShowPathbar", "nicht gesetzt", "true"),
            (plan.Steps[0].Place, plan.Steps[0].Name, plan.Steps[0].Before, plan.Steps[0].After));
        Assert.Equal(new HashSet<TweakEffect> { TweakEffect.FinderRestart, TweakEffect.DockRestart }, plan.Effects.ToHashSet());

        var result = await TweakService.ApplyAsync(plan);

        Assert.True(result.Succeeded);
        Assert.Equal("3 Tweaks angewendet", result.Run.Summary);
        Assert.Equal(4, result.Items.Count);
        Assert.All(result.Items, item => Assert.True(item is { Kind: RunItemKind.Preference, Revertible: true, BackedUp: true }));
        Assert.Equal("com.apple.finder › ShowPathbar", result.Items[0].Location);
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["write", "com.apple.finder", "ShowPathbar", "-bool", "true"]));
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["write", "com.apple.finder", "FXDefaultSearchScope", "-string", "SCcf"]));
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["write", "com.apple.dock", "autohide-delay", "-float", "0"]));
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["write", "com.apple.dock", "autohide-time-modifier", "-float", "0.25"]));
        var data = JsonSerializer.Deserialize<PreferenceItemData>(result.Items[1].Data, CleanerStore.Json)!;
        Assert.True(PreferenceValue.SameData(PreferenceValue.String("SCev"), data.Before) && PreferenceValue.SameData(PreferenceValue.String("SCcf"), data.After));
        Assert.Equal("Im aktuellen Ordner suchen", data.Name);
        Assert.Equal(2, result.PendingEffects.Count);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);

        var reverted = await TweakService.RevertAsync(result.Run.Id);

        Assert.Equal(4, reverted.Restored);
        Assert.False(defaults.Has("com.apple.finder", "ShowPathbar"));
        Assert.False(defaults.Has("com.apple.dock", "autohide-delay"));
        Assert.True(PreferenceValue.SameData(PreferenceValue.String("SCev"), defaults.Get("com.apple.finder", "FXDefaultSearchScope")));
        Assert.Equal(TweakSide.Applied, Assert.Single(TweakService.HistoryOf("mac.dock.autohide-fast")).Side);
    }

    [Fact]
    public async Task On_macOS_Standard_deletes_the_key_and_the_way_back_writes_the_old_value_in_its_exact_type()
    {
        var defaults = UseMac();
        // an old guide wrote it as text: it counts as applied, and comes back as text
        defaults.Seed("com.apple.finder", "AppleShowAllFiles", PreferenceValue.String("YES"));
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("mac.finder.show-hidden-files")).State);

        var reset = await TweakService.ResetAsync(["mac.finder.show-hidden-files"]);

        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["delete", "com.apple.finder", "AppleShowAllFiles"]));
        Assert.False(defaults.Has("com.apple.finder", "AppleShowAllFiles"));
        Assert.Equal(TweakSide.Default, Assert.Single(TweakService.HistoryOf("mac.finder.show-hidden-files")).Side);

        await TweakService.RevertAsync(reset.Run.Id);

        var back = defaults.Get("com.apple.finder", "AppleShowAllFiles")!;
        Assert.Equal((PreferenceKind.String, "YES"), (back.Kind, back.Text));
    }

    [Fact]
    public async Task On_macOS_a_value_changed_since_is_never_overwritten_and_that_is_final()
    {
        var defaults = UseMac();
        var applied = await TweakService.ApplyAsync(["mac.finder.show-path-bar"]);
        defaults.Seed("com.apple.finder", "ShowPathbar", PreferenceValue.Bool(false)); // the person switched it off in the Finder

        var reverted = await TweakService.RevertAsync(applied.Run.Id);

        var item = Assert.Single(reverted.Items);
        Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed, Revertible: false });
        Assert.StartsWith("Seit der Änderung verändert", item.Message, StringComparison.Ordinal);
        Assert.True(PreferenceValue.SameData(PreferenceValue.Bool(false), defaults.Get("com.apple.finder", "ShowPathbar")));
    }

    [Fact]
    public async Task On_macOS_profiles_versions_folders_and_other_types_decide_what_is_offered()
    {
        var defaults = UseMac();
        Files.AddText("/Library/Managed Preferences/anna/com.apple.dock.plist",
            "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>show-recents</key><false/></dict></plist>");
        defaults.SeedOther("com.apple.finder", "ShowStatusBar", "<array/>");
        defaults.Seed("com.apple.dock", "mineffect", PreferenceValue.String("suck"));

        var list = await TweakService.ListAsync();

        TweakEntry Entry(string id) => list.Entries.Single(entry => entry.Id == id);
        Assert.Equal(TweakCatalog.For(OsPlatform.MacOS).Count, list.Entries.Count);
        Assert.True(Entry("mac.dock.hide-recents") is { State: TweakState.Managed, CanApply: false });
        Assert.Contains("Konfigurationsprofil", Entry("mac.dock.hide-recents").Reason, StringComparison.Ordinal);
        Assert.True(Entry("mac.finder.show-status-bar") is { State: TweakState.Unknown, CanApply: false });
        Assert.Contains("Eigener Wert", Entry("mac.dock.minimize-scale").Reason, StringComparison.Ordinal);
        Assert.Equal(TweakState.NotAvailable, Entry("mac.privacy.save-local-not-icloud").State); // no iCloud Drive
        // never asked: Apple shares nothing without consent – the standard; the tweak records the "no" explicitly (what CIS and the STIG check)
        Assert.True(Entry("mac.privacy.siri-dictation-sharing-off") is { State: TweakState.Default, CanApply: true, CanReset: false });
        Assert.Equal(TweakState.Default, Entry("mac.screenshot.location-pictures").State);
        var plan = await TweakService.PlanAsync(["mac.screenshot.location-pictures", "mac.dock.hide-recents"], TweakSide.Applied);
        Assert.Equal("\"/Users/anna/Pictures\"", Assert.Single(plan.Steps).After);
        Assert.Single(plan.Skipped);

        UseMac("12.7");
        Assert.All((await TweakService.ListAsync()).Entries, entry => Assert.Equal(TweakState.NotAvailable, entry.State));
        UseMac("27.1");
        var macOs27 = await TweakService.ListAsync();
        Assert.Equal("Gibt es ab macOS 27 Golden Gate so nicht mehr.", macOs27.Entries.Single(entry => entry.Id == "mac.privacy.siri-dictation-sharing-off").Reason);
        // checked for 27 only where Apple's guide for 27 documents the same switch – the keys only the community documents are "nicht geprüft" there
        Assert.Equal(["mac.dock.autohide-fast", "mac.finder.no-ds-store-network", "mac.finder.posix-path-in-title", "mac.finder.show-hidden-files",
                         "mac.screenshot.format-jpg", "mac.screenshot.no-shadow", "mac.system.expand-save-panel", "mac.system.press-and-hold-off"],
            macOs27.Entries.Where(entry => entry.Untested).Select(entry => entry.Id).Order(StringComparer.Ordinal));
        Assert.Contains("Für macOS 27 Golden Gate nicht geprüft.", macOs27.Entries.Single(entry => entry.Id == "mac.finder.posix-path-in-title").Reason, StringComparison.Ordinal);
        Assert.True(macOs27.Entries.Single(entry => entry.Id == "mac.finder.show-path-bar") is { Untested: false, IsRecommended: true });
        Assert.False(macOs27.Entries.Single(entry => entry.Id == "mac.finder.no-ds-store-network").IsRecommended);
        UseMac("28.0");
        var newer = (await TweakService.ListAsync()).Entries.Single(entry => entry.Id == "mac.finder.show-path-bar");
        Assert.True(newer is { Untested: true, IsRecommended: false, State: TweakState.Default });
        Assert.Contains("nicht geprüft", newer.Reason, StringComparison.Ordinal);
        UseMac("16.2"); // a program of an older SDK hears 16 on macOS 26
        Assert.Equal(new Version(26, 2), await TweakService.SystemVersionAsync());

        // the screenshots' folder must be a real folder in the home folder
        UseMac(pictures: false);
        Assert.Equal(TweakState.NotAvailable, (await TweakService.GetAsync("mac.screenshot.location-pictures")).State);

        // Siri: 1 is the person's consent – their own choice, never called "Standard"; 2 is the "no" the tweak writes
        const string siri = "mac.privacy.siri-dictation-sharing-off";
        var assistant = UseMac();
        assistant.Seed("com.apple.assistant.support", "Siri Data Sharing Opt-In Status", PreferenceValue.Int(1));
        var agreed = await TweakService.GetAsync(siri);
        Assert.True(agreed is { State: TweakState.Unknown, CanApply: true, IsChanged: true });
        Assert.Contains("Eigener Wert", agreed.Reason, StringComparison.Ordinal);
        await TweakService.ApplyAsync([siri]);
        Assert.True(PreferenceValue.SameData(PreferenceValue.Int(2), assistant.Get("com.apple.assistant.support", "Siri Data Sharing Opt-In Status")));
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync(siri)).State);
    }

    [Fact]
    public async Task On_macOS_a_write_that_fails_is_a_failed_item_and_the_run_has_errors()
    {
        var defaults = UseMac();
        defaults.Deny("com.apple.finder");

        var result = await TweakService.ApplyAsync(["mac.finder.show-path-bar", "mac.dock.hide-recents"]);

        Assert.Equal(RunOutcome.CompletedWithErrors, result.Run.Outcome);
        Assert.Equal("„Zuletzt benutzte Apps nicht im Dock“ angewendet · 1 Wert fehlgeschlagen", result.Run.Summary);
        var failed = result.Items.Single(item => item.Outcome == RunItemOutcome.Failed);
        Assert.StartsWith("Fehlgeschlagen: Could not write domain", failed.Message, StringComparison.Ordinal);
        Assert.False(failed.Revertible);
        Assert.Equal([TweakEffect.DockRestart], result.PendingEffects);
    }

    [Fact]
    public async Task On_macOS_Finder_Dock_and_the_menu_bar_restart_with_killall_never_elevated()
    {
        UseMac();

        await TweakService.RestartAsync(TweakEffect.FinderRestart);
        await TweakService.RestartAsync(TweakEffect.DockRestart);
        await TweakService.RestartAsync(TweakEffect.MenuBarRestart);

        var killall = Commands.Calls.Where(call => call.Program == "/usr/bin/killall").Select(call => call.Arguments.Single()).ToList();
        Assert.Equal(["Finder", "Dock", "SystemUIServer"], killall);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.ExplorerRestart));
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.Restart));

        // as root, killall would end the Finder of every signed-in user: refused
        Files.IsElevated = true;
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.RestartAsync(TweakEffect.FinderRestart));
        Files.IsElevated = false;
        Assert.Equal(3, Commands.Calls.Count(call => call.Program == "/usr/bin/killall"));
    }

    [Fact]
    public async Task On_macOS_a_write_that_macOS_does_not_confirm_is_still_recorded_and_goes_back()
    {
        var defaults = UseMac();
        var failingExports = 0;
        Commands.Route("defaults", arguments =>
        {
            if (arguments[0] == "export" && failingExports > 0)
            {
                failingExports--;
                return new ProcessResult(1, "", "cfprefsd did not answer");
            }

            var result = defaults.Run(arguments);
            failingExports = arguments[0] == "write" ? 2 : failingExports; // both reads after the write fail
            return result;
        });

        var applied = await TweakService.ApplyAsync(["mac.finder.show-path-bar"]);

        // the write happened: recorded with the value written, revertible, the run has a backup
        var item = Assert.Single(applied.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Removed, Revertible: true, BackedUp: true });
        Assert.Contains("nicht bestätigt", item.Message, StringComparison.Ordinal);
        Assert.True(PreferenceValue.SameData(PreferenceValue.Bool(true), JsonSerializer.Deserialize<PreferenceItemData>(item.Data, CleanerStore.Json)!.After));
        Assert.True(RevertService.CanRevert(applied.Run));
        Assert.Equal(1, (await TweakService.RevertAsync(applied.Run.Id)).Restored);
        Assert.False(defaults.Has("com.apple.finder", "ShowPathbar"));

        // macOS kept another value than the one written: what it is now is recorded, and the way back still puts the old one back
        Commands.Route("defaults", arguments => defaults.Run(arguments is ["write", _, "ShowStatusBar", ..]
            ? (IReadOnlyList<string>)[.. arguments.Take(3), "-bool", "false"]
            : arguments));
        var other = await TweakService.ApplyAsync(["mac.finder.show-status-bar"]);
        var changed = Assert.Single(other.Items);
        Assert.True(changed is { Outcome: RunItemOutcome.Removed, Revertible: true });
        Assert.Contains("anderen Wert gespeichert: false", changed.Message, StringComparison.Ordinal);
        Assert.Equal(1, (await TweakService.RevertAsync(other.Run.Id)).Restored);
        Assert.False(defaults.Has("com.apple.finder", "ShowStatusBar"));
    }

    [Fact]
    public async Task On_macOS_managed_preferences_that_cannot_be_read_count_as_managed()
    {
        var defaults = UseMac();
        // a binary plist and no plutil to convert it
        Files.AddText("/Library/Managed Preferences/com.apple.finder.plist", "bplist00\u0001\u0002 not readable here");

        var entry = await TweakService.GetAsync("mac.finder.show-path-bar");

        Assert.True(entry is { State: TweakState.Managed, CanApply: false, CanReset: false });
        Assert.Equal("Von der Organisation verwaltet – die verwalteten Einstellungen ließen sich nicht lesen.", entry.Reason);
        await Assert.ThrowsAsync<BusinessException>(() => TweakService.ApplyAsync(["mac.finder.show-path-bar"]));
        Assert.False(defaults.Has("com.apple.finder", "ShowPathbar"));
        Assert.Equal(TweakState.Default, (await TweakService.GetAsync("mac.dock.autohide-fast")).State); // another domain stays free
    }

    [Fact]
    public async Task On_macOS_a_domain_that_does_not_exist_yet_is_empty_however_defaults_answers()
    {
        var defaults = UseMac();
        defaults.MissingDomainFails = true; // "Domain com.apple.desktopservices does not exist", exit code 1 – like defaults read

        var list = await TweakService.ListAsync();

        Assert.True(list.Entries.Single(entry => entry.Id == "mac.finder.no-ds-store-network") is { State: TweakState.Default, CanApply: true });
        Assert.True(list.Entries.Single(entry => entry.Id == "mac.screenshot.no-thumbnail") is { State: TweakState.Default, CanApply: true });
        Assert.DoesNotContain(list.Notes, note => note.Contains("defaults", StringComparison.Ordinal));
        var applied = await TweakService.ApplyAsync(["mac.finder.no-ds-store-network"]);
        Assert.True(applied.Succeeded);
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("mac.finder.no-ds-store-network")).State);

        // any other refusal of defaults stays unknown: nothing is written then
        Commands.Route("defaults", arguments => arguments[0] == "export" ? new ProcessResult(1, "", "Could not read domain") : defaults.Run(arguments));
        Assert.Equal(TweakState.Unknown, (await TweakService.GetAsync("mac.dock.hide-recents")).State);
        Assert.Contains((await TweakService.ListAsync()).Notes, note => note.Contains("„defaults“", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_macOS_the_Desktop_chosen_in_the_Screenshot_app_is_the_standard()
    {
        var defaults = UseMac();
        defaults.Seed("com.apple.screencapture", "location", PreferenceValue.String("/Users/anna/Desktop/"));

        var entry = await TweakService.GetAsync("mac.screenshot.location-pictures");

        Assert.True(entry is { State: TweakState.Default, CanApply: true, CanReset: false });
        Assert.Equal("nicht gesetzt oder \"/Users/anna/Desktop\"", Assert.Single(entry.Changes).DefaultText);
        Assert.Contains("Zwischenablage", entry.Tweak.Note, StringComparison.Ordinal);

        // the folder "Bilder" chosen there, with its "/" at the end: applied
        defaults.Seed("com.apple.screencapture", "location", PreferenceValue.String("/Users/anna/Pictures/"));
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("mac.screenshot.location-pictures")).State);
        defaults.Seed("com.apple.screencapture", "location", PreferenceValue.String("/Volumes/Fotos"));
        Assert.Equal(TweakState.Unknown, (await TweakService.GetAsync("mac.screenshot.location-pictures")).State);
    }

    // ---- Sync -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_computers_share_which_tweaks_are_applied_never_a_value_and_take_them_over_only_on_request()
    {
        var cloud = new FakeCloud();
        CloudClient.HandlerForTests = () => cloud;
        var anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC", Windows26100());
        var laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP", Windows26100());

        anna.Use();
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));
        await TweakService.ApplyAsync(["win.explorer.file-extensions", "win.taskbar.align-left", "win.privacy.language-list"]);
        await anna.ConnectAsync();
        await anna.SyncAsync();

        var row = Assert.Single(cloud.Live("tweaks"));
        Assert.Equal(TweakService.DeviceSetId(OsPlatform.Windows, "ANNA-PC").ToString("D"), row.Key);
        Assert.DoesNotContain("HK", row.Data!, StringComparison.Ordinal);
        Assert.DoesNotContain("Software", row.Data!, StringComparison.Ordinal);
        Assert.DoesNotContain("HideFileExt", row.Data!, StringComparison.Ordinal);
        using (var json = JsonDocument.Parse(row.Data!))
        {
            // the ids and the device – never a key, a value or a path
            Assert.Equal(["applied", "createDate", "deviceName", "id", "platform", "updateDate"],
                json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["win.explorer.file-extensions", "win.privacy.language-list", "win.taskbar.align-left"],
                json.RootElement.GetProperty("applied").EnumerateArray().Select(id => id.GetString()));
            Assert.Equal("ANNA-PC", json.RootElement.GetProperty("deviceName").GetString());
        }

        // a Mac pushed its set too: never offered on Windows
        PutSet(cloud, "Annas MacBook Pro", OsPlatform.MacOS, "mac.finder.show-path-bar");

        laptop.Use();
        Registry.Seed(@"HKCU\Control Panel\International\User Profile", RegistryValue.DWord("HttpAcceptLanguageOptOut", 1));
        await laptop.ConnectAsync();
        await laptop.SyncAsync();
        var offer = Assert.Single(await TweakService.OffersAsync());
        Assert.Equal(("ANNA-PC", 0), (offer.DeviceName, offer.UnknownHere));
        Assert.Equal(["win.explorer.file-extensions", "win.taskbar.align-left"], offer.TweakIds.Order());
        Assert.Null(Registry.GetValue(Advanced, "HideFileExt")); // nothing applied by the sync
        Assert.Null(Registry.GetValue(Advanced, "TaskbarAl"));

        var plan = await TweakService.PlanOfferAsync(offer);
        var taken = await TweakService.ApplyAsync(plan);
        Assert.Equal("2 Tweaks angewendet", taken.Run.Summary);
        Assert.Equal(0, Registry.GetValue(Advanced, "TaskbarAl")!.Number);
        Assert.Empty(await TweakService.OffersAsync());

        // the laptop's own row: the cloud never changes it
        await laptop.SyncAsync();
        var own = TweakService.ThisDeviceSetId;
        cloud.Put("tweaks", own.ToString("D"), JsonSerializer.Serialize(new TweakSet { Id = own, DeviceName = "LAPTOP", Platform = OsPlatform.Windows, Applied = [] }, CleanerStore.Json));
        await laptop.SyncAsync();
        Assert.Equal(3, CleanerStore.Find<TweakSet>(own)!.Applied.Count);

        // hidden: until that device changes its set
        anna.Use();
        await TweakService.ApplyAsync(["win.explorer.hidden-files"]);
        await anna.SyncAsync();
        laptop.Use();
        await laptop.SyncAsync();
        var next = Assert.Single(await TweakService.OffersAsync());
        Assert.Equal(["win.explorer.hidden-files"], next.TweakIds);
        TweakService.HideOffer(next.SetId);
        Assert.Empty(await TweakService.OffersAsync());

        // unknown ids of a newer version are counted
        PutSet(cloud, "BÜRO", OsPlatform.Windows, "win.future.tweak", "win.explorer.compact-view");
        await laptop.SyncAsync();
        var future = Assert.Single(await TweakService.OffersAsync());
        Assert.Equal(("BÜRO", 1), (future.DeviceName, future.UnknownHere));
    }

    [Fact]
    public async Task The_tweak_set_follows_the_machine_through_a_rename_and_the_row_of_an_older_version_goes()
    {
        const string machineGuid = "6f1c2a9e-3b7d-4c55-9a0e-2d4b8f7c1e33";
        Registry.Seed(@"HKLM\SOFTWARE\Microsoft\Cryptography", RegistryValue.String("MachineGuid", machineGuid));
        var machine = Machine.Current;
        // an older version wrote this device's row under its name
        var older = TweakService.DeviceSetId(OsPlatform.Windows, Machine.ComputerName);
        var now = AppClock.Stamp();
        CleanerStore.Save(new TweakSet { Id = older, DeviceName = Machine.ComputerName, Platform = OsPlatform.Windows, Applied = ["win.explorer.hidden-files"], CreateDate = now, UpdateDate = now });
        Registry.Seed(Advanced, RegistryValue.DWord("HideFileExt", 1));

        await TweakService.ApplyAsync(["win.explorer.file-extensions"]);

        // the row's id comes from the machine (only its hash leaves the device); the older row goes with its tombstone, never an offer of itself
        var own = TweakService.ThisDeviceSetId;
        Assert.Equal(TweakService.MachineSetId(OsPlatform.Windows, machineGuid), own);
        Assert.Null(CleanerStore.Find<TweakSet>(older));
        Assert.True(CleanerStore.StateOf(EntityKind.TweakSet, older) is { IsDeleted: true });
        Assert.Equal(["win.explorer.file-extensions"], CleanerStore.Find<TweakSet>(own)!.Applied);
        Assert.Empty(await TweakService.OffersAsync());

        // renamed: the same row with its new name – the old name is never offered to this computer or any other
        Machine.Use(machine with { ComputerName = "ANNA-NEU" });
        Assert.Equal(own, TweakService.ThisDeviceSetId);
        await TweakService.ResetAsync(["win.explorer.file-extensions"]);
        var row = Assert.Single(CleanerStore.Load<TweakSet>());
        Assert.Equal((own, "ANNA-NEU"), (row.Id, row.DeviceName));
        Assert.Empty(row.Applied);
        Assert.Empty(await TweakService.OffersAsync());

        // a machine whose id cannot be read keeps the row of its name
        UseWindows();
        Assert.Equal(TweakService.DeviceSetId(OsPlatform.Windows, Machine.ComputerName), TweakService.ThisDeviceSetId);
    }

    [Fact]
    public void On_macOS_the_helper_never_runs_the_way_back_of_a_preference()
    {
        var defaults = UseMac();
        var session = BackupService.BeginRun(new RunStart(RunKind.Tweak));
        var forged = new RunItem
        {
            Kind = RunItemKind.Preference,
            CleanerId = "tweak.mac.finder.search-current-folder",
            Location = "com.apple.finder › FXDefaultSearchScope",
            Outcome = RunItemOutcome.Removed,
            Revertible = true,
            Data = JsonSerializer.Serialize(new PreferenceItemData { Domain = "com.apple.finder", Key = "FXDefaultSearchScope", Before = PreferenceValue.String("forged value") }, CleanerStore.Json),
        };
        var job = ElevationService.CreateJob(session, [new JobOperation { Kind = JobOperationKind.Restore, Items = [forged] }]);

        // a forged job of the helper: a preference never needs administrator rights – as root, defaults would write root's own settings
        Files.IsElevated = true;
        var result = ElevationService.Execute(job);
        Files.IsElevated = false;
        session.Complete();

        var item = Assert.Single(result.Items);
        Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed });
        Assert.Contains("keine Administratorrechte", item.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Commands.Calls, call => call.Program == "defaults" || call.Arguments.Contains("FXDefaultSearchScope"));
        Assert.False(defaults.Has("com.apple.finder", "FXDefaultSearchScope"));
    }

    // ---- The demo computers and the page's query --------------------------------------------------------------------------

    [Fact]
    public async Task Both_demo_computers_list_their_seeded_tweaks()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var windows = await TweakService.ListAsync();
        TweakState Windows(string id) => windows.Entries.Single(entry => entry.Id == id).State;
        Assert.Equal(TweakState.Default, Windows("win.explorer.file-extensions"));
        Assert.Equal(TweakState.Default, Windows("win.privacy.advertising-id"));
        Assert.Equal(TweakState.Applied, Windows("win.contextmenu.classic"));
        Assert.Equal(TweakState.Applied, Windows("win.taskbar.task-view"));
        Assert.Equal(TweakState.Partial, Windows("win.privacy.settings-suggestions"));
        Assert.Equal(TweakState.Default, Windows("win.privacy.tailored-experiences")); // Windows' own 2
        Assert.Equal(TweakState.Unknown, Windows("win.performance.menu-show-delay"));
        Assert.Equal(TweakState.Managed, Windows("win.privacy.feedback-frequency"));
        Assert.Equal(TweakState.NotAvailable, Windows("win.explorer.hide-home"));
        Assert.Equal(TweakState.Default, Windows("win.explorer.hide-gallery"));
        Assert.Equal(1, windows.NotAvailable);

        var recommended = TweakService.Query(windows, new TweakQuery { Filter = TweakFilter.Recommended });
        Assert.Contains(recommended, entry => entry.Id == "win.explorer.file-extensions");
        Assert.DoesNotContain(recommended, entry => entry.Id is "win.contextmenu.classic" or "win.privacy.feedback-frequency");
        var changed = TweakService.Query(windows, new TweakQuery { Filter = TweakFilter.Changed, Sort = TweakSort.State });
        Assert.Equal(TweakState.Applied, changed[0].State);
        Assert.All(changed, entry => Assert.True(entry.IsChanged));
        Assert.Equal(["win.explorer.file-extensions"], TweakService.Query(windows, new TweakQuery { Search = "endungen" }).Select(entry => entry.Id));
        Assert.Contains(TweakService.Query(windows, new TweakQuery { Search = "HideFileExt" }), entry => entry.Id == "win.explorer.file-extensions");
        var explorer = TweakService.Query(windows, new TweakQuery { Category = TweakCategory.Explorer, Sort = TweakSort.Name });
        Assert.All(explorer, entry => Assert.Equal(TweakCategory.Explorer, entry.Tweak.Category));
        Assert.Equal(explorer.Select(entry => entry.Tweak.Name).Order(StringComparer.Create(new System.Globalization.CultureInfo("de-DE"), true)), explorer.Select(entry => entry.Tweak.Name));

        Machine.UseDemo(OsPlatform.MacOS);
        var mac = await TweakService.ListAsync();
        TweakState Mac(string id) => mac.Entries.Single(entry => entry.Id == id).State;
        Assert.Equal(new Version(15, 5), mac.SystemVersion);
        Assert.Equal(TweakState.Applied, Mac("mac.finder.show-all-extensions"));
        Assert.Equal(TweakState.Applied, Mac("mac.finder.show-path-bar"));
        Assert.Equal(TweakState.Partial, Mac("mac.dock.autohide-fast"));
        Assert.Equal(TweakState.Partial, Mac("mac.system.expand-save-panel"));
        Assert.Equal(TweakState.Unknown, Mac("mac.dock.minimize-scale"));
        Assert.Equal(TweakState.Managed, Mac("mac.dock.hide-recents"));
        Assert.Equal(TweakState.NotAvailable, Mac("mac.privacy.save-local-not-icloud"));
        Assert.Equal(TweakState.Default, Mac("mac.finder.search-current-folder"));
        Assert.Equal(1, mac.NotAvailable);

        // the demo Mac applies through its defaults in memory
        var applied = await TweakService.ApplyAsync(["mac.finder.search-current-folder"]);
        Assert.True(applied.Succeeded);
        Assert.Equal(TweakState.Applied, (await TweakService.GetAsync("mac.finder.search-current-folder")).State);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------

    /// <summary>Another device pushed its tweak set.</summary>
    private static void PutSet(FakeCloud cloud, string device, OsPlatform platform, params string[] applied)
    {
        var set = new TweakSet { DeviceName = device, Platform = platform, Applied = [.. applied], UpdateDate = DateTimeOffset.UtcNow };
        cloud.Put("tweaks", set.Id.ToString("D"), JsonSerializer.Serialize(set, CleanerStore.Json));
    }

    /// <summary>A Windows machine in memory of the build (the version values Windows keeps).</summary>
    private static void UseWindows(string build = "26100", int revision = 4349) => Machine.Use(Windows26100(build, revision));

    private static MachineContext Windows26100(string build = "26100", int revision = 4349)
    {
        var machine = MachineContext.InMemory(OsPlatform.Windows);
        var registry = (MemoryRegistry)machine.Registry;
        registry.Seed(VersionKey, RegistryValue.DWord("CurrentMajorVersionNumber", 10));
        registry.Seed(VersionKey, RegistryValue.DWord("CurrentMinorVersionNumber", 0));
        registry.Seed(VersionKey, RegistryValue.String("CurrentBuild", build));
        registry.Seed(VersionKey, RegistryValue.DWord("UBR", revision));
        return machine;
    }

    /// <summary>A Mac in memory: <c>defaults</c> in memory, sw_vers, killall, the folder Pictures.</summary>
    private static MemoryDefaults UseMac(string version = "15.5", bool pictures = true)
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        var defaults = new MemoryDefaults();
        Commands.Route("defaults", defaults.Run);
        Commands.Answer("sw_vers", "-productVersion", version + "\n");
        Commands.Install("killall", "/usr/bin/killall");
        if (pictures)
        {
            Files.AddFolder(Machine.Paths[KnownFolder.Pictures]!);
        }

        return defaults;
    }

    private static void RunElevatedInProcess() => Commands.Elevated = (_, arguments) =>
    {
        Files.IsElevated = Registry.IsElevated = true;
        try
        {
            return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
        }
        finally
        {
            Files.IsElevated = Registry.IsElevated = false;
        }
    };

    /// <summary>A registry that does <paramref name="beforeWrite"/> before every value it writes (a cancellation, an error nobody expected).</summary>
    private sealed class WatchedRegistry(IRegistry inner, Action beforeWrite) : IRegistry
    {
        public bool KeyExists(string key) => inner.KeyExists(key);

        public IReadOnlyList<string> SubKeyNames(string key) => inner.SubKeyNames(key);

        public IReadOnlyList<RegistryValue> Values(string key) => inner.Values(key);

        public IReadOnlyList<string> ValueNames(string key) => inner.ValueNames(key);

        public RegistryValue? GetValue(string key, string name) => inner.GetValue(key, name);

        public void SetValue(string key, RegistryValue value)
        {
            beforeWrite();
            inner.SetValue(key, value);
        }

        public bool DeleteValue(string key, string name) => inner.DeleteValue(key, name);

        public void CreateKey(string key) => inner.CreateKey(key);

        public bool DeleteKey(string key) => inner.DeleteKey(key);
    }

    /// <summary>One computer: its data folder, name and machine. <see cref="Use"/> switches the process over to it.</summary>
    private sealed class Device(string folder, string name, MachineContext machine)
    {
        public void Use()
        {
            SyncService.Stop();
            CleanerStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
            Machine.Use(machine);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop();
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
