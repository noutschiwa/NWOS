using System.Windows;

namespace NWOS.BootLogin;

public partial class NewPasswordDialog : Window
{
    public NewPasswordDialog(string heading, string message)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        MessageText.Text = message;
        Loaded += (_, _) => NewPasswordInput.Focus();
    }

    public string NewPassword { get; private set; } = string.Empty;
    public string Confirmation { get; private set; } = string.Empty;

    public static NewPasswordDialog? Prompt(Window? owner, string heading, string message)
    {
        var dialog = new NewPasswordDialog(heading, message);
        if (owner is not null && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true ? dialog : null;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var password = NewPasswordInput.Password;
        var confirmation = ConfirmPasswordInput.Password;
        if (password.Length < BootLoginService.MinimumPasswordLength)
        {
            ErrorText.Text = $"Das Passwort muss mindestens {BootLoginService.MinimumPasswordLength} Zeichen lang sein.";
            return;
        }

        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            ErrorText.Text = "Das Passwort muss mindestens einen Buchstaben und eine Ziffer enthalten.";
            return;
        }

        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            ErrorText.Text = "Passwort und Bestaetigung stimmen nicht ueberein.";
            return;
        }

        NewPassword = password;
        Confirmation = confirmation;
        DialogResult = true;
    }
}
