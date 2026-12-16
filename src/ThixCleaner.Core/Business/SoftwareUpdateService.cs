using System.Text.Json;
using System.Text.RegularExpressions;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Software-Updates" (docs/DESIGN.md › Software updates): which installed programs have a newer version – winget on Windows ("winget upgrade
/// --include-unknown …", parsed by <see cref="WingetOutput"/>), Homebrew ("brew outdated --json=v2", <see cref="BrewOutput"/>) and the App Store
/// ("mas outdated", <see cref="MasOutput"/>, only when mas is installed) on macOS; a missing tool is "Nicht verfügbar". Updating one, the chosen or
/// all is a run of kind Programs with one command item per program (an update cannot be undone). The last check is kept
/// (<see cref="LastCheck"/>, <see cref="LastKnownOutdated"/>; also in software-updates.json of the data folder) for the health check ("Sicherheit").
/// </summary>
public static partial class SoftwareUpdateService
{
    public const string CleanerId = "updates";

    private const string CacheFile = "software-updates.json";

    private static readonly object Gate = new();
    private static (MachineContext Machine, UpdateCheck? Check)? _cache;

    /// <summary>The tools this system uses for updates, and whether they are there (only looked up, nothing runs).</summary>
    public static IReadOnlyList<UpdateToolState> Tools() => Machine.IsWindows
        ? [StateOf(UpdateTool.Winget, Machine.Commands.Find("winget"))]
        : [StateOf(UpdateTool.Homebrew, FindBrew()), StateOf(UpdateTool.AppStore, FindMas())];

    /// <summary>The last "Nach Updates suchen" on this machine (null: never).</summary>
    public static UpdateCheck? LastCheck()
    {
        lock (Gate)
        {
            if (_cache is { } cache && ReferenceEquals(cache.Machine, Machine.Current))
            {
                return cache.Check;
            }
        }

        var check = ReadCache();
        lock (Gate)
        {
            _cache = (Machine.Current, check);
        }

        return check;
    }

    /// <summary>The outdated programs of the last check (empty: none, or never checked – <see cref="LastCheck"/> tells).</summary>
    public static IReadOnlyList<OutdatedProgram> LastKnownOutdated() => LastCheck()?.Programs ?? [];

