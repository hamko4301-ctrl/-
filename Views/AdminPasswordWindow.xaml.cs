using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class AdminPasswordWindow : Window
{
    public AppUser? Administrator { get; private set; }
    public AdminPasswordWindow() => InitializeComponent();
    private void Password_Changed(object sender, RoutedEventArgs e) => ErrorText.Text = "";
    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PasswordInput.Password)) { ErrorText.Text = "Введите пароль администратора."; return; }
        Administrator = UserRepository.AuthenticateAdministrator(PasswordInput.Password);
        if (Administrator is null) { ErrorText.Text = "Неверный пароль. Попробуйте ещё раз."; PasswordInput.Clear(); PasswordInput.Focus(); return; }
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}