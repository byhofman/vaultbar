using Avalonia.Media;

namespace Vaultbar.UI;

/// <summary>A result that is not a vault item but something Vaultbar does, such as opening its settings.</summary>
public sealed class ActionRow(string title, string subtitle, string icon, Action run) : Observable
{
    private bool _isSelected;

    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public Geometry? Icon { get; } = ResultRow.Resource(icon);
    public Action Run { get; } = run;

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}
