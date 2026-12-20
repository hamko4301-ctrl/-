using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class LoginWindow : Window
{
    private readonly System.Text.StringBuilder _pin = new();

    public LoginWindow()
    {
        InitializeComponent();
        CashierList.ItemsSource = StaffShiftRepository.GetActiveCashiers();
        if (CashierList.Items.Count > 0)
        {
            CashierList.SelectedIndex = 0;
            UpdatePinDisplay();
        }
        Loaded += (_, _) => Focus();
    }

    private StaffRow? SelectedCashier => CashierList.SelectedItem as StaffRow;

    private void CashierList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _pin.Clear();
        UpdatePinDisplay();
        StatusText.Text = SelectedCashier == null ? "Выберите кассира." : "Введите 4 цифры PIN.";
    }

    private void PinKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;
        if (key == "Back")
        {
            if (_pin.Length > 0) _pin.Length--;
        }
        else if (key == "Clear")
        {
            _pin.Clear();
            StatusText.Text = "";
        }
        else if (_pin.Length < 4 && key.Length == 1 && char.IsDigit(key[0]))
        {
            _pin.Append(key);
            if (_pin.Length == 4)
            {
                VerifyPin();
                return;
            }
        }
        UpdatePinDisplay();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (AdminPanel.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseAdminPanel();
                e.Handled = true;
            }
            return;
        }

        if (e.Key >= Key.D0 && e.Key <= Key.D9)
            EnterDigit((e.Key - Key.D0).ToString());
        else if (e.Key >= Key.NumPad0 && e.Key <= Key.NumPad9)
            EnterDigit((e.Key - Key.NumPad0).ToString());
        else if (e.Key == Key.Back)
        {
            if (_pin.Length > 0) _pin.Length--;
            UpdatePinDisplay();
        }
        else if (e.Key == Key.Escape)
        {
            _pin.Clear();
            StatusText.Text = "";
            UpdatePinDisplay();
        }
    }

    private void EnterDigit(string digit)
    {
        if (_pin.Length >= 4) return;
        _pin.Append(digit);
        if (_pin.Length == 4)
        {
            VerifyPin();
            return;
        }
        UpdatePinDisplay();
    }

    private void VerifyPin()
    {
        UpdatePinDisplay();
        if (SelectedCashier is not StaffRow cashier)
        {
            StatusText.Text = "Сначала выберите кассира.";
            _pin.Clear();
            UpdatePinDisplay();
            return;
        }

        if (!StaffShiftRepository.AuthenticateCashierByPin(cashier.Id, _pin.ToString(), out var user) || user is null)
        {
            StatusText.Text = "Неверный PIN.";
            _pin.Clear();
            UpdatePinDisplay();
            return;
        }

        OpenMainWindow(user);
    }

    private void TestMode_Click(object sender, RoutedEventArgs e)
    {
        var administrator = UserRepository.GetFirstActiveAdministratorForTestMode();
        if (administrator is null)
        {
            StatusText.Text = "Тестовый режим недоступен: не найден активный администратор.";
            return;
        }

        OpenMainWindow(administrator);
    }

    private void UpdatePinDisplay()
    {
        PinDotsText.Text = _pin.Length switch
        {
            0 => "— — — —",
            1 => "● — — —",
            2 => "● ● — —",
            3 => "● ● ● —",
            4 => "● ● ● ●",
            _ => "— — — —"
        };
    }

    private void OpenAdmin_Click(object sender, RoutedEventArgs e)
    {
        AdminStatusText.Text = "";
        AdminPanel.Visibility = Visibility.Visible;
        AdminButton.Visibility = Visibility.Collapsed;
        AdminLoginBox.Clear();
        AdminPasswordBox.Clear();
        AdminLoginBox.Focus();
    }

    private void CloseAdmin_Click(object sender, RoutedEventArgs e) => CloseAdminPanel();

    private void CloseAdminPanel()
    {
        AdminPanel.Visibility = Visibility.Collapsed;
        AdminButton.Visibility = Visibility.Visible;
        AdminStatusText.Text = "";
        CashierList.Focus();
    }

    private void AdminLogin_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AdminLoginBox.Text) || AdminPasswordBox.Password.Length == 0)
        {
            AdminStatusText.Text = "Введите логин и пароль.";
            return;
        }

        var user = UserRepository.Authenticate(AdminLoginBox.Text, AdminPasswordBox.Password);
        if (user is null || user.Role != "Administrator")
        {
            AdminStatusText.Text = "Неверный логин или пароль администратора.";
            AdminPasswordBox.Clear();
            return;
        }

        OpenMainWindow(user);
    }

    private void OpenMainWindow(AppUser user)
    {
        var main = new MainWindow(user);
        Application.Current.MainWindow = main;
        main.Show();
        Close();
    }
}
