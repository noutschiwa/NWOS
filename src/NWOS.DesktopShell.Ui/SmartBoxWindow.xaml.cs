using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NWOS.DesktopShell;
using NWOS.DesktopShell.Ui.ViewModels;

namespace NWOS.DesktopShell.Ui;

public partial class SmartBoxWindow : Window
{
    private const string BoxItemDragFormat = "NWOS.BoxItem";

    private readonly Func<string, bool, Task<bool>> _saveCollapsedState;
    private readonly Func<string, int, int, Task<bool>> _savePosition;
    private readonly Func<string, string, Task<IReadOnlyList<BoxItemData>?>> _unlockBox;
    private readonly Func<string, Task<bool>> _lockBox;
    private readonly Func<string, string, BoxItemKind, Task<BoxItemData?>> _addItem;
    private readonly Func<string, string, Task<bool>> _removeItem;
    private readonly Func<string, object, Task<JsonDocument?>> _boxMessage;
    private readonly Func<string?>? _boxMessageError;
    private readonly Func<string, Task<bool>> _deleteBox;
    private bool _isClosing;
    private bool _isDraggingItem;
    private bool _isQuickSettingsOpen;
    private BoxItemViewModel? _dragCandidate;
    private Point _dragStartPoint;

    public SmartBoxWindow(
        BoxViewModel viewModel,
        Func<string, bool, Task<bool>> saveCollapsedState,
        Func<string, int, int, Task<bool>> savePosition,
        Func<string, string, Task<IReadOnlyList<BoxItemData>?>> unlockBox,
        Func<string, Task<bool>> lockBox,
        Func<string, string, BoxItemKind, Task<BoxItemData?>> addItem,
        Func<string, string, Task<bool>> removeItem,
        Func<string, object, Task<JsonDocument?>> boxMessage,
        Func<string?>? boxMessageError,
        Func<string, Task<bool>> deleteBox)
    {
        InitializeComponent();
        DataContext = viewModel;
        _saveCollapsedState = saveCollapsedState;
        _savePosition = savePosition;
        _unlockBox = unlockBox;
        _lockBox = lockBox;
        _addItem = addItem;
        _removeItem = removeItem;
        _boxMessage = boxMessage;
        _boxMessageError = boxMessageError;
        _deleteBox = deleteBox;
        Closing += (_, _) => _isClosing = true;
        BoxQuickSettingsPopup.Opened += (_, _) => _isQuickSettingsOpen = true;
        BoxQuickSettingsPopup.Closed += async (_, _) =>
        {
            _isQuickSettingsOpen = false;
            if (!_isClosing
                && DataContext is BoxViewModel { DisplayMode: "hover", IsPinned: false } hoverViewModel
                && !IsMouseOver)
            {
                await SetCollapsedStateAsync(hoverViewModel, true);
            }
        };
        ApplyBackground(viewModel);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(BoxViewModel.Opacity) or nameof(BoxViewModel.TintColor))
            {
                ApplyBackground(viewModel);
            }
        };
    }

    private void ApplyBackground(BoxViewModel viewModel)
    {
        var color = Colors.SlateGray;
        if (!string.IsNullOrWhiteSpace(viewModel.TintColor))
        {
            try
            {
                color = (Color)ColorConverter.ConvertFromString(viewModel.TintColor);
            }
            catch (Exception error) when (error is FormatException or NotSupportedException)
            {
                color = Colors.SlateGray;
            }
        }

        color.A = (byte)Math.Round(viewModel.Opacity * byte.MaxValue);
        BoxBorder.Background = new SolidColorBrush(color);
    }

    private async void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        if (e.ClickCount == 2 && viewModel.DisplayMode == "click")
        {
            if (viewModel.IsPinned)
            {
                viewModel.IsPinned = false;
                await SetCollapsedStateAsync(viewModel, true);
            }
            else
            {
                await ToggleCollapsedStateAsync(viewModel);
            }
            return;
        }

        var previousLeft = Left;
        var previousTop = Top;
        try
        {
            DragMove();
            if (Math.Abs(Left - previousLeft) < 0.5 && Math.Abs(Top - previousTop) < 0.5)
            {
                return;
            }

            if (!await _savePosition(
                    viewModel.BoxId,
                    (int)Math.Round(Left),
                    (int)Math.Round(Top)))
            {
                MessageBox.Show(
                    this,
                    "Die Boxposition konnte nicht in NWOS gespeichert werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(
                this,
                $"Die Boxposition konnte nicht gespeichert werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void PinArrowButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        if (!viewModel.IsPinned)
        {
            viewModel.IsPinned = true;
            return;
        }

        viewModel.IsPinned = false;
        switch (viewModel.DisplayMode)
        {
            case "hover":
            case "click":
                await SetCollapsedStateAsync(viewModel, true);
                break;
            case "collapsed":
                viewModel.IsCollapsed = true;
                break;
            case "static":
                viewModel.IsCollapsed = false;
                break;
        }
    }

    private void GearButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        QuickNameTextBox.Text = viewModel.Name;
        var transparency = Math.Clamp(1.0 - viewModel.Opacity, 0, 0.8);
        QuickTransparencySlider.Value = transparency;
        QuickTransparencyText.Text = transparency.ToString("P0", CultureInfo.CurrentCulture);
        QuickColorTextBox.Text = viewModel.TintColor ?? string.Empty;
        UpdateQuickColorPreview();
        QuickIconSizeTextBox.Text = viewModel.IconSize.ToString(CultureInfo.InvariantCulture);
        QuickDisplayModeComboBox.SelectedValue = viewModel.DisplayMode;
        QuickPasswordBox.Clear();
        QuickPasswordStatusText.Text = viewModel.HasPassword
            ? viewModel.IsLocked
                ? "Passwort gesetzt · Box ist gesperrt"
                : "Passwort gesetzt · Box ist entsperrt"
            : "Kein Passwort gesetzt";
        QuickRemovePasswordButton.IsEnabled = viewModel.HasPassword;
        SetQuickError(null);
        var workArea = SystemParameters.WorkArea;
        var openToLeft = workArea.Width > 0 && Left + Width + 300 > workArea.Right;
        BoxQuickSettingsPopup.Placement = openToLeft ? PlacementMode.Left : PlacementMode.Right;
        BoxQuickSettingsPopup.HorizontalOffset = openToLeft ? -8 : 8;
        BoxQuickSettingsPopup.PlacementTarget = GearButton;
        BoxQuickSettingsPopup.IsOpen = true;
    }

    private void QuickTransparencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QuickTransparencyText is not null)
        {
            QuickTransparencyText.Text = e.NewValue.ToString("P0", CultureInfo.CurrentCulture);
        }
    }

    private void QuickColorTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateQuickColorPreview();
    }

    private void UpdateQuickColorPreview()
    {
        if (QuickColorPreview is null || QuickColorTextBox is null)
        {
            return;
        }

        var text = QuickColorTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            QuickColorPreview.Background = new SolidColorBrush(Color.FromRgb(112, 128, 144));
            return;
        }

        try
        {
            QuickColorPreview.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(text));
        }
        catch (Exception error) when (error is FormatException or NotSupportedException)
        {
            QuickColorPreview.Background = Brushes.Transparent;
        }
    }

    private async void QuickSave_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        var name = QuickNameTextBox.Text.Trim();
        if (name.Length is 0 or > 100)
        {
            SetQuickError("Der Name muss 1 bis 100 Zeichen enthalten.");
            return;
        }

        var tintColor = string.IsNullOrWhiteSpace(QuickColorTextBox.Text) ? null : QuickColorTextBox.Text.Trim();
        if (tintColor is not null
            && (tintColor.Length != 7
                || tintColor[0] != '#'
                || !tintColor.Skip(1).All(Uri.IsHexDigit)))
        {
            SetQuickError("Die Farbe muss im Format #RRGGBB angegeben werden.");
            return;
        }

        if (!int.TryParse(QuickIconSizeTextBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var iconSize)
            || iconSize is < 16 or > 128)
        {
            SetQuickError("Die Symbolgröße muss eine ganze Zahl von 16 bis 128 sein.");
            return;
        }

        var opacity = Math.Clamp(1.0 - QuickTransparencySlider.Value, 0.2, 1.0);
        var displayMode = QuickDisplayModeComboBox.SelectedValue as string ?? "hover";
        if (await SendQuickBoxUpdateAsync(
                viewModel,
                new
                {
                    boxId = viewModel.BoxId,
                    name,
                    opacity,
                    tintColor,
                    iconSize,
                    displayMode,
                },
                "Box-Änderung fehlgeschlagen."))
        {
            BoxQuickSettingsPopup.IsOpen = false;
        }
    }

    private async void QuickSetPassword_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        var password = QuickPasswordBox.Password;
        if (password.Length is < 8 or > 128)
        {
            SetQuickError("Das Passwort muss 8 bis 128 Zeichen lang sein.");
            return;
        }

        if (await SendQuickBoxUpdateAsync(
                viewModel,
                new { boxId = viewModel.BoxId, password },
                "Passwort konnte nicht gesetzt werden."))
        {
            QuickPasswordBox.Clear();
            BoxQuickSettingsPopup.IsOpen = false;
        }
    }

    private async void QuickRemovePassword_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        if (await SendQuickBoxUpdateAsync(
                viewModel,
                new { boxId = viewModel.BoxId, password = (string?)null },
                "Passwortschutz konnte nicht entfernt werden."))
        {
            QuickPasswordBox.Clear();
            BoxQuickSettingsPopup.IsOpen = false;
        }
    }

    private void QuickCancel_Click(object sender, RoutedEventArgs e)
    {
        BoxQuickSettingsPopup.IsOpen = false;
    }

    private async void QuickDeleteBox_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            $"Möchten Sie die Box \"{viewModel.Name}\" wirklich dauerhaft löschen?\n\nDie Box wird geschlossen und aus den Einstellungen entfernt. Die verknüpften Dateien und Programme bleiben erhalten.",
            "NWOS Box löschen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (!await _deleteBox(viewModel.BoxId))
            {
                var error = _boxMessageError?.Invoke();
                SetQuickError(string.IsNullOrWhiteSpace(error)
                    ? "Die Box konnte nicht gelöscht werden."
                    : $"Die Box konnte nicht gelöscht werden. {error}");
                return;
            }

            _isClosing = true;
            BoxQuickSettingsPopup.IsOpen = false;
            Close();
        }
        catch (Exception error)
        {
            SetQuickError($"Die Box konnte nicht gelöscht werden. {error.Message}");
        }
    }

    private async Task<bool> SendQuickBoxUpdateAsync(BoxViewModel viewModel, object payload, string errorPrefix)
    {
        try
        {
            using var response = await _boxMessage("box.update", payload);
            if (response is null)
            {
                var error = _boxMessageError?.Invoke();
                SetQuickError(string.IsNullOrWhiteSpace(error) ? errorPrefix : $"{errorPrefix} {error}");
                return false;
            }

            ApplyBoxSnapshot(viewModel, response.RootElement);
            SetQuickError(null);
            return true;
        }
        catch (Exception error)
        {
            SetQuickError($"{errorPrefix} {error.Message}");
            return false;
        }
    }

    private void ApplyBoxSnapshot(BoxViewModel viewModel, JsonElement box)
    {
        if (box.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String)
        {
            viewModel.Name = nameValue.GetString() ?? viewModel.Name;
        }

        if (box.TryGetProperty("opacity", out var opacityValue)
            && opacityValue.TryGetDouble(out var opacity))
        {
            viewModel.Opacity = opacity;
        }

        if (box.TryGetProperty("tintColor", out var tintValue))
        {
            viewModel.TintColor = tintValue.ValueKind == JsonValueKind.String
                ? tintValue.GetString()
                : null;
        }

        if (box.TryGetProperty("iconSize", out var iconSizeValue)
            && iconSizeValue.TryGetInt32(out var iconSize))
        {
            viewModel.IconSize = iconSize;
        }

        string? displayMode = null;
        if (box.TryGetProperty("displayMode", out var modeValue))
        {
            if (modeValue.ValueKind == JsonValueKind.Number && modeValue.TryGetInt32(out var mode))
            {
                displayMode = mode switch
                {
                    1 => "static",
                    2 => "click",
                    3 => "collapsed",
                    _ => "hover",
                };
            }
            else if (modeValue.ValueKind == JsonValueKind.String)
            {
                displayMode = modeValue.GetString();
            }
        }

        if (displayMode is not null)
        {
            viewModel.DisplayMode = displayMode;
        }

        if (box.TryGetProperty("isCollapsed", out var collapsedValue)
            && collapsedValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            viewModel.IsCollapsed = viewModel.IsPinned ? false : collapsedValue.GetBoolean();
        }

        var hasPassword = box.TryGetProperty("hasPassword", out var hasPasswordValue)
            && hasPasswordValue.ValueKind == JsonValueKind.True;
        var isLocked = box.TryGetProperty("isLocked", out var isLockedValue)
            && isLockedValue.ValueKind == JsonValueKind.True;
        viewModel.HasPassword = hasPassword;
        viewModel.IsLocked = isLocked;
        if (isLocked)
        {
            viewModel.Items.Clear();
        }
    }

    private void SetQuickError(string? message)
    {
        QuickErrorText.Text = message ?? string.Empty;
        QuickErrorText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isClosing
            && !_isDraggingItem
            && DataContext is BoxViewModel { DisplayMode: "hover", IsPinned: false } viewModel)
        {
            await SetCollapsedStateAsync(viewModel, false);
        }
    }

    private async void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isClosing
            && !_isDraggingItem
            && !_isQuickSettingsOpen
            && DataContext is BoxViewModel { DisplayMode: "hover", IsPinned: false } viewModel)
        {
            await SetCollapsedStateAsync(viewModel, true);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsLocked)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(BoxItemDragFormat)
            || e.Data.GetDataPresent(typeof(AppIconItem))
            || e.Data.GetDataPresent(DataFormats.FileDrop, true))
        {
            if (e.Data.GetData(BoxItemDragFormat) is BoxItemDragData draggedItem
                && draggedItem.SourceBoxId == viewModel.BoxId)
            {
                e.Effects = DragDropEffects.None;
            }
            else
            {
                e.Effects = DragDropEffects.Copy;
            }
            e.Handled = true;
        }
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        e.Handled = true;
        if (viewModel.IsLocked)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (e.Data.GetData(BoxItemDragFormat) is BoxItemDragData draggedItem)
        {
            if (draggedItem.SourceBoxId == viewModel.BoxId)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            e.Effects = DragDropEffects.Copy;
            if (!await TryAddItemAsync(viewModel, draggedItem.SourcePath, draggedItem.Kind))
            {
                MessageBox.Show(
                    this,
                    "Das Element konnte nicht in die Box übernommen werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        if (e.Data.GetData(typeof(AppIconItem)) is AppIconItem appIcon
            && !string.IsNullOrWhiteSpace(appIcon.ExecutablePath))
        {
            e.Effects = DragDropEffects.Copy;
            if (!await TryAddItemAsync(
                    viewModel,
                    appIcon.ExecutablePath,
                    ClassifyItemKind(appIcon.ExecutablePath)))
            {
                MessageBox.Show(
                    this,
                    $"„{appIcon.FullName}“ konnte nicht in die Box übernommen werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop, true) is string[] droppedPaths)
        {
            e.Effects = DragDropEffects.Copy;
            var failed = false;
            foreach (var path in droppedPaths.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                if (!await TryAddItemAsync(viewModel, path, ClassifyItemKind(path)))
                {
                    failed = true;
                }
            }

            if (failed)
            {
                MessageBox.Show(
                    this,
                    "Mindestens ein Element konnte nicht in die Box übernommen werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    private async Task<bool> TryAddItemAsync(BoxViewModel viewModel, string sourcePath, BoxItemKind kind)
    {
        if (viewModel.Items.Any(item =>
                item.SourcePath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        try
        {
            var added = await _addItem(viewModel.BoxId, sourcePath, kind);
            if (added is null)
            {
                return false;
            }

            viewModel.Items.Add(new BoxItemViewModel(added));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static BoxItemKind ClassifyItemKind(string path)
    {
        if (Directory.Exists(path))
        {
            return BoxItemKind.Folder;
        }

        var extension = Path.GetExtension(path);
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            return BoxItemKind.Shortcut;
        }

        return BoxItemKind.File;
    }

    private void Item_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BoxItemViewModel item })
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            _dragCandidate = null;
            OpenItem(item);
            e.Handled = true;
            return;
        }

        _dragStartPoint = e.GetPosition(null);
        _dragCandidate = item;
    }

    private void Item_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
    }

    private async void Item_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed
            || _isDraggingItem
            || _dragCandidate is null
            || sender is not FrameworkElement dragSource)
        {
            return;
        }

        var currentPosition = e.GetPosition(null);
        if (Math.Abs(currentPosition.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(currentPosition.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        var item = _dragCandidate;
        _dragCandidate = null;
        _isDraggingItem = true;
        try
        {
            var dragData = new DataObject();
            dragData.SetData(
                BoxItemDragFormat,
                new BoxItemDragData
                {
                    SourceBoxId = viewModel.BoxId,
                    ItemId = item.ItemId,
                    SourcePath = item.SourcePath,
                    Kind = item.Kind,
                });
            dragData.SetData(DataFormats.FileDrop, new[] { item.SourcePath });

            var effect = DragDrop.DoDragDrop(
                dragSource,
                dragData,
                DragDropEffects.Copy | DragDropEffects.Link);

            if (effect != DragDropEffects.None && viewModel.Items.Contains(item))
            {
                if (!await _removeItem(viewModel.BoxId, item.ItemId))
                {
                    MessageBox.Show(
                        this,
                        "Das Element konnte nicht aus der Box entfernt werden.",
                        "NWOS Box",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    viewModel.Items.Remove(item);
                }
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(
                this,
                $"Das Element konnte nicht bewegt werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isDraggingItem = false;
        }

        if (!_isClosing
            && DataContext is BoxViewModel { DisplayMode: "hover", IsPinned: false } hoverViewModel
            && !IsMouseOver)
        {
            await SetCollapsedStateAsync(hoverViewModel, true);
        }
    }

    private void OpenBoxItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoxItemViewModel item })
        {
            OpenItem(item);
        }
    }

    private async void RemoveBoxItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BoxItemViewModel item }
            || DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        if (!await _removeItem(viewModel.BoxId, item.ItemId))
        {
            MessageBox.Show(
                this,
                "Das Element konnte nicht aus der Box entfernt werden.",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        viewModel.Items.Remove(item);
    }

    private void OpenItem(BoxItemViewModel item)
    {
        if (string.IsNullOrWhiteSpace(item.SourcePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.SourcePath,
                UseShellExecute = true,
            });
        }
        catch (Exception error)
        {
            MessageBox.Show(
                this,
                $"„{item.DisplayFileName}“ konnte nicht geöffnet werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private Task ToggleCollapsedStateAsync(BoxViewModel viewModel) =>
        SetCollapsedStateAsync(viewModel, !viewModel.IsCollapsed);

    private async Task SetCollapsedStateAsync(BoxViewModel viewModel, bool isCollapsed)
    {
        if (viewModel.IsPinned)
        {
            viewModel.IsCollapsed = false;
            return;
        }

        if (viewModel.DisplayMode is "static" or "collapsed"
            || viewModel.IsCollapsed == isCollapsed)
        {
            return;
        }

        var previousValue = viewModel.IsCollapsed;
        viewModel.IsCollapsed = isCollapsed;
        try
        {
            if (!await _saveCollapsedState(viewModel.BoxId, isCollapsed))
            {
                viewModel.IsCollapsed = previousValue;
                MessageBox.Show(
                    this,
                    "Der Box-Zustand konnte nicht in NWOS gespeichert werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception error)
        {
            viewModel.IsCollapsed = previousValue;
            MessageBox.Show(
                this,
                $"Der Box-Zustand konnte nicht gespeichert werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        try
        {
            var items = await _unlockBox(viewModel.BoxId, UnlockPasswordBox.Password);
            UnlockPasswordBox.Clear();
            if (items is null)
            {
                MessageBox.Show(
                    this,
                    "Die Box konnte nicht entsperrt werden. Prüfe das Passwort oder warte nach zu vielen Fehlversuchen.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            viewModel.Items.Clear();
            foreach (var item in items)
            {
                viewModel.Items.Add(new BoxItemViewModel(item));
            }
            viewModel.IsLocked = false;
        }
        catch (Exception error)
        {
            UnlockPasswordBox.Clear();
            MessageBox.Show(
                this,
                $"Die Box konnte nicht entsperrt werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void LockButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        try
        {
            if (!await _lockBox(viewModel.BoxId))
            {
                MessageBox.Show(
                    this,
                    "Die Box konnte nicht gesperrt werden.",
                    "NWOS Box",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            viewModel.Items.Clear();
            viewModel.IsLocked = true;
        }
        catch (Exception error)
        {
            MessageBox.Show(
                this,
                $"Die Box konnte nicht gesperrt werden.\n\n{error.Message}",
                "NWOS Box",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
