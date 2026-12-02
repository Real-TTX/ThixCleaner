using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using Xunit.Abstractions;

namespace ThixCleaner.Tests;

/// <summary>
/// The read-only analyses against THIS Windows computer (opt-in: THIXCLEANER_E2E_READONLY=1; without it the test returns at once, like ThixDock's
/// EngineEndToEndTests): every cleaner of the catalog analyzed, the health check, the registry scan, the value kinds .NET cannot read, the startup
/// list (with the real "schtasks /query /fo csv /v" and the startup tasks of the packaged apps of "Get-AppxPackage"), the installed programs, the real
/// "winget upgrade" listing parsed, the disk analysis of %TEMP%, the tweaks with their states and the plans both ways (never applied).
///
/// Nothing may change: the machine is this computer (Machine.UseThisComputer) behind guards that refuse every file write outside the test's own
/// data folder, every registry write, every elevated start and every command but the three listings; afterwards a snapshot of %TEMP% (the files older
/// than a day – what the temp cleaner would take), the Run / RunOnce / StartupApproved keys, the uninstall entries, the user's file extensions, the
/// MUI cache, the startup folders, the shortcuts of Start menu and desktop and this user's recycle bin must still hold everything it held before.
/// THIXCLEANER_E2E_REPORT=&lt;file&gt; also writes the summary there.
/// </summary>
public sealed class ReadOnlyEndToEndTests(ITestOutputHelper output)
{
    private const string Variable = "THIXCLEANER_E2E_READONLY";

    private static readonly bool Enabled = Environment.GetEnvironmentVariable(Variable) == "1";

    private readonly StringBuilder _report = new();
    private readonly List<string> _failures = [];

    [Fact]
    public async Task The_read_only_analyses_read_this_computer_and_change_nothing()
    {
        if (!Enabled || !OperatingSystem.IsWindows())
        {
            return; // opt-in, Windows only
        }

        using var data = new TestData();
        ProcessRunner.ForTests = null; // real programs – the guard lets only the two listings through
        Machine.UseThisComputer();
        var refused = new List<string>();
        var real = Machine.Current;
        Machine.Use(real with
        {
            Files = new ReadOnlyFiles(real.Files, data.Folder, refused),
            Registry = new ReadOnlyRegistry(real.Registry, refused),
            Commands = new ListingCommands(real.Commands, refused),
        });

        var before = Snapshot.Take();
        Line($"ThixCleaner read-only end-to-end · {DateTime.Now:yyyy-MM-dd HH:mm} · {Environment.OSVersion} · elevated: {Machine.IsElevated} · this computer: {Machine.IsThisComputer}");
        Line($"%TEMP% = {Machine.Paths[KnownFolder.UserTemp]} · data folder (test) = {Machine.Paths.DataFolder}");

        Step("probes of Info on closed folders", Probes);
        Step("catalog scan (every cleaner)", ScanCatalog);
        Step("health check", HealthCheck);
        Step("registry scan", RegistryScan);
        Step("registry value kinds", RegistryKinds);
        await StepAsync("startup list", StartupList);
        await StepAsync("schtasks raw", SchtasksRaw);
        await StepAsync("programs", Programs);
        await StepAsync("winget raw + parse", WingetRaw);
        await StepAsync("software update check", UpdateCheck);
        Step("disk analysis of %TEMP%", DiskTemp);
        await StepAsync("tweaks (states and plans, nothing applied)", Tweaks);

        var after = Snapshot.Take();
        var gone = before.MissingIn(after);
        Section("Nothing removed");
        Line($"snapshot: {before.Count} entries before, {after.Count} after; gone: {gone.Count}; refused writes/commands: {refused.Count}");
        foreach (var item in gone.Take(50))
        {
            Line($"  GONE {item}");
        }

        foreach (var item in refused)
        {
            Line($"  REFUSED {item}");
        }

        Section("Exceptions");
        foreach (var failure in _failures)
        {
            Line("  " + failure);
        }

        Flush();
        Assert.Empty(refused);
        Assert.Empty(gone);
        Assert.Empty(_failures);
    }

