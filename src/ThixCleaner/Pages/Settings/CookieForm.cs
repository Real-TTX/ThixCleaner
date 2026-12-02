using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// The create/update page of a domain whose cookies stay (inside the tab "Cookies"): the domain – a typed address is reduced to its domain, and the
/// hint shows what will be saved while typing –, a note; "Speichern", "Zurück", gap, "Löschen". Errors show at their field (CookieKeepService).
/// </summary>
public sealed class CookieForm : UserControl
{
    private const string DomainHint = "Eine Adresse wie https://www.example.com/login wird zu „example.com“ – mit allen Subdomains.";

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TextBox _domain = FormFields.TextBox("example.com", mono: true);
    private readonly MatFormField _domainField;
    private readonly TextBox _note = FormFields.TextBox("z. B. Angemeldet bleiben");
    private readonly StackPanel _fields;
    private readonly Button _saveButton = PageLayout.Primary("save", "Speichern");
    private readonly Button _backButton = PageLayout.Back();
    private readonly Button _deleteButton = PageLayout.Delete();
    private CookieKeep? _keep;

    public CookieForm()
    {
        Confirm = Confirmation.DialogFor(this);
        AutomationProperties.SetName(_domain, "Domain");
        AutomationProperties.SetName(_note, "Notiz");
        _domainField = FormFields.Field("Domain", _domain, nameof(CookieKeepInput.Domain), DomainHint);
        _domain.TextChanged += (_, _) => ShowPreview();
        _fields = FormFields.Column(_domainField, FormFields.Field("Notiz", _note, nameof(CookieKeepInput.Note), "Warum die Cookies bleiben – nur für dich."));
        _fields.Margin = new Thickness(0, 6, 0, 0);

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) => Save();
        _backButton.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = new StackPanel
        {
            Children =
            {
                SettingsParts.FormHead(_title, _subtitle),
                _message,
                _fields,
                new ActionBar { Margin = new Thickness(0, 10, 0, 0), Children = { _saveButton, _backButton, _deleteButton } },
            },
        };
    }

    /// <summary>The form was left (with what to say on the list, or null).</summary>
    public event EventHandler<string?>? Closed;

    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    public Guid? KeepId => _keep?.Id;

    public InfoBar Message => _message;

    public TextBox DomainBox => _domain;

    public MatFormField DomainField => _domainField;

    public TextBox NoteBox => _note;

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    public void Load(CookieKeep? keep)
    {
        _keep = keep;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var editable = AccessGuard.CanEditConfiguration;
        _title.Text = keep is null ? "Cookies behalten" : $"Cookies von {keep.Domain}";
        _subtitle.Text = keep is null
            ? "Die Cookies dieser Domain bleiben, wenn ThixCleaner die Cookies der Browser bereinigt – du bleibst dort angemeldet."
            : $"Gilt auch für alle Subdomains (*.{keep.Domain}) · geändert {SettingsParts.Changed(keep.UpdateDate)}";
        _domain.Text = keep?.Domain ?? "";
        _note.Text = keep?.Note ?? "";
        ShowPreview();
        _fields.IsEnabled = editable;
        _saveButton.IsVisible = editable;
        _deleteButton.IsVisible = editable && keep is not null;
        if (!editable)
        {
            _message.Show(Texts.LockedConfiguration, InfoSeverity.Info);
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _domain.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    public CookieKeepInput Read() => new(_domain.Text ?? "", _note.Text ?? "");

    /// <summary>"Speichern"; false when the business layer refused (the error is at its field).</summary>
    public bool Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var saved = _keep is { } keep ? CookieKeepService.Update(keep.Id, Read()) : CookieKeepService.Create(Read());
            Closed?.Invoke(this, $"Die Cookies von {saved.Domain} bleiben.");
            return true;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, null, _message, exception);
            return false;
        }
    }

    public async Task DeleteAsync()
    {
        if (_keep is not { } keep)
        {
            return;
        }

        if (!await Confirm(new Confirmation("Eintrag löschen?",
                $"Die Cookies von {keep.Domain} werden dann bei der nächsten Cookie-Reinigung mit entfernt – auf allen deinen Geräten. Du musst dich dort " +
                "danach neu anmelden.", "Löschen", IsDestructive: true)))
        {
            return;
        }

        try
        {
            CookieKeepService.Delete(keep.Id);
            Closed?.Invoke(this, $"{keep.Domain} ist von der Liste.");
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>While typing: what will be saved ("Gespeichert wird: example.com"), from the business layer's own rule.</summary>
    private void ShowPreview()
    {
        var text = _domain.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            _domainField.Hint = DomainHint;
            return;
        }

        try
        {
            var domain = CookieKeepService.NormalizeDomain(text);
            _domainField.Hint = $"Gespeichert wird „{domain}“ – mit allen Subdomains (*.{domain}).";
        }
        catch (BusinessException)
        {
            _domainField.Hint = DomainHint;
        }
    }
}
