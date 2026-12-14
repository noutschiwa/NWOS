using System.IO;
using System.Collections.ObjectModel;

namespace NWOS.DesktopShell.Ui.ViewModels;

public sealed class BoxItemViewModel
{
    public string SourcePath { get; }
    public string DisplayFileName => Path.GetFileName(SourcePath);

    public BoxItemViewModel(string sourcePath) => SourcePath = sourcePath;
}

/// <summary>UI-Zustand einer Smart Box: Hover- vs. statischer Modus (Abschnitt 18). Die Daten selbst liegen in Cardinal.</summary>
public sealed class BoxViewModel : ObservableObject
{
    public string BoxId { get; }

    private string _name;
    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    private double _opacity;
    public double Opacity
    {
        get => _opacity;
        set => SetField(ref _opacity, Math.Clamp(value, 0.2, 1.0));
    }

    private bool _isCollapsed;
    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetField(ref _isCollapsed, value))
            {
                OnPropertyChanged(nameof(IsExpanded));
            }
        }
    }

    private string? _tintColor;
    public string? TintColor
    {
        get => _tintColor;
        set => SetField(ref _tintColor, value);
    }

    private int _iconSize;
    public int IconSize
    {
        get => _iconSize;
        set => SetField(ref _iconSize, Math.Clamp(value, 16, 128));
    }

    private bool _hasPassword;
    public bool HasPassword
    {
        get => _hasPassword;
        set => SetField(ref _hasPassword, value);
    }

    private bool _isLocked;
    public bool IsLocked
    {
        get => _isLocked;
        set => SetField(ref _isLocked, value);
    }

    private string _displayMode;
    public string DisplayMode
    {
        get => _displayMode;
        set => SetField(ref _displayMode, value);
    }

    private bool _isPinned;
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (SetField(ref _isPinned, value) && value)
            {
                IsExpanded = true;
            }
        }
    }

    public bool IsExpanded
    {
        get => !_isCollapsed;
        set => IsCollapsed = !value;
    }

    public ObservableCollection<BoxItemViewModel> Items { get; } = new();

    public BoxViewModel(
        string boxId,
        string name,
        double opacity = 0.85,
        bool isCollapsed = false,
        string? tintColor = null,
        int iconSize = 48,
        string displayMode = "hover",
        bool hasPassword = false,
        bool isLocked = false)
    {
        BoxId = boxId;
        _name = name;
        _opacity = Math.Clamp(opacity, 0.2, 1.0);
        _isCollapsed = isCollapsed;
        _tintColor = tintColor;
        _iconSize = Math.Clamp(iconSize, 16, 128);
        _displayMode = displayMode;
        _hasPassword = hasPassword;
        _isLocked = isLocked;
    }
}
