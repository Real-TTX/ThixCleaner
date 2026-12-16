using System.Globalization;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The cookies to keep ("Cookies behalten", synced): domains whose cookies the browser cleaners leave – "example.com" keeps its sub domains too
/// (<see cref="IsKept"/>). A typed address is reduced to its domain ("https://www.Example.com/login" → "example.com"). Every change checks the
/// policy LockConfiguration.
/// </summary>
public static class CookieKeepService
{
    public const int MaxNoteLength = 200;

    private static readonly IdnMapping Idn = new();

    public static IReadOnlyList<CookieKeep> List() => CleanerStore.Load<CookieKeep>();

    public static CookieKeep? Get(Guid id) => CleanerStore.Find<CookieKeep>(id);

    /// <summary>Whether a cookie of <paramref name="host"/> (".mail.google.com", "google.com") stays: its domain or a parent domain is kept.</summary>
    public static bool IsKept(string host, IReadOnlyList<CookieKeep>? keeps = null)
    {
        var domain = host.Trim().TrimStart('.').ToLowerInvariant();
        if (domain.Length == 0)
        {
            return false;
        }

        foreach (var keep in keeps ?? List())
        {
            if (domain == keep.Domain || domain.EndsWith("." + keep.Domain, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The domain of what a person typed: without scheme, path, port, a leading dot or "www.", lower case, international names in their ASCII form.
    /// Throws when it is no domain.
    /// </summary>
    public static string NormalizeDomain(string input)
    {
        var text = input.Trim().ToLowerInvariant();
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            text = text[(scheme + 3)..];
        }

        var end = text.IndexOfAny(['/', '?', '#']);
        if (end >= 0)
        {
            text = text[..end];
        }

        var at = text.LastIndexOf('@');
        if (at >= 0)
        {
            text = text[(at + 1)..];
        }

        var colon = text.IndexOf(':');
        if (colon >= 0)
        {
            text = text[..colon];
        }

        text = text.TrimStart('.').TrimEnd('.');
        if (text.StartsWith("*.", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        if (text.StartsWith("www.", StringComparison.Ordinal) && text.Count(c => c == '.') >= 2)
        {
            text = text[4..];
        }

        try
        {
            text = text.Length == 0 ? text : Idn.GetAscii(text);
        }
        catch (ArgumentException)
        {
            throw new BusinessException(T("Das ist keine gültige Domain (z. B. example.com).", "That is not a valid domain (e.g. example.com)."), nameof(CookieKeepInput.Domain));
        }

        var labels = text.Split('.');
        var valid = text.Length is > 0 and <= 253 && (labels.Length >= 2 || text == "localhost")
                    && labels.All(label => label.Length is > 0 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
                                           && !label.StartsWith('-') && !label.EndsWith('-'));
        if (!valid)
        {
            throw new BusinessException(T("Das ist keine gültige Domain (z. B. example.com).", "That is not a valid domain (e.g. example.com)."), nameof(CookieKeepInput.Domain));
        }

        return text;
    }

    public static CookieKeep Create(CookieKeepInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var (domain, note) = Validate(input, null);
        var now = AppClock.Stamp();
        var keep = new CookieKeep { Domain = domain, Note = note, CreateDate = now, UpdateDate = now };
        CleanerStore.Save(keep);
        DataEvents.Raise(EntityKind.CookieKeep, keep.Id);
        return keep;
    }

    public static CookieKeep Update(Guid id, CookieKeepInput input)
    {
        AccessGuard.EnsureConfigurationEditable();
        var existing = Get(id) ?? throw new BusinessException(T("Diesen Eintrag gibt es nicht mehr.", "This entry no longer exists."));
        var (domain, note) = Validate(input, id);
        var keep = existing with { Domain = domain, Note = note, UpdateDate = AppClock.Stamp() };
        CleanerStore.Save(keep);
        DataEvents.Raise(EntityKind.CookieKeep, id);
        return keep;
    }

    public static void Delete(Guid id)
    {
        AccessGuard.EnsureConfigurationEditable();
        if (Get(id) is null)
        {
            throw new BusinessException(T("Diesen Eintrag gibt es nicht mehr.", "This entry no longer exists."));
        }

        CleanerStore.Delete(EntityKind.CookieKeep, id, AppClock.Stamp(), keepTombstone: true);
        DataEvents.Raise(EntityKind.CookieKeep, id);
    }

    private static (string Domain, string Note) Validate(CookieKeepInput input, Guid? id)
    {
        if (string.IsNullOrWhiteSpace(input.Domain))
        {
            throw new BusinessException(T("Bitte eine Domain angeben (z. B. example.com).", "Please enter a domain (e.g. example.com)."), nameof(CookieKeepInput.Domain));
        }

        var domain = NormalizeDomain(input.Domain);
        var note = input.Note.Trim();
        if (note.Length > MaxNoteLength)
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", MaxNoteLength), nameof(CookieKeepInput.Note));
        }

        if (List().Any(other => other.Id != id && other.Domain == domain))
        {
            throw new BusinessException(F("Die Cookies von {0} werden schon behalten.", "The cookies of {0} are already kept.", domain), nameof(CookieKeepInput.Domain));
        }

        return (domain, note);
    }
}
