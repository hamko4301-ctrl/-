using System.Windows;
using System.Windows.Input;

namespace FeniksBagan.Views;

public partial class CancelOrderWindow : Window
{
    private bool _confirmed;
    public string CancellationReason => ReasonBox.Text.Trim();

    public CancelOrderWindow(string orderNumber, string guestName, string pickup, string pickupDate,
        string pickupTime, decimal total)
    {
        InitializeComponent();
        OrderNumberText.Text = $"Заказ № {orderNumber}";
        OrderInfoText.Text = $"Гость: {guestName}\n{pickup} · {pickupDate} · {pickupTime}";
        TotalText.Text = $"Итого: {total:0.00} ₽";
        Loaded += (_, _) => ReasonBox.Focus();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_confirmed) return;
        if (string.IsNullOrWhiteSpace(CancellationReason))
        {
            StatusText.Text = "Укажите причину отмены.";
            ReasonBox.Focus();
            return;
        }
        if (CancellationReason.Length > 300)
        {
            StatusText.Text = "Причина не должна превышать 300 символов.";
            return;
        }
        _confirmed = true;
        ConfirmButton.IsEnabled = false;
        DialogResult = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
