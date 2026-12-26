using System.Linq;
using System.Windows;
using HandyPaperForces.Data;
using HandyPaperForces.Services;
using HandyPaperForces.ViewModels;

namespace HandyPaperForces.Views;

public partial class RecoveryWindow : Window
{
    public RecoveryWindow(string username)
    {
        InitializeComponent();
        UsernameBox.Text = username;
        if (string.IsNullOrWhiteSpace(username)) UsernameBox.Focus(); else KeyBox.Focus();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var err = RecoveryService.ResetPassword(UsernameBox.Text, KeyBox.Text, NewPasswordBox.Password, ConfirmBox.Password);
        KeyBox.Clear();
        NewPasswordBox.Clear();
        ConfirmBox.Clear();
        if (err != null) { ErrorText.Text = err; return; }

        var msg = "Password changed. You can log in with the new password now.";
        if (!string.IsNullOrEmpty(RecoveryService.LastReplacementKey))
            msg += $"\n\nYour old recovery key has been retired. Save this new one-time replacement recovery key:\n\n{RecoveryService.LastReplacementKey}";
        MessageBox.Show(this, msg, "Password reset", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }
}
