using System.Text;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The output of "schtasks /query /fo csv /v": one CSV row per task and trigger, the header in the language of Windows ("TaskName" / "Aufgabenname",
/// "Schedule Type" / "Zeitplantyp" …) and repeated before every folder. The columns are found by their names in English or German – compared
/// by their ASCII letters only, so an umlaut the console code page mangled does not matter – and else by their usual position.
/// </summary>
public static class ScheduledTaskOutput
{
    /// <summary>A task with the trigger that starts it at log-on (or its first trigger).</summary>
    public sealed record Row(string Path, string Command, string Author, string ScheduleType, bool IsEnabled, string RunAs)
    {
        /// <summary>The name without its folder ("\Mozilla\Firefox Default Browser Agent" → "Firefox Default Browser Agent").</summary>
        public string Name => Path.TrimEnd('\\')[(Path.TrimEnd('\\').LastIndexOf('\\') + 1)..];

        public bool StartsAtLogOn => IsLogOn(ScheduleType);
    }

    private static readonly (string[] Names, int Position)[] Columns =
    [
        (["taskname", "aufgabenname", "nomdelatche"], 1),
        (["tasktorun", "auszufhrendeaufgabe", "tcheexcuter"], 8),
        (["author", "autor", "auteur"], 7),
        (["scheduletype", "zeitplantyp", "typedeplanification"], 18),
        (["scheduledtaskstate", "statusdergeplantenaufgabe", "tatdelatcheplanifie"], 11),
        (["runasuser", "ausfhrenalsbenutzer", "excutantquutilisateur"], 14),
        (["status", "statut"], 3),
    ];

    /// <summary>Every task once (its log-on trigger when it has one), in the order of the output.</summary>
    public static IReadOnlyList<Row> Parse(string csv)
    {
        var records = Records(csv);
        if (records.Count == 0)
        {
            return [];
        }

        var header = records[0];
        var index = Columns.Select(column => IndexOf(header, column.Names, column.Position)).ToArray();
        var tasks = new List<Row>();
        foreach (var record in records.Skip(1))
        {
            if (record.Count < 2 || IsHeader(record, header))
            {
                continue;
            }

            string Field(int column) => index[column] < record.Count ? record[index[column]].Trim() : "";
            var path = Field(0);
            if (path.Length == 0)
            {
                continue;
            }

            var state = Fold(Field(4));
            var status = Fold(Field(6));
            var enabled = !(state.Contains("disabled", StringComparison.Ordinal) || state.Contains("deaktiviert", StringComparison.Ordinal)
                            || status.Contains("disabled", StringComparison.Ordinal) || status.Contains("deaktiviert", StringComparison.Ordinal)
                            || state.Contains("dsactiv", StringComparison.Ordinal));
            var row = new Row(path, Field(1), NotEmpty(Field(2)), Field(3), enabled, NotEmpty(Field(5)));
            var existing = tasks.FindIndex(task => task.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (existing < 0)
            {
                tasks.Add(row);
            }
            else if (!tasks[existing].StartsAtLogOn && row.StartsAtLogOn)
            {
                tasks[existing] = row;
            }
        }

        return tasks;
    }

    /// <summary>"At logon time", "Bei Anmeldung", "À l'ouverture de session" …</summary>
    public static bool IsLogOn(string scheduleType)
    {
        var folded = Fold(scheduleType);
        return folded.Contains("logon", StringComparison.Ordinal) || folded.Contains("anmeld", StringComparison.Ordinal)
               || folded.Contains("session", StringComparison.Ordinal);
    }

    /// <summary>Only the ASCII letters, lower case ("Auszuführende Aufgabe" → "auszufhrendeaufgabe", also when the umlaut arrived mangled).</summary>
    /// <summary>The localized "no value" of schtasks ("N/A", "Nicht zutreffend", "Non applicable", "Sans objet") is no value.</summary>
    internal static string NotEmpty(string field) => Fold(field) is "na" or "nichtzutreffend" or "nonapplicable" or "sansobjet" ? "" : field;

    internal static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                folded.Append(char.ToLowerInvariant(c));
            }
        }

        return folded.ToString();
    }

    private static int IndexOf(List<string> header, string[] names, int position)
    {
        var folded = header.Select(Fold).ToList();
        var index = folded.FindIndex(name => names.Contains(name));
        return index >= 0 ? index : position;
    }

    private static bool IsHeader(List<string> record, List<string> header) =>
        record.Count == header.Count && record.Zip(header).All(pair => string.Equals(pair.First, pair.Second, StringComparison.Ordinal));

    /// <summary>The records of the CSV (quoted fields may hold commas, doubled quotes and line breaks); empty lines are left out.</summary>
    private static List<List<string>> Records(string csv)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var hasContent = false;
        for (var position = 0; position < csv.Length; position++)
        {
            var c = csv[position];
            if (quoted)
            {
                if (c == '"' && position + 1 < csv.Length && csv[position + 1] == '"')
                {
                    field.Append('"');
                    position++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    hasContent = true;
                    break;
                case ',':
                    record.Add(field.ToString());
                    field.Clear();
                    hasContent = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    EndRecord();
                    break;
                default:
                    field.Append(c);
                    hasContent = true;
                    break;
            }
        }

        EndRecord();
        return records;

        void EndRecord()
        {
            if (hasContent)
            {
                record.Add(field.ToString());
                records.Add(record);
            }

            record = [];
            field.Clear();
            hasContent = false;
        }
    }
}
