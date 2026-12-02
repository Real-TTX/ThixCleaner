using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The samples of the pictures, the self test and the tests, made through the business layer like the user would make them: the profiles
/// "Standard", "Gründlich" and "Nur Browser", global exclusions, cookies to keep and – on the demo computer (<see cref="Machine.IsDemo"/>) – the
/// history of runs with their backups (<see cref="DemoMachine"/>). Paths follow the machine's system.
/// </summary>
public static class SampleData
{
    public const string ThoroughProfile = "Gründlich";

    public const string BrowserProfile = "Nur Browser";

    /// <summary>Creates what is missing of the samples (a second call changes nothing).</summary>
    public static void Create()
    {
        ProfileService.EnsureDefault();
        var profiles = ProfileService.List();
        if (profiles.All(profile => profile.Name != ThoroughProfile))
        {
            ProfileService.Create(new ProfileInput
            {
                Name = ThoroughProfile,
                Description = "Alles Sichere plus Entwickler-Caches und die eigenen Download-Reste – sonntags um 10 Uhr.",
                SelectedCleanerIds = [.. CleanerCatalog.All.Select(cleaner => cleaner.Id)],
                IncludeFolders = [new IncludeFolder { Path = Machine.Paths[KnownFolder.Downloads]!, Pattern = Machine.IsWindows ? "*.tmp;*.part" : "*.download", MinAgeDays = 14 }],
                ExcludePatterns = ["*.kdbx"],
                Schedule = new Schedule { Kind = ScheduleKind.Weekly, Time = new TimeOnly(10, 0), Weekday = DayOfWeek.Sunday },
                Quiet = true,
            });
        }

        if (profiles.All(profile => profile.Name != BrowserProfile))
        {
            ProfileService.Create(new ProfileInput
            {
                Name = BrowserProfile,
                Description = "Nur die Caches der Browser – täglich um 7 Uhr, ganz leise.",
                SelectedCleanerIds = [.. CleanerCatalog.All
                    .Where(cleaner => cleaner.Category == Category.Browser && cleaner.Id.EndsWith(".cache", StringComparison.Ordinal))
                    .Select(cleaner => cleaner.Id)],
                Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(7, 0) },
                Quiet = true,
            });
        }

        if (ExclusionService.List().Count == 0)
        {
            var documents = Machine.Paths[KnownFolder.Documents]!;
            ExclusionService.Create(new ExclusionInput(MachinePath.Combine(documents, "Projekte"), ExclusionKind.Folder, "Arbeitsordner – nie anfassen"));
            ExclusionService.Create(new ExclusionInput("*.kdbx", ExclusionKind.Pattern, "Passwort-Datenbanken"));
            ExclusionService.Create(new ExclusionInput(MachinePath.Combine(Machine.Paths[KnownFolder.Downloads]!, "Steuererklärung 2025.pdf"), ExclusionKind.File));
        }

        if (CookieKeepService.List().Count == 0)
        {
            foreach (var (domain, note) in new[] { ("google.com", "Angemeldet bleiben"), ("github.com", ""), ("sparkasse.de", "Online-Banking"), ("amazon.de", "") })
            {
                CookieKeepService.Create(new CookieKeepInput(domain, note));
            }
        }

        DemoMachine.CreateHistory();
    }
}
