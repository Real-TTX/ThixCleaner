namespace ThixCleaner.Core.Models;

/// <summary>
/// A rule of the business layer was not met (validation, permission, state). The message is German and meant for the
/// user; <see cref="Field"/> names the input it belongs to, so the UI can show it right there.
/// </summary>
public class BusinessException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}

/// <summary>
/// Another run or revert holds the data folder right now – in this process or in another ThixCleaner process (the window, the tray, the schedule,
/// "--clean" of a task): runs and reverts are one at a time (<see cref="Business.BackupService.BeginRun"/>, <see cref="Business.BackupService.BeginRevert"/>).
/// Nothing was changed; the same action can simply be tried again later (the schedule waits for its next look, "--clean" ends with its own exit code).
/// </summary>
public sealed class RunBusyException() : BusinessException(Localized)
{
    /// <summary>The German words (a constant: a constant of a caller and the tests take it); <see cref="Localized"/> is what a person reads.</summary>
    public const string Text = "Ein anderer Lauf oder ein Rückgängigmachen ist gerade im Gange (im Fenster, nach Zeitplan oder über die Befehlszeile) – " +
                               "bitte warte, bis das fertig ist, und versuche es dann noch einmal.";

    /// <summary>The words of every caller (the pages, the tray, the notification, the command line) in the language in force.</summary>
    public static string Localized => T(Text, "Another run or undo is in progress right now (in the window, on a schedule or from the command line) – " +
                                              "please wait until it’s done, then try again.");
}
