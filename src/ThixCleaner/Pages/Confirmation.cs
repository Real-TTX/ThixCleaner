using Avalonia.Controls;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// A question before something that cannot be taken back lightly (revert a run, delete a backup, delete a profile): what it is called, what
/// happens, the words of the button. A view asks through its own <c>Confirm</c> (the dialog by default; a test answers itself and reads the
/// question).
/// </summary>
public sealed record Confirmation(string Title, string Message, string ConfirmText, bool IsDestructive = false)
{
    /// <summary>The dialog over the window of <paramref name="owner"/>.</summary>
    public static Func<Confirmation, Task<bool>> DialogFor(Control owner) =>
        question => ConfirmDialog.AskAsync(Ui.WindowOf(owner), question.Title, question.Message, question.ConfirmText, question.IsDestructive);

    /// <summary>
    /// The question before the rest of a revert goes back through the elevated helper (<see cref="Core.Business.RunRevert.RestOfAsync"/>): Verlauf, Speicher
    /// and Duplikate ask it the same way.
    /// </summary>
    public static Confirmation AdminRevert(int count) => new("Administratorrechte nötig",
        $"{Texts.Count(count, "Element lässt", "Elemente lassen")} sich nur mit Administratorrechten zurücklegen. " +
        (OperatingSystem.IsMacOS() ? "macOS" : "Windows") + " fragt gleich nach.", "Mit Administratorrechten wiederherstellen");

    /// <summary>The way a view asks <see cref="AdminRevert"/> through its <paramref name="confirm"/> (for <see cref="Core.Business.RunRevert.RestOfAsync"/>).</summary>
    public static Func<int, Task<bool>> ApproveAdminRevert(Func<Confirmation, Task<bool>> confirm) => count => confirm(AdminRevert(count));
}
