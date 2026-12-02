using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// "Software-Updates" (docs/DESIGN.md › Software updates): winget's table parsed by the columns of its header (German and English, progress before it,
/// shortened names and ids, the count after it, the second table of packages that need explicit targeting), nothing to update, winget missing or
/// failing; Homebrew's JSON (pinned formulae, casks) and mas; the check kept for the health check; updates recorded as final commands; and the page.
/// </summary>
public sealed class SoftwareUpdateTests : IDisposable
{
    private const string GermanTable =
        "   - \r   \\ \r   | \r                                                                \r" +
        "Name                                     ID                          Version       Verfügbar     Quelle\r\n" +
        "-------------------------------------------------------------------------------------------------------\r\n" +
        "Mozilla Firefox (x64 de)                 Mozilla.Firefox.de          133.0         133.0.3       winget\r\n" +
        "Microsoft Visual C++ 2015-2022 Redistri… Microsoft.VCRedist.2015+.x64 14.40.33810.0 14.42.34433.0 winget\r\n" +
        "Spotify                                  Spotify.Spotify             Unbekannt     1.2.53.440    winget\r\n" +
        "WhatsApp                                 9NKSQGP7F2NH                2.2440.9.0    2.2445.2.0    msstore\r\n" +
        "4 Aktualisierungen verfügbar.\r\n" +
        "\r\n" +
        "Die folgenden Pakete haben ein Upgrade verfügbar, erfordern jedoch eine explizite Ausrichtung für das Upgrade:\r\n" +
        "Name    ID              Version  Verfügbar Quelle\r\n" +
        "-------------------------------------------------\r\n" +
        "Discord Discord.Discord 1.0.9172 1.0.9175  winget\r\n";

    private readonly TestData _data = new();

    public SoftwareUpdateTests() => Machine.Use(MachineContext.InMemory(OsPlatform.Windows));

    public void Dispose() => _data.Dispose();

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    [Fact]
    public void Winget_with_a_German_header_is_read_by_the_columns_of_its_header()
    {
        var programs = WingetOutput.Parse(GermanTable);

        Assert.Equal(["Mozilla.Firefox.de", "Microsoft.VCRedist.2015+.x64", "Spotify.Spotify", "9NKSQGP7F2NH", "Discord.Discord"], programs.Select(program => program.Id));
        var firefox = programs[0];
        Assert.True(firefox is { Name: "Mozilla Firefox (x64 de)", InstalledVersion: "133.0", AvailableVersion: "133.0.3", Source: "winget", Tool: UpdateTool.Winget,
            CanUpdate: true, OnlyAlone: false, IsTruncated: false });
        Assert.True(programs[1] is { Name: "Microsoft Visual C++ 2015-2022 Redistri…", IsTruncated: true, CanUpdate: true });
        Assert.Equal("Unbekannt", programs[2].InstalledVersion);
        Assert.Equal("msstore", programs[3].Source);
        Assert.True(programs[4] is { OnlyAlone: true, AvailableVersion: "1.0.9175" });
        Assert.True(WingetOutput.HasTable(GermanTable));
    }

    [Fact]
    public void Winget_with_an_English_header_a_shortened_id_and_wide_names_is_read_too()
    {
        const string english =
            "Name                       Id                         Version Available Source\n" +
            "------------------------------------------------------------------------------\n" +
            "7-Zip 24.08 (x64)          7zip.7zip                  24.08   24.09     winget\n" +
            "Some Very Long Product Name Contoso.SomeVeryLongProduc… 1.0     2.0       winget\n" +
            "微信 WeChat                 Tencent.WeChat             3.9.12  4.0.0     winget\n" +
            "2 upgrades available.\n";
        var programs = WingetOutput.Parse(english);

        Assert.Equal(["7zip.7zip", "Contoso.SomeVeryLongProduc…", "Tencent.WeChat"], programs.Select(program => program.Id));
        Assert.True(programs[1] is { IsTruncated: true, CanUpdate: false });
        Assert.Contains("gekürzt", programs[1].Note, StringComparison.Ordinal);
        Assert.True(programs[2] is { Name: "微信 WeChat", InstalledVersion: "3.9.12", AvailableVersion: "4.0.0", Source: "winget" });

        // a table without the column "Source" (one source) and colour codes
        var plain = WingetOutput.Parse("\u001b[0mName  Id      Version Available\n-------------------------------\nGit   Git.Git 2.47.0  2.47.1\n");
        Assert.True(plain.Single() is { Id: "Git.Git", Source: "", AvailableVersion: "2.47.1" });
    }