    /// <summary>Asks every tool of this system which programs have a newer version, and keeps the answer.</summary>
    public static async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken = default)
    {
        var programs = new List<OutdatedProgram>();
        var tools = new List<UpdateToolState>();
        if (Machine.IsWindows)
        {
            tools.Add(await CheckWingetAsync(programs, cancellationToken).ConfigureAwait(false));
        }
        else
        {
            tools.Add(await CheckBrewAsync(programs, cancellationToken).ConfigureAwait(false));
            tools.Add(await CheckMasAsync(programs, cancellationToken).ConfigureAwait(false));
        }

        var check = new UpdateCheck
        {
            CheckedAt = AppClock.Stamp(),
            Programs = [.. programs.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase)],
            Tools = tools,
        };
        Keep(check);
        return check;
    }

    /// <summary>
    /// Updates the given programs of the last check, one after the other – one run, one command item each ("Aktualisiert", final). The ids must come
    /// from the last check (nothing else is passed to a tool). Those that worked leave the list of the last check.
    /// </summary>
    public static async Task<ChangeResult> UpdateAsync(IReadOnlyList<OutdatedProgram> programs, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var known = LastKnownOutdated().ToDictionary(program => program.Key, StringComparer.OrdinalIgnoreCase);
        var chosen = programs.Select(program => known.GetValueOrDefault(program.Key)).OfType<OutdatedProgram>().DistinctBy(program => program.Key).ToList();
        if (chosen.Count == 0)
        {
            throw new BusinessException(programs.Count == 0
                ? T("Bitte zuerst Programme auswählen.", "Please select programs first.")
                : T("Diese Programme kennt die letzte Suche nicht – bitte noch einmal nach Updates suchen.", "The last check does not know these programs – please check for updates again."));
        }

        if (chosen.FirstOrDefault(program => !program.CanUpdate) is { } blocked)
        {
            throw new BusinessException(F("„{0}“ lässt sich hier nicht aktualisieren: {1}", "“{0}” cannot be updated here: {1}", blocked.Name, blocked.Note));
        }

        var session = BackupService.BeginRun(new RunStart(RunKind.Programs));
        var updated = new List<string>();
        try
        {
            for (var index = 0; index < chosen.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var program = chosen[index];
                progress?.Report(F("Aktualisiere „{0}“ ({1} von {2}) …", "Updating “{0}” ({1} of {2}) …", program.Name, index + 1, chosen.Count));
                var (tool, arguments) = CommandOf(program);
                var description = F("„{0}“ aktualisiert: {1} → {2} ({3})", "“{0}” updated: {1} → {2} ({3})", program.Name, program.InstalledVersion, program.AvailableVersion, Of(program.Tool));
                var options = new ItemOptions
                {
                    CleanerId = $"{CleanerId}.{program.Tool.ToString().ToLowerInvariant()}",
                    Kind = RunItemKind.Command,
                    Message = T("Aktualisiert – ein Update lässt sich nicht rückgängig machen.", "Updated – an update cannot be undone."),
                };
                var item = await session.RunCommandAsync(description, tool, arguments, options, cancellationToken).ConfigureAwait(false);
                if (item.Outcome == RunItemOutcome.Removed)
                {
                    updated.Add(program.Key);
                }
            }
        }
        catch (OperationCanceledException)
        {
            Forget(updated);
            session.Complete(RunOutcome.Cancelled, F("Software-Updates: {0} aktualisiert – abgebrochen", "Software updates: {0} updated – cancelled",
                GermanText.Count(updated.Count, T("Programm", "program"), T("Programme", "programs"))));
            throw;
        }
        catch (Exception exception)
        {
            Forget(updated);
            BackupService.Abort(session, exception);
            throw;
        }

        Forget(updated);
        var summary = updated.Count == chosen.Count
            ? F("Software-Updates: {0} aktualisiert", "Software updates: {0} updated", GermanText.Count(updated.Count, T("Programm", "program"), T("Programme", "programs")))
            : F("Software-Updates: {0} von {1} aktualisiert", "Software updates: {0} of {1} updated",
                GermanText.Count(updated.Count), GermanText.Count(chosen.Count, T("Programm", "program"), T("Programmen", "programs")));
        var run = session.Complete(summary: summary);
        return new ChangeResult(run, session.Items);
    }

    /// <summary>"Alle aktualisieren": every program of the last check that can be updated and is not to be updated only on its own.</summary>
    public static Task<ChangeResult> UpdateAllAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var all = LastKnownOutdated().Where(program => program is { CanUpdate: true, OnlyAlone: false }).ToList();
        if (all.Count == 0)
        {
            throw new BusinessException(T("Die letzte Suche kennt kein Programm, das sich aktualisieren ließe.", "The last check knows no program that could be updated."));
        }

        return UpdateAsync(all, progress, cancellationToken);
    }

    /// <summary>
    /// The command of an update: "winget upgrade --id &lt;id&gt; --exact --silent --accept-package-agreements --accept-source-agreements" (+ the source,
    /// "--include-unknown" for an unknown version), "brew upgrade [--cask] &lt;name&gt;", "mas upgrade &lt;id&gt;".
    /// </summary>
    public static (string Program, IReadOnlyList<string> Arguments) CommandOf(OutdatedProgram program)
    {
        EnsureSafeId(program);
        switch (program.Tool)
        {
            case UpdateTool.Winget:
                List<string> arguments = ["upgrade", "--id", program.Id, "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements"];
                if (program.Source is "winget" or "msstore")
                {
                    arguments.AddRange(["--source", program.Source]);
                }

                if (!program.InstalledVersion.Any(char.IsAsciiDigit))
                {
                    arguments.Add("--include-unknown");
                }

                return ("winget", arguments);
            case UpdateTool.Homebrew:
                return (FindBrew() ?? "brew", program.IsCask ? ["upgrade", "--cask", program.Id] : ["upgrade", program.Id]);
            default:
                return (FindMas() ?? "mas", ["upgrade", program.Id]);
        }
    }

    /// <summary>"winget", "Homebrew", "App Store".</summary>
    public static string Of(UpdateTool tool) => tool switch
    {
        UpdateTool.Winget => "winget",
        UpdateTool.Homebrew => "Homebrew",
        _ => "App Store",
    };

    // ---- The tools ------------------------------------------------------------------------------------------------

    private static async Task<UpdateToolState> CheckWingetAsync(List<OutdatedProgram> programs, CancellationToken cancellationToken)
    {
        var path = Machine.Commands.Find("winget");
        if (path is null)
        {
            return StateOf(UpdateTool.Winget, null);
        }

        var result = await Machine.Commands.RunAsync("winget", ["upgrade", "--include-unknown", "--disable-interactivity", "--accept-source-agreements"],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var found = WingetOutput.Parse(result.Output);
        programs.AddRange(found);
        if (found.Count > 0 || result.Succeeded || WingetOutput.HasTable(result.Output) || WingetOutput.SaysNothingToUpdate(result.Output))
        {
            return StateOf(UpdateTool.Winget, path);
        }

        return StateOf(UpdateTool.Winget, path) with { Failed = true, Note = F("winget meldete einen Fehler ({0}): {1}", "winget reported an error ({0}): {1}", result.ExitCode, Shorten(result.Message)) };
    }

    private static async Task<UpdateToolState> CheckBrewAsync(List<OutdatedProgram> programs, CancellationToken cancellationToken)
    {
        var path = FindBrew();
        if (path is null)
        {
            return StateOf(UpdateTool.Homebrew, null);
        }

        var result = await Machine.Commands.RunAsync(path, ["outdated", "--json=v2"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Output.Contains('{'))
        {
            programs.AddRange(BrewOutput.Parse(result.Output));
            return StateOf(UpdateTool.Homebrew, path);
        }

        return StateOf(UpdateTool.Homebrew, path) with { Failed = !result.Succeeded, Note = result.Succeeded ? "" : F("brew meldete einen Fehler: {0}", "brew reported an error: {0}", Shorten(result.Message)) };
    }

    private static async Task<UpdateToolState> CheckMasAsync(List<OutdatedProgram> programs, CancellationToken cancellationToken)
    {
        var path = FindMas();
        if (path is null)
        {
            return StateOf(UpdateTool.AppStore, null);
        }

        var result = await Machine.Commands.RunAsync(path ?? "mas", ["outdated"], cancellationToken: cancellationToken).ConfigureAwait(false);
        programs.AddRange(MasOutput.Parse(result.Output));
        return result.Succeeded
            ? StateOf(UpdateTool.AppStore, path)
            : StateOf(UpdateTool.AppStore, path) with { Failed = true, Note = F("mas meldete einen Fehler: {0}", "mas reported an error: {0}", Shorten(result.Message)) };
    }

    /// <summary>brew is often not in the PATH of an app of the Dock: its usual places too (Apple silicon, Intel).</summary>
    private static string? FindBrew() => FindHomebrewTool("brew");

    /// <summary>mas is installed with Homebrew ("brew install mas"): found where brew is, not only in the PATH of the Dock.</summary>
    private static string? FindMas() => FindHomebrewTool("mas");

    private static string? FindHomebrewTool(string name) =>
        Machine.Commands.Find(name) is { } found ? found
        : Machine.IsThisComputer ? new[] { $"/opt/homebrew/bin/{name}", $"/usr/local/bin/{name}" }.Select(Machine.Commands.Find).FirstOrDefault(path => path is not null)
        : null;

    private static UpdateToolState StateOf(UpdateTool tool, string? path) => new()
    {
        Tool = tool,
        IsAvailable = path is not null,
        Path = path,
        IsOptional = tool == UpdateTool.AppStore,
        Note = path is not null ? "" : tool switch
        {
            UpdateTool.Winget => T("Nicht verfügbar – winget kommt mit dem „App-Installer“ aus dem Microsoft Store.",
                "Not available – winget comes with the “App Installer” from the Microsoft Store."),
            UpdateTool.Homebrew => T("Nicht verfügbar – Homebrew ist nicht installiert (brew.sh).", "Not available – Homebrew is not installed (brew.sh)."),
            _ => T("Nicht installiert – Updates aus dem App Store zeigt ThixCleaner mit „mas“ (brew install mas).",
                "Not installed – ThixCleaner shows updates from the App Store with “mas” (brew install mas)."),
        },
    };

    /// <summary>An id goes into a command line of its own (no shell), but only in the form its tool uses.</summary>
    private static void EnsureSafeId(OutdatedProgram program)
    {
        var valid = program.Tool switch
        {
            UpdateTool.Winget => WingetId().IsMatch(program.Id),
            UpdateTool.Homebrew => BrewName().IsMatch(program.Id),
            _ => program.Id.Length > 0 && program.Id.All(char.IsAsciiDigit),
        };
        if (!valid || program.Id.StartsWith('-'))
        {
            throw new BusinessException(F("„{0}“ ist keine gültige Kennung für {1}.", "“{0}” is not a valid ID for {1}.", program.Id, Of(program.Tool)));
        }
    }

    // ---- The kept check -------------------------------------------------------------------------------------------

    private static void Keep(UpdateCheck check)
    {
        lock (Gate)
        {
            _cache = (Machine.Current, check);
        }

        try
        {
            Machine.Files.WriteAllText(MachinePath.Combine(Machine.Paths.DataFolder, CacheFile), JsonSerializer.Serialize(check, CleanerStore.ReadableJson));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The software update list could not be kept: {exception.Message}");
        }
    }

    /// <summary>Updated programs leave the list of the last check.</summary>
    private static void Forget(IReadOnlyCollection<string> keys)
    {
        if (keys.Count == 0 || LastCheck() is not { } check)
        {
            return;
        }

        Keep(check with { Programs = [.. check.Programs.Where(program => !keys.Contains(program.Key, StringComparer.OrdinalIgnoreCase))] });
    }

    private static UpdateCheck? ReadCache()
    {
        var path = MachinePath.Combine(Machine.Paths.DataFolder, CacheFile);
        try
        {
            return Machine.Files.FileExists(path) ? JsonSerializer.Deserialize<UpdateCheck>(Machine.Files.ReadAllText(path), CleanerStore.Json) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"The kept software update list could not be read: {exception.Message}");
            return null;
        }
    }

    private static string Shorten(string text)
    {
        var line = text.Trim().Split('\n').Select(part => part.Trim()).LastOrDefault(part => part.Length > 0) ?? "";
        return line.Length > 200 ? line[..200] + " …" : line;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]*$")]
    private static partial Regex WingetId();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9@._+\-/]*$")]
    private static partial Regex BrewName();
}
