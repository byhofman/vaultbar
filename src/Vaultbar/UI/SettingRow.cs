namespace Vaultbar.UI;

public enum SettingKind
{
    Switch,
    Number,
    Text,
    Hotkey,
    File,
    Action,
}

/// <summary>
/// One line of the settings page. Read gives the value shown; a switch flips with Toggle, a number or text is saved
/// with Commit, which returns why the value was refused, or null once it is saved and applied. Refresh reads it in.
/// </summary>
public sealed class SettingRow : Observable
{
    private string _value = "";
    private string _note;
    private string? _error;
    private string _editText = "";
    private bool _isOn;
    private bool _isSelected;
    private bool _isEditing;
    private bool _isEnabled = true;

    public SettingRow(SettingKind kind, string label, string note, Func<string> read)
    {
        Kind = kind;
        Label = label;
        _note = note;
        Read = read;
    }

    public SettingKind Kind { get; }
    public string Label { get; }
    public Func<string> Read { get; }
    public Func<bool>? ReadOn { get; init; }
    public Action? Toggle { get; init; }
    public Func<string, string?>? Commit { get; init; }

    /// <summary>The text an edit starts from, when it is not the value shown (a number shown with its unit).</summary>
    public Func<string>? EditFrom { get; init; }

    public Func<string>? ReadNote { get; init; }

    public Func<bool>? ReadEnabled { get; init; }

    public string? Placeholder { get; init; }

    public bool IsSwitch => Kind == SettingKind.Switch;
    public bool ShowsValue => Kind is not SettingKind.Switch && !ShowsEditor;

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public bool IsOn
    {
        get => _isOn;
        private set => Set(ref _isOn, value);
    }

    public string Note
    {
        get => _note;
        set => Set(ref _note, value, also: [nameof(HasNote)]);
    }

    public bool HasNote => _note.Length > 0 && _error is null;

    public string? Error
    {
        get => _error;
        set => Set(ref _error, value, also: [nameof(HasError), nameof(HasNote)]);
    }

    public bool HasError => _error != null;

    public string EditText
    {
        get => _editText;
        set => Set(ref _editText, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>A number or text is being typed, or a hotkey recorded.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set => Set(ref _isEditing, value, also: [nameof(ShowsValue), nameof(ShowsEditor), nameof(IsAccent)]);
    }

    /// <summary>A link-like value (Change…, Check now), or a hotkey being recorded.</summary>
    public bool IsAccent => Kind is SettingKind.File or SettingKind.Action || _isEditing;

    public bool ShowsEditor => _isEditing && Kind is SettingKind.Number or SettingKind.Text;

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => Set(ref _isEnabled, value, also: [nameof(Dim)]);
    }

    public double Dim => _isEnabled ? 1 : 0.4;

    public void Refresh()
    {
        IsEnabled = ReadEnabled?.Invoke() ?? true;
        Value = Read();
        if (ReadNote != null) Note = ReadNote();
        IsOn = ReadOn?.Invoke() ?? false;
    }
}
