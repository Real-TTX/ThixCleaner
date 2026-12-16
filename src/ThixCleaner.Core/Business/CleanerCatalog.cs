using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The cleaners ThixCleaner knows (docs/DESIGN.md › Cleaner catalog) – data, not code per cleaner: <see cref="CleanerDefinition"/> with its rules.
/// <see cref="For"/> gives the cleaners of a system with only that system's rules, <see cref="Tree"/> the tree of "Reinigung" (category › group
/// › cleaner), <see cref="ById"/> one cleaner. The definitions live in CleanerCatalog.Definitions.cs (Windows, macOS, browsers, applications,
/// developer, Thix apps); <see cref="AddDefinitions"/> lets a further file add more.
/// </summary>
public static partial class CleanerCatalog
{
    // The names and descriptions are in the language of the program: the catalog is built once per language (the language changes only with a restart;
    // the tests switch it within one process).
    private static readonly Lazy<IReadOnlyList<CleanerDefinition>> GermanDefinitions = new(Build);

    private static readonly Lazy<IReadOnlyList<CleanerDefinition>> EnglishDefinitions = new(Build);

    /// <summary>Every cleaner of both systems (each with all its rules).</summary>
    public static IReadOnlyList<CleanerDefinition> All => (IsGerman ? GermanDefinitions : EnglishDefinitions).Value;

    /// <summary>The cleaners of a system, each with that system's rules only, in catalog order.</summary>
    public static IReadOnlyList<CleanerDefinition> For(OsPlatform platform) =>
        [.. All.Where(cleaner => cleaner.IsFor(platform)).Select(cleaner => cleaner.For(platform))];

    /// <summary>The cleaners of the machine ThixCleaner works on.</summary>
    public static IReadOnlyList<CleanerDefinition> ForThisMachine() => For(Machine.Platform);

    /// <summary>A cleaner as it is on the machine's system (null when it does not exist there).</summary>
    public static CleanerDefinition? ById(string id) => ById(id, Machine.Platform);

    /// <summary>A cleaner as it is on <paramref name="platform"/> (null when it does not exist there).</summary>
    public static CleanerDefinition? ById(string id, OsPlatform platform) =>
        Find(id) is { } cleaner && cleaner.IsFor(platform) ? cleaner.For(platform) : null;

    /// <summary>A cleaner of any system, with all its rules (a synced profile may name one of the other system).</summary>
    public static CleanerDefinition? Find(string id) => All.FirstOrDefault(candidate => candidate.Id == id);

    /// <summary>The cleaners of the default selection on a system (the profile "Standard" without its own selection).</summary>
    public static IReadOnlyList<CleanerDefinition> Defaults(OsPlatform platform) => [.. For(platform).Where(cleaner => cleaner.SelectedByDefault)];

    /// <summary>The tree of "Reinigung": the categories in their order, the groups in catalog order, their cleaners.</summary>
    public static IReadOnlyList<CleanerCategory> Tree(OsPlatform platform) =>
    [
        .. For(platform)
            .GroupBy(cleaner => cleaner.Category)
            .OrderBy(group => group.Key)
            .Select(category => new CleanerCategory(category.Key,
            [
                .. category.GroupBy(cleaner => cleaner.Group, StringComparer.Ordinal)
                    .Select(group => new CleanerGroup(category.Key, group.Key, [.. group])),
            ])),
    ];

    private static IReadOnlyList<CleanerDefinition> Build()
    {
        var definitions = new List<CleanerDefinition>();
        AddStarterDefinitions(definitions);
        AddDefinitions(definitions);
        var duplicate = definitions.GroupBy(cleaner => cleaner.Id).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"The cleaner {duplicate.Key} is defined twice.");
        }

        return definitions;
    }

    /// <summary>More definitions from another file of the catalog (optional).</summary>
    static partial void AddDefinitions(List<CleanerDefinition> definitions);
}
