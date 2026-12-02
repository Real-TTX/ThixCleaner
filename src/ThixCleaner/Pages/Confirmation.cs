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
}
