using System.IO;
using System.Collections.ObjectModel;
using System.Windows.Media;
using NWOS.DesktopShell;

namespace NWOS.DesktopShell.Ui.ViewModels;

public sealed record BoxItemData(string ItemId, string SourcePath, BoxItemKind Kind);

public sealed class BoxItemDragData
{
    public string SourceBoxId { get; init; } = string.Empty;
    public string ItemId { get; init; } = string.Empty;
    public string SourcePath { get; init; } = string.Empty;
    public BoxItemKind Kind { get; init; } = BoxItemKind.File;
}

public sealed class BoxItemViewModel
{
    public string ItemId { get; }
    public string SourcePath { get; }
    public BoxItemKind Kind { get; }
    public string DisplayFileName
    {
        get
        {
            var name = Path.GetFileName(SourcePath);
            return string.IsNullOrWhiteSpace(name) ? SourcePath : name;
        }
    }

    private ImageSource? _iconImage;
    private bool _iconLoaded;

    public ImageSource? IconImage
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconImage = IconHelper.GetIcon(SourcePath);
                _iconLoaded = true;
            }

            return _iconImage;
        }
    }

    public bool HasIcon => IconImage is not null;

    public string FallbackGlyph => Kind switch
    {
        BoxItemKind.Folder => "📁",
        BoxItemKind.Shortcut => "🔗",
        _ => "📄",
    };

    public BoxItemViewModel(string itemId, string sourcePath, BoxItemKind kind = BoxItemKind.File)
    {
        ItemId = itemId;
        SourcePath = sourcePath;
        Kind = kind;
    }

    public BoxItemViewModel(BoxItemData data)
        : this(data.ItemId, data.SourcePath, data.Kind)
    {
    }
}

/// <summary>UI-Zustand einer Smart Box: Hover- vs. statischer Modus (Abschnitt 18). Die Daten selbst liegen in Cardinal.</summary>
public sealed class BoxViewModel : ObservableObject
{
    public string BoxId { get; }
    public int PositionX { get; set; }
    public int PositionY { get; set; }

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
        bool isLocked = false,
        int positionX = 0,
        int positionY = 0)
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
        PositionX = positionX;
        PositionY = positionY;
    }
}
