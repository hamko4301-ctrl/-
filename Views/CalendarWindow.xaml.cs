using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class CalendarWindow : Window
{
    private readonly AppUser _user;
    public CalendarWindow(AppUser user)
    {
        InitializeComponent(); _user = user; SelectedDatePicker.SelectedDate = DateTime.Today; RefreshOrders();
    }
    private void RefreshOrders()
    {
        var date = SelectedDatePicker.SelectedDate?.Date ?? DateTime.Today;
        var pickupIds = ScheduleRepository.GetOrders(_user, date).Select(x => x.Id).ToHashSet();
        var rows = PaymentRepository.GetOrders(_user, false, false)
            .Where(x => pickupIds.Contains(x.OrderId))
            .ToList();
        OrdersGrid.ItemsSource = rows;
        StatusText.Text = $"Активных заказов за {date:dd.MM.yyyy}: {rows.Count}";
    }
    private void Date_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) RefreshOrders(); }
    private void Today_Click(object sender, RoutedEventArgs e) { SelectedDatePicker.SelectedDate = DateTime.Today; RefreshOrders(); }
    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (OrdersGrid.SelectedItem is not OrderPaymentSummary order) { MessageBox.Show("Выберите заказ."); return; }
        new OrderDetailsWindow(_user, order.OrderId) { Owner = this }.ShowDialog(); RefreshOrders();
    }
    private void OrdersGrid_DoubleClick(object sender, MouseButtonEventArgs e) => Details_Click(sender, e);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
