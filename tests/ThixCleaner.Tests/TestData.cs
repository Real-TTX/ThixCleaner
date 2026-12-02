using MatCloud.Contract;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Platform;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixCleaner.Tests;

/// <summary>
/// Every test gets its own data folder, a token store in memory, no machine policies and no programs: nothing a test does touches the real
/// settings, Keychain, registry values or files of this computer, no program runs (<see cref="ProcessRunner.ForTests"/>), no file is opened,
/// shown or moved to the trash by the system (<see cref="FileSystemActions.ForTests"/>), and no address or folder opens
/// (<see cref="Ui.OpenExternalForTests"/>). ThixCleaner deletes things: a test never cleans, fixes, uninstalls or updates anything on this
/// computer – the machine of every test is an empty one in memory (<see cref="MachineContext.InMemory"/>); a test uses the demo computer or a
/// sandbox below the temp folder (<see cref="Sandbox"/>) instead.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixcleaner-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        CleanerStore.Close();
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real ThixLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = _ => { }; // never a real browser or folder
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        SyncService.ResetForTests();
        // never a real program: every program answers "done"
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        // never this computer: an empty machine in memory (a test fills it, or uses the demo or a sandbox of its own)
        Machine.Use(MachineContext.InMemory());
        ElevationService.ProgramPathForTests = "ThixCleaner";
        BackupService.ForgetActiveRunsForTests();
    }

    public string Folder { get; }

    /// <summary>
    /// A folder of real files for the tests of <see cref="PhysicalFileSystem"/>, outside the data folder (ThixCleaner never removes from its own
    /// data): made on first use, deleted with the test (links inside are removed as links).
    /// </summary>
    public string Sandbox => _sandbox ??= Directory.CreateDirectory(Folder + "-sandbox").FullName;

    private string? _sandbox;

    /// <summary>What the system would have done (open, reveal, trash, delete) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    public void Dispose()
    {
        SyncService.Stop();
        ProcessRunner.ForTests = null;
        Machine.Use(MachineContext.InMemory());
        ElevationService.ProgramPathForTests = null;
        CleanerStore.Close();
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = null;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
            if (_sandbox is not null)
            {
                // never through a link: links of the sandbox go as links
                new PhysicalFileSystem().DeleteFolder(_sandbox);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
