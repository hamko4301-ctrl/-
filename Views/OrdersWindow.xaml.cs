using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class OrdersWindow : Window
{
    private readonly AppUser _user;
    public OrdersWindow(AppUser user)
    {
        InitializeComponent();
        _user = user;
        if (_user.Role == "Cook")
        {
            PayButton.Visibility = Visibility.Collapsed;
            ShowPaidCheck.Visibility = Visibility.Collapsed;
            ShowArchiveCheck.Visibility = Visibility.Collapsed;
            foreach (var column in OrdersGrid.Columns.Where(c => c.Header?.ToString() is "Итого" or "Оплачено" or "Остаток" or "Статус"))
                column.Visibility = Visibility.Collapsed;
            Title = "Заказы кухни — Феникс-Баган";
            HeaderText.Text = "ЗАКАЗЫ КУХНИ";
            SubtitleText.Text = "Активные заказы · состав · статусы приготовления и выдачи";
        }
        RefreshOrders();
    }

    private void RefreshOrders()
    {
        try
        {
            var rows = PaymentRepository.GetOrders(_user, !(ShowPaidCheck.IsChecked ?? false) && !(ShowArchiveCheck.IsChecked ?? false), ShowArchiveCheck.IsChecked ?? false);
            OrdersGrid.ItemsSource = rows;
            StatusText.Text = $"Заказов в списке: {rows.Count}";
        }
        catch (Exception ex) { MessageBox.Show("Не удалось загрузить заказы: " + ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshOrders();
    private void Filter_Changed(object sender, RoutedEventArgs e) => RefreshOrders();

    private void Pay_Click(object sender, RoutedEventArgs e)
    {
        if (OrdersGrid.SelectedItem is not OrderPaymentSummary order)
        {
            MessageBox.Show("Сначала выберите заказ.", "Оплата", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (order.PaymentStatus == "Refunded")
        {
            MessageBox.Show("Заказ полностью возвращён. Повторная оплата запрещена.", "Оплата", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (order.Remaining <= 0m)
        {
            MessageBox.Show("Этот заказ уже оплачен полностью.", "Оплата", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new PaymentWindow(_user, order.OrderId) { Owner = this }.ShowDialog();
        RefreshOrders();
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (OrdersGrid.SelectedItem is not OrderPaymentSummary order) { MessageBox.Show("Выберите заказ."); return; }
        new OrderDetailsWindow(_user, order.OrderId) { Owner = this }.ShowDialog();
        RefreshOrders();
    }
    private void OrdersGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => Details_Click(sender, e);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
