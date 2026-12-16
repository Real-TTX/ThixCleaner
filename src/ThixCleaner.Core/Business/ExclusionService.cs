using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The global exclusions ("Ausnahmen", synced): folders, files and patterns ThixCleaner never removes (<see cref="SafetyGuard"/> honours them in
/// every run). Every change checks the policy LockConfiguration.
/// </summary>
public static class ExclusionService
{
    public const int MaxValueLength = 500;

    public const int MaxNoteLength = 200;

    public static IReadOnlyList<ExclusionRule> List() => CleanerStore.Load<ExclusionRule>();

    public static ExclusionRule? Get(Guid id) => CleanerStore.Find<ExclusionRule>(id);

    /// <summary>The exclusion that keeps a path (null: none).</summary>
    public static ExclusionRule? Matching(string path)
    {
        var rules = List();
        var value = SafetyGuard.ExclusionOf(path, new RemovalRules(rules, []));
        return value is null ? null : rules.FirstOrDefault(rule => rule.Value == value);
    }

    public static ExclusionRule Create(ExclusionInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var (value, kind, note) = Validate(input, null);
        var now = AppClock.Stamp();
        var rule = new ExclusionRule { Value = value, Kind = kind, Note = note, CreateDate = now, UpdateDate = now };
        CleanerStore.Save(rule);
        DataEvents.Raise(EntityKind.Exclusion, rule.Id);
        return rule;
    }

    public static ExclusionRule Update(Guid id, ExclusionInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var existing = Get(id) ?? throw new BusinessException(T("Diese Ausnahme gibt es nicht mehr.", "This exclusion no longer exists."));
        var (value, kind, note) = Validate(input, id);
        var rule = existing with { Value = value, Kind = kind, Note = note, UpdateDate = AppClock.Stamp() };
        CleanerStore.Save(rule);
        DataEvents.Raise(EntityKind.Exclusion, id);
        return rule;
    }

    public static void Delete(Guid id)
    {
        AccessGuard.EnsureConfigurationEditable();
        if (Get(id) is null)
        {
            throw new BusinessException(T("Diese Ausnahme gibt es nicht mehr.", "This exclusion no longer exists."));
        }

        CleanerStore.Delete(EntityKind.Exclusion, id, AppClock.Stamp(), keepTombstone: true);
        DataEvents.Raise(EntityKind.Exclusion, id);
    }

    private static (string Value, ExclusionKind Kind, string Note) Validate(ExclusionInput input, Guid? id)
    {
        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException(T("Diese Art von Ausnahme gibt es nicht.", "This kind of exclusion does not exist."), nameof(ExclusionInput.Kind));
        }

        var value = input.Value.Trim();
        if (value.Length == 0)
        {
            throw new BusinessException(input.Kind == ExclusionKind.Pattern ? T("Bitte ein Muster angeben (z. B. *.kdbx).", "Please enter a pattern (e.g. *.kdbx).") : T("Bitte einen Pfad angeben.", "Please enter a path."),
                nameof(ExclusionInput.Value));
        }

        if (value.Length > MaxValueLength)
        {
            throw new BusinessException(F("Das ist zu lang (höchstens {0} Zeichen).", "That is too long (at most {0} characters).", MaxValueLength), nameof(ExclusionInput.Value));
        }

        if (input.Kind == ExclusionKind.Pattern)
        {
            if (value is "*" or "*.*")
            {
                throw new BusinessException(T("Dieses Muster würde alles ausnehmen – dann bereinigt ThixCleaner nichts mehr.",
                    "This pattern would exclude everything – then ThixCleaner would clean nothing at all."), nameof(ExclusionInput.Value));
            }
        }
        else
        {
            if (!MachinePath.IsRooted(value) || MachinePath.HasRelativeSegments(value))
            {
                throw new BusinessException(T("Bitte einen vollständigen Pfad angeben (z. B. C:\\Projekte oder /Users/anna/Projekte).",
                    "Please enter a complete path (e.g. C:\\Projects or /Users/anna/Projects)."), nameof(ExclusionInput.Value));
            }

            value = MachinePath.Normalize(value);
        }

        var note = input.Note.Trim();
        if (note.Length > MaxNoteLength)
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", MaxNoteLength), nameof(ExclusionInput.Note));
        }

        if (List().Any(other => other.Id != id && other.Kind == input.Kind && string.Equals(other.Value, value, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException(F("Die Ausnahme „{0}“ gibt es schon.", "The exclusion “{0}” already exists.", value), nameof(ExclusionInput.Value));
        }

        return (value, input.Kind, note);
    }
}