    [Fact]
    public async Task Nothing_to_update_a_missing_winget_and_a_failing_winget()
    {
        Assert.Empty(WingetOutput.Parse("Es wurde kein installiertes Paket gefunden, das den Eingabekriterien entspricht."));
        Assert.True(WingetOutput.SaysNothingToUpdate("No installed package found matching input criteria."));

        // missing: "Nicht verfügbar", nothing runs
        var missing = await SoftwareUpdateService.CheckAsync();
        var tool = missing.Tools.Single();
        Assert.True(tool is { Tool: UpdateTool.Winget, IsAvailable: false, IsOptional: false, Failed: false });
        Assert.StartsWith("Nicht verfügbar", tool.Note, StringComparison.Ordinal);
        Assert.Empty(missing.Programs);
        Assert.Empty(Commands.Calls);
        Assert.False(SoftwareUpdateService.Tools().Single().IsAvailable);

        // nothing to update: winget's exit code is not 0, but that is no error
        Commands.Answer("winget", "upgrade --include-unknown", "Es wurde kein installiertes Paket gefunden, das den Eingabekriterien entspricht.\r\n", exitCode: -1978335212);
        var nothing = await SoftwareUpdateService.CheckAsync();
        Assert.True(nothing.Tools.Single() is { IsAvailable: true, Failed: false });
        Assert.Empty(nothing.Programs);
        Assert.Contains(Commands.Calls, call => call.CommandLine == "winget upgrade --include-unknown --disable-interactivity --accept-source-agreements");

        // a failure: its message, no list
        Commands.Answer("winget", "upgrade --include-unknown --disable-interactivity", "", exitCode: -1978335231, error: "Fehler beim Öffnen der Quelle(n).");
        var failed = await SoftwareUpdateService.CheckAsync();
        Assert.True(failed.Tools.Single() is { Failed: true });
        Assert.Contains("Quelle", failed.Tools.Single().Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Homebrew_json_and_mas_lines_are_read()
    {
        const string brew = """
            ==> Auto-updated Homebrew!
            {
              "formulae": [
                { "name": "git", "installed_versions": ["2.46.0", "2.47.0"], "current_version": "2.47.1", "pinned": false },
                { "name": "python@3.12", "installed_versions": ["3.12.7"], "current_version": "3.12.8", "pinned": true, "pinned_version": "3.12.7" }
              ],
              "casks": [
                { "name": "firefox", "installed_versions": "133.0", "current_version": "133.0.3" }
              ]
            }
            """;
        var programs = BrewOutput.Parse(brew);
        Assert.Equal(["git", "python@3.12", "firefox"], programs.Select(program => program.Id));
        Assert.True(programs[0] is { InstalledVersion: "2.47.0", AvailableVersion: "2.47.1", IsCask: false, CanUpdate: true, Source: "Homebrew", Tool: UpdateTool.Homebrew });
        Assert.True(programs[1] is { CanUpdate: false, OnlyAlone: true });
        Assert.True(programs[2] is { IsCask: true, InstalledVersion: "133.0", Source: "Homebrew Cask" });
        Assert.Empty(BrewOutput.Parse("Error: Permission denied"));
        Assert.Empty(BrewOutput.Parse("{ not json"));

        var apps = MasOutput.Parse("497799835 Xcode (16.1 -> 16.2)\n  1295203466  Microsoft Remote Desktop  (10.7.6 -> 10.8.0)\nWarning: something\n");
        Assert.Equal(2, apps.Count);
        Assert.True(apps[0] is { Id: "497799835", Name: "Xcode", InstalledVersion: "16.1", AvailableVersion: "16.2", Tool: UpdateTool.AppStore, Source: "App Store" });
        Assert.Equal("Microsoft Remote Desktop", apps[1].Name);
    }

    [Fact]
    public async Task A_check_is_kept_and_updates_are_recorded_as_final_commands()
    {
        Commands.Install("winget", @"C:\Users\Anna\AppData\Local\Microsoft\WindowsApps\winget.exe");
        Commands.Answer("winget", "upgrade --include-unknown", GermanTable);
        Assert.Null(SoftwareUpdateService.LastCheck());

        var check = await SoftwareUpdateService.CheckAsync();

        Assert.Equal(5, check.Programs.Count);
        Assert.Equal(check.Programs.Select(program => program.Key), SoftwareUpdateService.LastKnownOutdated().Select(program => program.Key));
        Machine.Use(Machine.Current with { }); // the program starts again: the kept file is read
        Assert.Equal(5, SoftwareUpdateService.LastKnownOutdated().Count);

        var firefox = check.Programs.Single(program => program.Id == "Mozilla.Firefox.de");
        var spotify = check.Programs.Single(program => program.Id == "Spotify.Spotify");
        var whatsApp = check.Programs.Single(program => program.Id == "9NKSQGP7F2NH");
        var result = await SoftwareUpdateService.UpdateAsync([firefox, spotify, whatsApp]);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal(RunKind.Programs, result.Run.Kind);
        Assert.Equal("Software-Updates: 3 Programme aktualisiert", result.Run.Summary);
        Assert.All(result.Items, item => Assert.True(item is { Kind: RunItemKind.Command, Revertible: false, BackedUp: false, CleanerId: "updates.winget" }));
        Assert.Contains("133.0 → 133.0.3", result.Items[0].Location, StringComparison.Ordinal);
        var calls = Commands.Calls.Where(call => call.Arguments.Contains("--id")).Select(call => call.CommandLine).ToList();
        Assert.Equal(
        [
            "winget upgrade --id Mozilla.Firefox.de --exact --silent --accept-package-agreements --accept-source-agreements --source winget",
            "winget upgrade --id Spotify.Spotify --exact --silent --accept-package-agreements --accept-source-agreements --source winget --include-unknown",
            "winget upgrade --id 9NKSQGP7F2NH --exact --silent --accept-package-agreements --accept-source-agreements --source msstore",
        ], calls);
        Assert.Equal(["Discord.Discord", "Microsoft.VCRedist.2015+.x64"], SoftwareUpdateService.LastKnownOutdated().Select(program => program.Id));
        Assert.False(RevertService.CanRevert(result.Run));

        // a failed update stays in the list; "Alle aktualisieren" leaves out what is only updated on its own
        Commands.Answer("winget", "upgrade --id Microsoft.VCRedist", "Installer fehlgeschlagen", exitCode: 1);
        var all = await SoftwareUpdateService.UpdateAllAsync();
        Assert.False(all.Succeeded);
        Assert.Single(all.Items);
        Assert.Equal("Software-Updates: 0 von 1 Programm aktualisiert", all.Run.Summary);
        Assert.Equal(2, SoftwareUpdateService.LastKnownOutdated().Count);
    }

    [Fact]
    public async Task Only_programs_of_the_last_check_are_updated_and_ids_must_look_like_ids()
    {
        Commands.Install("winget");
        Commands.Answer("winget", "upgrade --include-unknown", GermanTable);
        await SoftwareUpdateService.CheckAsync();

        await Assert.ThrowsAsync<BusinessException>(() => SoftwareUpdateService.UpdateAsync([]));
        var unknown = new OutdatedProgram { Tool = UpdateTool.Winget, Id = "Evil.Package", Name = "Evil" };
        await Assert.ThrowsAsync<BusinessException>(() => SoftwareUpdateService.UpdateAsync([unknown]));
        Assert.Throws<BusinessException>(() => SoftwareUpdateService.CommandOf(unknown with { Id = "--source=evil" }));
        Assert.Throws<BusinessException>(() => SoftwareUpdateService.CommandOf(unknown with { Id = "a b" }));
        Assert.Throws<BusinessException>(() => SoftwareUpdateService.CommandOf(new OutdatedProgram { Tool = UpdateTool.AppStore, Id = "12ab" }));
        Assert.DoesNotContain(Commands.Calls, call => call.Arguments.Contains("--id"));
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
    }

    [Fact]
    public async Task Homebrew_and_the_App_Store_on_the_macOS_demo_update_one_by_one_and_leave_the_pinned_formula()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var check = await SoftwareUpdateService.CheckAsync();
        Assert.Equal([UpdateTool.Homebrew, UpdateTool.AppStore], check.Tools.Select(tool => tool.Tool));
        Assert.All(check.Tools, tool => Assert.True(tool.IsAvailable));
        Assert.Equal(7, check.Programs.Count);

        var result = await SoftwareUpdateService.UpdateAllAsync();

        Assert.True(result.Succeeded, result.Problem);
        var calls = Commands.Calls.Where(call => call.Arguments.FirstOrDefault() == "upgrade").Select(call => call.CommandLine).ToList();
        Assert.Contains("/opt/homebrew/bin/brew upgrade git", calls);
        Assert.Contains("/opt/homebrew/bin/brew upgrade --cask firefox", calls);
        Assert.Contains("/opt/homebrew/bin/mas upgrade 497799835", calls); // mas is found where Homebrew put it, not only in the PATH
        Assert.DoesNotContain(calls, call => call.Contains("python", StringComparison.Ordinal));
        Assert.Equal(["python@3.12"], SoftwareUpdateService.LastKnownOutdated().Select(program => program.Id));
        await Assert.ThrowsAsync<BusinessException>(() => SoftwareUpdateService.UpdateAsync(SoftwareUpdateService.LastKnownOutdated()));

        // without mas the App Store is "Nicht installiert" (optional), without Homebrew "Nicht verfügbar"
        Commands.Missing("mas");
        Commands.Missing("brew");
        var tools = SoftwareUpdateService.Tools();
        Assert.True(tools.Single(tool => tool.Tool == UpdateTool.AppStore) is { IsAvailable: false, IsOptional: true });
        Assert.StartsWith("Nicht installiert", tools.Single(tool => tool.Tool == UpdateTool.AppStore).Note, StringComparison.Ordinal);
        Assert.StartsWith("Nicht verfügbar", tools.Single(tool => tool.Tool == UpdateTool.Homebrew).Note, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_page_searches_shows_check_boxes_and_keeps_the_choice()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new SoftwareUpdatesPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        Assert.Empty(page.Table.Items);

        await page.SearchAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(7, page.Table.Items.Count);
        Assert.Equal(6, page.Checked.Count); // all but the one that is only updated on its own
        Assert.DoesNotContain("Winget:Discord.Discord", page.Checked);
        Assert.False(page.Message.IsVisible);
        window.Close();
    }
}
