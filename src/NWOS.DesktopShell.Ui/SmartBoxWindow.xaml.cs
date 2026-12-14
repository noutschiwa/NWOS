using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NWOS.DesktopShell.Ui.ViewModels;

namespace NWOS.DesktopShell.Ui;

public partial class SmartBoxWindow : Window
{
    private readonly Func<string, bool, Task<bool>> _saveCollapsedState;
    private readonly Func<string, string, Task<IReadOnlyList<string>?>> _unlockBox;
    private readonly Func<string, Task<bool>> _lockBox;

    public SmartBoxWindow(
        BoxViewModel viewModel,
        Func<string, bool, Task<bool>> saveCollapsedState,
        Func<string, string, Task<IReadOnlyList<string>?>> unlockBox,
        Func<string, Task<bool>> lockBox)
    {
        InitializeComponent();
        DataContext = viewModel;
        _saveCollapsedState = saveCollapsedState;
        _unlockBox = unlockBox;
        _lockBox = lockBox;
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
            catch (FormatException)
            {
                color = Colors.SlateGray;
            }
        }

        color.A = (byte)Math.Round(viewModel.Opacity * byte.MaxValue);
        BoxBorder.Background = new SolidColorBrush(color);
    }

    private async void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || DataContext is not BoxViewModel viewModel)
        {
            return;
        }

        var previousValue = viewModel.IsCollapsed;
        viewModel.IsCollapsed = !previousValue;
        try
        {
            if (!await _saveCollapsedState(viewModel.BoxId, viewModel.IsCollapsed))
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
