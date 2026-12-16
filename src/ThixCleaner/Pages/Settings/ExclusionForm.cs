using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// The create/update page of a global exclusion (inside the tab "Ausnahmen"): Art (Ordner, Datei, Muster), the value – with "Wählen…" for a folder
/// or a file –, a note; "Speichern", "Zurück", gap, "Löschen". Errors show at their field (ExclusionService checks).
/// </summary>
public sealed class ExclusionForm : UserControl
{
    /// <summary>The kinds in the order of the choice.</summary>
    public static readonly IReadOnlyList<ExclusionKind> Kinds = [ExclusionKind.Folder, ExclusionKind.File, ExclusionKind.Pattern];

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly ComboBox _kind = new() { MinWidth = 200 };
    private readonly TextBox _value = FormFields.TextBox(mono: true);
    private readonly Button _browse = PageLayout.Button("folder-open", T("Wählen…", "Choose…"));
    private readonly MatFormField _valueField;
    private readonly TextBox _note = FormFields.TextBox(T("z. B. Arbeitsordner – nie anfassen", "e.g. Work folder – never touch"));
    private readonly StackPanel _fields;
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _backButton = PageLayout.Back();
    private readonly Button _deleteButton = PageLayout.Delete();
    private ExclusionRule? _rule;

    public ExclusionForm()
    {
        Confirm = Confirmation.DialogFor(this);
        Choose = ChooseAsync;
        _kind.ItemsSource = Kinds.Select(Texts.Of).ToList();
        _kind.SelectionChanged += (_, _) => ShowKind();
        AutomationProperties.SetName(_kind, T("Art", "Kind"));
        AutomationProperties.SetName(_value, T("Ausnahme", "Exclusion"));
        AutomationProperties.SetName(_note, T("Notiz", "Note"));
        _browse.Click += async (_, _) =>
        {
            if (await Choose(SelectedKind) is { Length: > 0 } chosen)
            {
                _value.Text = chosen;
            }
        };

        var valueLine = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        valueLine.Children.Add(_value);
        Grid.SetColumn(_browse, 1);
        valueLine.Children.Add(_browse);
        _valueField = FormFields.Field(T("Ausnahme", "Exclusion"), valueLine, nameof(ExclusionInput.Value));
        _fields = FormFields.Column(
            FormFields.Field(T("Art", "Kind"), _kind, nameof(ExclusionInput.Kind)),
            _valueField,
            FormFields.Field(T("Notiz", "Note"), _note, nameof(ExclusionInput.Note), T("Warum es die Ausnahme gibt – nur für dich.", "Why the exclusion exists – just for you.")));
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

    /// <summary>"Wählen…": the folder or file dialog (null: cancelled; tests answer themselves).</summary>
    public Func<ExclusionKind, Task<string?>> Choose { get; set; }

    public Guid? RuleId => _rule?.Id;

    public InfoBar Message => _message;

    public ComboBox KindBox => _kind;

    public TextBox ValueBox => _value;

    public MatFormField ValueField => _valueField;

    public Button BrowseButton => _browse;

    public TextBox NoteBox => _note;

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    private ExclusionKind SelectedKind => Kinds[Math.Clamp(_kind.SelectedIndex, 0, Kinds.Count - 1)];

    public void Load(ExclusionRule? rule)
    {
        _rule = rule;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var editable = AccessGuard.CanEditConfiguration;
        _title.Text = rule is null ? T("Neue Ausnahme", "New exclusion") : F("Ausnahme „{0}“", "Exclusion “{0}”", rule.Value);
        _subtitle.Text = rule is null
            ? T("Was hier steht, entfernt ThixCleaner nie – in keiner Reinigung, auf keinem deiner Geräte.", "ThixCleaner never removes what is listed here – in no cleaning, on none of your devices.")
            : F("{0} · geändert {1}", "{0} · changed {1}", Texts.Of(rule.Kind), SettingsParts.Changed(rule.UpdateDate));
        _kind.SelectedIndex = Kinds.ToList().IndexOf(rule?.Kind ?? ExclusionKind.Folder);
        _value.Text = rule?.Value ?? "";
        _note.Text = rule?.Note ?? "";
        ShowKind();
        _fields.IsEnabled = editable;
        _saveButton.IsVisible = editable;
        _deleteButton.IsVisible = editable && rule is not null;
        if (!editable)
        {
            _message.Show(Texts.LockedConfiguration, InfoSeverity.Info);
        }

        if (editable)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _value.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    public ExclusionInput Read() => new(_value.Text ?? "", SelectedKind, _note.Text ?? "");

    /// <summary>"Speichern"; false when the business layer refused (the error is at its field).</summary>
    public bool Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var saved = _rule is { } rule ? ExclusionService.Update(rule.Id, Read()) : ExclusionService.Create(Read());
            Closed?.Invoke(this, F("Die Ausnahme „{0}“ ist gespeichert.", "The exclusion “{0}” is saved.", saved.Value));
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
        if (_rule is not { } rule)
        {
            return;
        }

        if (!await Confirm(new Confirmation(T("Ausnahme löschen?", "Delete exclusion?"),
                F("„{0}“ ist dann auf allen deinen Geräten keine Ausnahme mehr – künftige Reinigungen dürfen es wieder entfernen.",
                    "“{0}” is then no longer an exclusion on any of your devices – future cleanings may remove it again.", rule.Value), T("Löschen", "Delete"),
                IsDestructive: true)))
        {
            return;
        }

        try
        {
            ExclusionService.Delete(rule.Id);
            Closed?.Invoke(this, F("Die Ausnahme „{0}“ ist gelöscht.", "The exclusion “{0}” is deleted.", rule.Value));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    private void ShowKind()
    {
        var kind = SelectedKind;
        var windows = !Machine.IsMacOS;
        _browse.IsVisible = kind != ExclusionKind.Pattern;
        (_valueField.Label, _valueField.Hint, _value.Watermark) = kind switch
        {
            ExclusionKind.Folder => (T("Ordner", "Folder"), T("Der Ordner mit allem, was darin liegt.", "The folder with everything in it."), windows ? @"C:\Users\Anna\Projekte" : "/Users/anna/Projekte"),
            ExclusionKind.File => (T("Datei", "File"), T("Genau diese eine Datei.", "Exactly this one file."), windows ? @"C:\Users\Anna\Downloads\Wichtig.pdf" : "/Users/anna/Downloads/Wichtig.pdf"),
            _ => (T("Muster", "Pattern"), T("Ein Muster ohne Trennzeichen passt auf jeden Namen im Pfad („*.kdbx“), eins mit Trennzeichen auf den ganzen Pfad. „;“ trennt mehrere.",
                    "A pattern without a separator matches any name in the path (“*.kdbx”), one with a separator the whole path. “;” separates several."),
                windows ? T(@"*.kdbx oder *\Projekte\*", @"*.kdbx or *\Projekte\*") : T("*.kdbx oder */Projekte/*", "*.kdbx or */Projekte/*")),
        };
    }

    private async Task<string?> ChooseAsync(ExclusionKind kind)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return null;
        }

        if (kind == ExclusionKind.Folder)
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner ausnehmen", "Exclude folder"), AllowMultiple = false });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Datei ausnehmen", "Exclude file"), AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