    // ---- The analyses -------------------------------------------------------------------------------------------------

    private void Probes()
    {
        string[] paths =
        [
            @"C:\Windows\ServiceProfiles\NetworkService\AppData",
            @"C:\Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache",
            @"C:\Windows\System32\config\SAM",
            @"C:\Program Files\WindowsApps",
            @"C:\$Recycle.Bin\S-1-5-18",
            @"C:\System Volume Information",
            @"C:\Windows\SoftwareDistribution\DeliveryOptimization",
        ];
        // IFileSystem's contract: a place that may not be looked at is not "nothing" – Info throws UnauthorizedAccessException for it and TryInfo
        // answers "denied"; any other exception is a failure
        foreach (var path in paths)
        {
            try
            {
                var entry = Machine.Files.TryInfo(path, out var denied);
                Line($"  Info({path}) = {(denied ? "denied" : entry is null ? "null" : entry.Kind.ToString())}");
            }
            catch (Exception exception)
            {
                Fail($"Info({path}) threw {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private void ScanCatalog()
    {
        var cleaners = CleanerCatalog.ForThisMachine();
        Line($"{cleaners.Count} cleaners for {Machine.Platform}");
        ScanResult? scan = null;
        try
        {
            scan = ScanService.Scan(new ScanRequest { Cleaners = cleaners, ProfileName = "e2e" });
        }
        catch (Exception exception)
        {
            Fail($"ScanService.Scan(all) threw {exception.GetType().Name}: {exception.Message}");
        }

        if (scan is null)
        {
            // which cleaner breaks the analysis
            foreach (var cleaner in cleaners)
            {
                try
                {
                    ScanService.Scan(new ScanRequest { Cleaners = [cleaner] });
                }
                catch (Exception exception)
                {
                    Fail($"ScanService.Scan({cleaner.Id}) threw {exception.GetType().Name}: {exception.Message}");
                }
            }

            scan = new ScanResult
            {
                Findings = [.. cleaners.Select(cleaner => TryScan(cleaner)).OfType<ScanFinding>()],
            };
        }

        Line($"{"cleaner",-32} {"state",-10} {"files",8} {"bytes",14} {"rows",7} {"kept",5} unreadable roots");
        foreach (var finding in scan.Findings)
        {
            var roots = finding.Locations.Where(location => location.Kind == ScanLocationKind.Files).Select(location => location.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var databases = finding.Locations.Where(location => location.Kind == ScanLocationKind.Database).Select(location => $"{location.Path}{(location.Unreadable ? " (unreadable)" : "")}").ToList();
            Line($"{finding.Cleaner.Id,-32} {finding.State,-10} {finding.Files,8} {finding.Bytes,14:N0} {finding.Entries,7} {finding.Kept,5} {finding.HasUnreadable,-5} {string.Join(" | ", roots.Concat(databases))}");
            if (finding.Cleaner.Action == CleanerAction.RecycleBin)
            {
                var entries = finding.Locations.Where(location => location.Kind == ScanLocationKind.Entry).ToList();
                Line($"    recycle bin: {entries.Count} entries, {entries.Count(entry => entry.OriginalPath.Length > 0)} with an original path, {entries.Count(entry => entry.CompanionPath.Length > 0)} with $I, bins: {string.Join(", ", entries.Select(entry => entry.Root).Distinct())}");
            }
        }

        Line($"total: {scan.Findings.Sum(finding => finding.Files)} files, {scan.Findings.Sum(finding => finding.Bytes):N0} bytes");

        // the age rules look at the last write only: a file copied or unpacked today keeps the old time of its source
        foreach (var cleaner in cleaners.Where(cleaner => cleaner.Rules.Any(rule => rule.MinAge is not null)))
        {
            int young = 0;
            long bytes = 0;
            var since = DateTimeOffset.UtcNow.AddDays(-1);
            foreach (var rule in cleaner.Rules.Where(rule => rule.MinAge is not null))
            {
                foreach (var root in FileRules.Roots(rule))
                {
                    foreach (var entry in FileRules.Matches(rule, root, (_, _) => { }).Where(entry => entry.CreationTime > since))
                    {
                        young++;
                        bytes += entry.Length;
                    }
                }
            }

            Line($"  age rule of {cleaner.Id}: {young} files ({bytes:N0} bytes) taken although created within the last 24 h");
        }
    }

    private ScanFinding? TryScan(CleanerDefinition cleaner)
    {
        try
        {
            return ScanService.Scan(new ScanRequest { Cleaners = [cleaner] }).Findings.FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void HealthCheck()
    {
        var report = HealthCheckService.Check();
        foreach (var section in new[] { report.Privacy, report.Space, report.Speed, report.Security })
        {
            Line($"  {section.Area}: {section.State} · {section.Headline} · {section.Detail}");
            foreach (var line in section.Lines.Take(8))
            {
                Line($"      {line}");
            }
        }
    }

    private void RegistryScan()
    {
        var watch = Stopwatch.StartNew();
        var issues = RegistryScanService.Scan();
        Line($"{issues.Count} issues in {watch.Elapsed.TotalSeconds:N1} s");
        foreach (var issue in issues)
        {
            var where = issue.Path.Length > 0 ? issue.Path : issue.ValueName.Length > 0 ? $@"{issue.Key}\[{issue.ValueName}]" : issue.Key;
            Line($"  {issue.Type,-22} {issue.Risk,-7} admin={issue.RequiresAdmin,-5} {where}");
            Line($"      target: {issue.Target} · {issue.Reason}");
        }
    }

    private async Task StartupList()
    {
        var list = await StartupService.ListAsync();
        Line($"{list.Entries.Count} entries");
        foreach (var entry in list.Entries)
        {
            var approved = entry.ApprovedKey is { } key ? Machine.Registry.GetValue(key, entry.ValueName)?.Bytes is { } bytes ? Convert.ToHexString(bytes) : "(none)" : "-";
            Line($"  {entry.Name,-34} {entry.Source,-14} {entry.Scope,-9} {entry.State,-9} approved={approved,-26} exists={entry.ProgramExists?.ToString() ?? "?",-5} impact={entry.Impact,-6} publisher={entry.Publisher}");
            Line($"      {entry.Location} · {entry.Command}");
        }

        foreach (var note in list.Notes)
        {
            Line($"  NOTE {note}");
        }

        // what Task Manager shows besides the Run keys: the startup tasks of packaged apps – every task Windows keeps a state for (the value "State"
        // of SystemAppData) must be in the list, unless its package is gone (then its manifest is gone too)
        var packaged = list.Entries.Where(entry => entry.Source == StartupSource.PackagedApp).ToList();
        Line($"{packaged.Count} startup tasks of packaged apps");
        foreach (var entry in packaged)
        {
            Line($"  PACKAGED {entry.Name} · {entry.TaskState} · {entry.PackageFamilyName} \\ {entry.TaskId} · publisher={entry.Publisher} · exists={entry.ProgramExists?.ToString() ?? "?"} · impact={entry.Impact} · {entry.ProgramPath}");
        }

        // the packages installed now: a state of a task their manifest still declares (read as text, not through the parser under test) must be listed
        var installed = AppPackages.Parse((await Machine.Commands.RunAsync("powershell", AppPackages.ListArguments)).Output);
        foreach (var package in Machine.Registry.SubKeyNames(StartupService.PackagedStateRoot))
        {
            foreach (var task in Machine.Registry.SubKeyNames(RegistryPath.Combine(StartupService.PackagedStateRoot, package)))
            {
                var key = StartupService.PackagedStateKey(package, task);
                if (Machine.Registry.GetValue(key, StartupService.PackagedStateValue) is not { Number: { } state })
                {
                    continue;
                }

                var listed = packaged.Any(entry => entry.PackageFamilyName.Equals(package, StringComparison.OrdinalIgnoreCase) && entry.TaskId.Equals(task, StringComparison.OrdinalIgnoreCase));
                Line($"  STATE {package} \\ {task} State={state} · {(listed ? "listed" : "NOT LISTED")}");
                if (!listed && DeclaresTask(installed, package, task))
                {
                    Fail($"The startup task {package} \\ {task} (State={state}) of an installed package is not in the startup list");
                }
            }
        }
    }

    /// <summary>Whether the installed package of that family declares the task in its AppxManifest.xml (the text itself, not the parser of AppPackages).</summary>
    private static bool DeclaresTask(IReadOnlyList<AppPackages.Package> installed, string familyName, string taskId)
    {
        var package = installed.FirstOrDefault(candidate => candidate.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase));
        if (package is null)
        {
            return false;
        }

        try
        {
            var manifest = File.ReadAllText(Path.Combine(package.Location, AppPackages.ManifestName));
            return manifest.Contains($"TaskId=\"{taskId}\"", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The kinds .NET cannot read come raw (type number + bytes): HARDWARE\DESCRIPTION\System holds a REG_FULL_RESOURCE_DESCRIPTOR.</summary>
    private void RegistryKinds()
    {
        foreach (var key in new[] { @"HKLM\HARDWARE\DESCRIPTION\System", @"HKLM\HARDWARE\RESOURCEMAP\System Resources\Physical Memory" })
        {
            var names = Machine.Registry.ValueNames(key);
            var values = Machine.Registry.Values(key);
            Line($"  {key}: {names.Count} names, {values.Count} values read");
            foreach (var value in values)
            {
                Line($"    {(value.Name.Length == 0 ? "(Standard)" : value.Name)} = {value.Kind}{(value.RawType is { } type ? $" (type {type})" : "")}, {value.ByteSize} bytes");
            }

            if (names.Count != values.Count)
            {
                Fail($"{key}: {names.Count - values.Count} values could not be read");
            }
        }

        if (Machine.Registry.GetValue(@"HKLM\HARDWARE\DESCRIPTION\System", "Configuration Data") is { } descriptor
            && descriptor is not { Kind: RegistryKind.Raw, RawType: 9, Bytes.Length: > 0 })
        {
            Fail($"Configuration Data read as {descriptor.Kind} {descriptor.RawType}, not as REG_FULL_RESOURCE_DESCRIPTOR (9)");
        }
    }

    private async Task SchtasksRaw()
    {
        var result = await Machine.Commands.RunAsync("schtasks", ["/query", "/fo", "csv", "/v"]);
        var text = result.Output;
        var header = text.Split('\n').FirstOrDefault(line => line.Trim().Length > 0) ?? "";
        Line($"exit {result.ExitCode}, {text.Length} chars, U+FFFD: {text.Count(c => c == '\uFFFD')}, other non-ASCII: {text.Count(c => c > 127 && c != '\uFFFD')}");
        Line($"header: {header.Trim()}");
        var rows = ScheduledTaskOutput.Parse(text);
        var logOn = rows.Where(row => row.StartsAtLogOn).ToList();
        Line($"{rows.Count} tasks parsed, {logOn.Count} with a log-on trigger ({logOn.Count(row => !row.Path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase))} outside \\Microsoft\\Windows\\)");
        foreach (var row in logOn)
        {
            Line($"  {row.Path} · enabled={row.IsEnabled} · runAs={row.RunAs} · author={row.Author} · {row.ScheduleType} · {row.Command}");
        }

        foreach (var row in rows.Where(row => row.Command.Contains('\uFFFD') || row.Path.Contains('\uFFFD')).Take(10))
        {
            Line($"  MANGLED {row.Path} · {row.Command}");
        }
    }

    private async Task Programs()
    {
        var programs = await ProgramService.ListAsync();
        Line($"{programs.Count} programs; orphaned: {programs.Count(program => program.IsOrphaned)}; uninstaller missing: {programs.Count(program => program.UninstallerExists == false)}; uninstaller unknown: {programs.Count(program => program.UninstallerExists is null)}; cannot uninstall: {programs.Count(program => !program.CanUninstall)}");
        foreach (var program in programs.Where(program => program.IsOrphaned || program.UninstallerExists != true || !program.CanUninstall))
        {
            Line($"  {program.Name} {program.Version} · {program.Scope}{(program.Is32Bit ? " 32-bit" : "")} · orphaned={program.IsOrphaned} · uninstaller={program.UninstallerExists?.ToString() ?? "?"} · location={program.InstallLocation} ({program.InstallLocationExists?.ToString() ?? "?"}) · canUninstall={program.CanUninstall} · {program.UninstallCommand}");
        }
    }

    private async Task WingetRaw()
    {
        var watch = Stopwatch.StartNew();
        var result = await Machine.Commands.RunAsync("winget", ["upgrade", "--include-unknown", "--disable-interactivity", "--accept-source-agreements"]);
        Line($"exit {result.ExitCode} in {watch.Elapsed.TotalSeconds:N1} s, {result.Output.Length} chars, U+FFFD: {result.Output.Count(c => c == '\uFFFD')}, error: {result.Error.Trim()}");
        var lines = result.Output.Replace("\r\n", "\n").Split('\n');
        foreach (var line in lines.Select(line => line[(line.LastIndexOf('\r') + 1)..].TrimEnd()).Where(line => line.Length > 0 && !line.Contains('█') && !line.Contains('▒')))
        {
            Line($"  | {line}");
        }

        var parsed = WingetOutput.Parse(result.Output);
        Line($"parsed {parsed.Count} rows; table: {WingetOutput.HasTable(result.Output)}; nothing-to-update text: {WingetOutput.SaysNothingToUpdate(result.Output)}");
        foreach (var program in parsed)
        {
            Line($"  -> name=[{program.Name}] id=[{program.Id}] installed=[{program.InstalledVersion}] available=[{program.AvailableVersion}] source=[{program.Source}] truncated={program.IsTruncated} canUpdate={program.CanUpdate} onlyAlone={program.OnlyAlone}");
        }
    }

    private async Task UpdateCheck()
    {
        var check = await SoftwareUpdateService.CheckAsync();
        foreach (var tool in check.Tools)
        {
            Line($"  tool {tool.Tool}: available={tool.IsAvailable} failed={tool.Failed} path={tool.Path} note={tool.Note}");
        }

        Line($"  {check.Programs.Count} outdated programs");
        var security = HealthCheckService.SecurityOf(check, SoftwareUpdateService.Tools());
        Line($"  health check: {security.State} · {security.Headline} · {security.Detail}");
    }

    /// <summary>The tweaks of this computer: their states and the plans both ways – read only, nothing is applied (the guards refuse every write).</summary>
    private async Task Tweaks()
    {
        var list = await TweakService.ListAsync();
        Line($"Windows {list.SystemVersion} · {list.Entries.Count} tweaks, {list.NotAvailable} not available here");
        if (list.SystemVersion is null)
        {
            Fail("the version of Windows could not be read");
        }

        foreach (var entry in list.Entries)
        {
            Line($"  {entry.Id,-40} {entry.State,-12} {string.Join(" | ", entry.Changes.Select(change => $"{change.Change.Name}={change.Now}"))} {entry.Reason}");
        }

        var available = list.Available.Select(entry => entry.Id).ToList();
        foreach (var side in new[] { TweakSide.Applied, TweakSide.Default })
        {
            var plan = await TweakService.PlanAsync(available, side);
            Line($"  plan {side}: {plan.Steps.Count} changes, {plan.Skipped.Count} left out, admin={plan.NeedsAdmin}, final={plan.IsFinal}");
            foreach (var step in plan.Steps)
            {
                Line($"    {step.Tweak.Id}: {step.Place} › {step.Name}: {step.Before} → {step.After}");
            }
        }
    }

    private void DiskTemp()
    {
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        var scan = DiskAnalyzerService.Scan(temp);
        Line($"{scan.Label}: {scan.FileCount} files, {scan.FolderCount} folders, {scan.TotalBytes:N0} bytes, {scan.LinkCount} links, {scan.UnreadableCount} unreadable, {scan.Duration.TotalSeconds:N1} s");
        foreach (var category in scan.Categories.Where(category => category.Bytes > 0))
        {
            Line($"  {category.Category}: {category.Bytes:N0} bytes");
        }
    }

    // ---- Plumbing -----------------------------------------------------------------------------------------------------

    private void Step(string name, Action action)
    {
        Section(name);
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Fail($"{name} threw {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}");
        }
    }

    private async Task StepAsync(string name, Func<Task> action)
    {
        Section(name);
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            Fail($"{name} threw {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}");
        }
    }

    private void Fail(string message)
    {
        _failures.Add(message);
        Line("  !! " + message);
    }

    private void Section(string name) => Line($"\n== {name}");

    private void Line(string text) => _report.AppendLine(text);

    private void Flush()
    {
        var text = _report.ToString();
        output.WriteLine(text);
        if (Environment.GetEnvironmentVariable("THIXCLEANER_E2E_REPORT") is { Length: > 0 } file)
        {
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }
    }

    // ---- Guards -------------------------------------------------------------------------------------------------------

    /// <summary>The files of this computer for reading; a write only inside the test's own data folder, everything else is refused and recorded.</summary>
    private sealed class ReadOnlyFiles(IFileSystem inner, string allowed, List<string> refused) : IFileSystem
    {
        public FileEntry? Info(string path) => inner.Info(path);

        public bool FileExists(string path) => inner.FileExists(path);

        public bool FolderExists(string path) => inner.FolderExists(path);

        public IEnumerable<FileEntry> List(string folder) => inner.List(folder);

        public IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default) =>
            inner.Enumerate(folder, recursive, onError, cancellationToken);

        public long SizeOf(string path, CancellationToken cancellationToken = default) => inner.SizeOf(path, cancellationToken);

        public Stream OpenRead(string path) => inner.OpenRead(path);

        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);

        public string ReadAllText(string path) => inner.ReadAllText(path);

        public IReadOnlyList<DriveSpace> Drives() => inner.Drives();

        // where a path really is (SafetyGuard and the duplicates ask): the computer's answer, not the interface's default (the path itself)
        public string? FinalPath(string path) => inner.FinalPath(path);

        public void CreateFolder(string path) => Allow(nameof(CreateFolder), path, () => inner.CreateFolder(path));

        public void MoveFile(string source, string target) => Allow(nameof(MoveFile), source, () => Allow(nameof(MoveFile), target, () => inner.MoveFile(source, target)));

        public void CopyFile(string source, string target, bool overwrite = false) => Allow(nameof(CopyFile), target, () => inner.CopyFile(source, target, overwrite));

        public void DeleteFile(string path) => Allow(nameof(DeleteFile), path, () => inner.DeleteFile(path));

        public bool DeleteEmptyFolder(string path)
        {
            var done = false;
            Allow(nameof(DeleteEmptyFolder), path, () => done = inner.DeleteEmptyFolder(path));
            return done;
        }

        public void DeleteFolder(string path) => Allow(nameof(DeleteFolder), path, () => inner.DeleteFolder(path));

        public void WriteAllBytes(string path, byte[] bytes) => Allow(nameof(WriteAllBytes), path, () => inner.WriteAllBytes(path, bytes));

        public void WriteAllText(string path, string text) => Allow(nameof(WriteAllText), path, () => inner.WriteAllText(path, text));

        public void AppendAllText(string path, string text) => Allow(nameof(AppendAllText), path, () => inner.AppendAllText(path, text));

        private void Allow(string action, string path, Action write)
        {
            if (!MachinePath.IsAtOrInside(path, allowed))
            {
                lock (refused)
                {
                    refused.Add($"{action} {path}");
                }

                throw new InvalidOperationException($"Read-only end-to-end test: {action} {path} refused.");
            }

            write();
        }
    }

    /// <summary>The registry of this computer for reading; every write is refused and recorded.</summary>
    private sealed class ReadOnlyRegistry(IRegistry inner, List<string> refused) : IRegistry
    {
        public bool KeyExists(string key) => inner.KeyExists(key);

        public IReadOnlyList<string> SubKeyNames(string key) => inner.SubKeyNames(key);

        public IReadOnlyList<RegistryValue> Values(string key) => inner.Values(key);

        public IReadOnlyList<string> ValueNames(string key) => inner.ValueNames(key);

        public RegistryValue? GetValue(string key, string name) => inner.GetValue(key, name);

        public void SetValue(string key, RegistryValue value) => Refuse($"SetValue {key}\\{value.Name}");

        public bool DeleteValue(string key, string name) => Refuse($"DeleteValue {key}\\{name}");

        public void CreateKey(string key) => Refuse($"CreateKey {key}");

        public bool DeleteKey(string key) => Refuse($"DeleteKey {key}");

        private bool Refuse(string what)
        {
            lock (refused)
            {
                refused.Add(what);
            }

            throw new InvalidOperationException($"Read-only end-to-end test: {what} refused.");
        }
    }

    /// <summary>
    /// Only "schtasks /query …", "winget upgrade --…" (the listing, no package) and the Get-AppxPackage listing of <see cref="AppPackages.ListArguments"/>
    /// run; everything else and every elevated start is refused.
    /// </summary>
    private sealed class ListingCommands(ICommandRunner inner, List<string> refused) : ICommandRunner
    {
        public string? Find(string program) => inner.Find(program);

        public Task<ProcessResult> RunAsync(string program, IReadOnlyList<string> arguments, Action<string>? onLine = null, CancellationToken cancellationToken = default)
        {
            var name = Path.GetFileNameWithoutExtension(program).ToLowerInvariant();
            var listing = name switch
            {
                "schtasks" => arguments.Count > 0 && arguments[0].Equals("/query", StringComparison.OrdinalIgnoreCase)
                              && !arguments.Any(argument => argument.Equals("/change", StringComparison.OrdinalIgnoreCase) || argument.Equals("/delete", StringComparison.OrdinalIgnoreCase)),
                "winget" => arguments.Count > 0 && arguments[0] == "upgrade" && arguments.Skip(1).All(argument => argument is "--include-unknown" or "--disable-interactivity" or "--accept-source-agreements"),
                "powershell" => arguments.SequenceEqual(AppPackages.ListArguments),
                _ => false,
            };
            if (!listing)
            {
                lock (refused)
                {
                    refused.Add($"run {program} {string.Join(' ', arguments)}");
                }

                throw new InvalidOperationException($"Read-only end-to-end test: {program} refused.");
            }

            return inner.RunAsync(program, arguments, onLine, cancellationToken);
        }

        public Task<ProcessResult> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            lock (refused)
            {
                refused.Add($"elevated {program} {string.Join(' ', arguments)}");
            }

            throw new InvalidOperationException($"Read-only end-to-end test: elevated {program} refused.");
        }
    }

    // ---- The snapshot -------------------------------------------------------------------------------------------------

    /// <summary>What must still be there afterwards: names of files, registry values and keys (with their data for the startup keys).</summary>
    [SupportedOSPlatform("windows")]
    private sealed class Snapshot
    {
        private static readonly string[] ValueKeys =
        [
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs",
            RegistryScanService.MuiCacheKey,
        ];

        private static readonly string[] SubKeyKeys =
        [
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths",
            RegistryScanService.UserClasses,
        ];

        private readonly HashSet<string> _entries = new(StringComparer.OrdinalIgnoreCase);

        public int Count => _entries.Count;

        public static Snapshot Take()
        {
            var snapshot = new Snapshot();
            var cutoff = DateTime.UtcNow.AddDays(-1);
            var temp = Path.GetTempPath();
            foreach (var file in Files(temp, recursive: true))
            {
                if (file.LastWriteTimeUtc < cutoff && !IsOwnTemp(file.FullName, temp))
                {
                    snapshot._entries.Add("temp " + file.FullName);
                }
            }

            foreach (var folder in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                         Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                         Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Recent),
                     })
            {
                foreach (var file in Files(folder, recursive: !folder.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase)))
                {
                    snapshot._entries.Add("file " + file.FullName);
                }
            }

            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            foreach (var drive in DriveInfo.GetDrives().Where(drive => drive is { IsReady: true, DriveType: DriveType.Fixed }))
            {
                var bin = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", identity.User?.Value ?? "-");
                foreach (var entry in Entries(bin))
                {
                    snapshot._entries.Add("bin " + entry);
                }
            }

            foreach (var key in ValueKeys)
            {
                using var opened = Open(key);
                foreach (var name in opened?.GetValueNames() ?? [])
                {
                    var data = opened!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var text = data is byte[] bytes ? Convert.ToHexString(bytes) : data is string[] lines ? string.Join("|", lines) : data?.ToString();
                    // the MUI cache and the shared DLL counters may grow meanwhile; the startup keys must stay exactly as they are
                    snapshot._entries.Add(key.Contains("MuiCache", StringComparison.OrdinalIgnoreCase) || key.Contains("SharedDLLs", StringComparison.OrdinalIgnoreCase)
                        ? $"value {key}\\{name}"
                        : $"value {key}\\{name}={text}");
                }
            }

            foreach (var key in SubKeyKeys)
            {
                using var opened = Open(key);
                foreach (var name in opened?.GetSubKeyNames() ?? [])
                {
                    if (key != RegistryScanService.UserClasses || name.StartsWith('.'))
                    {
                        snapshot._entries.Add($"key {key}\\{name}");
                    }
                }
            }

            // the state of every startup task of a packaged app (what "Aktivieren" / "Deaktivieren" would write)
            using var packages = Open(StartupService.PackagedStateRoot);
            foreach (var package in packages?.GetSubKeyNames() ?? [])
            {
                using var tasks = packages!.OpenSubKey(package);
                foreach (var task in tasks?.GetSubKeyNames() ?? [])
                {
                    using var opened = tasks!.OpenSubKey(task);
                    if (opened?.GetValue(StartupService.PackagedStateValue) is int state)
                    {
                        snapshot._entries.Add($"value {StartupService.PackagedStateKey(package, task)}\\State={state}");
                    }
                }
            }

            return snapshot;
        }

        public List<string> MissingIn(Snapshot after) => [.. _entries.Where(entry => !after._entries.Contains(entry)).Order(StringComparer.OrdinalIgnoreCase)];

        /// <summary>The test's own data folder and the copies of browser databases the analysis makes (both its own, removed by it).</summary>
        private static bool IsOwnTemp(string path, string temp) =>
            path.StartsWith(Path.Combine(temp, "thixcleaner-tests"), StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(Path.Combine(temp, "thixcleaner-sqlite"), StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<FileInfo> Files(string folder, bool recursive)
        {
            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                return [];
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            try
            {
                return [.. new DirectoryInfo(folder).EnumerateFiles("*", options)];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        private static IEnumerable<string> Entries(string folder)
        {
            try
            {
                return Directory.Exists(folder) ? [.. Directory.EnumerateFileSystemEntries(folder)] : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        private static RegistryKey? Open(string key)
        {
            var hive = key.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                return root.OpenSubKey(key[(key.IndexOf('\\') + 1)..], writable: false);
            }
            catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }
    }
}
