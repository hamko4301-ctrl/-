using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed class ShiftManagementWindow : Window
{
    private readonly AppUser _actor;
    private readonly ComboBox _cookBox = new();
    private readonly TextBox _openingCashBox = new();
    private readonly TextBlock _status = new();

    public ShiftManagementWindow(AppUser actor)
    {
        RoleAccess.Require(actor, "Administrator");
        _actor = actor;
        Title = "Управление кассовой сменой";
        Width = 760;
        Height = 560;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(10, 7, 9));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = "ФЕНИКС-БАГАН  /  КАССОВАЯ СМЕНА", FontSize = 25, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(255, 190, 195)), Margin = new Thickness(0,0,0,18) });
        _status.TextWrapping = TextWrapping.Wrap;
        _status.FontSize = 17;
        _status.Margin = new Thickness(0,0,0,22);
        root.Children.Add(_status);
        root.Children.Add(new TextBlock { Text = "Основной повар", FontSize = 16, Margin = new Thickness(0,0,0,6) });
        _cookBox.DisplayMemberPath = "Name";
        _cookBox.SelectedValuePath = "Id";
        _cookBox.MinHeight = 44;
        _cookBox.Margin = new Thickness(0,0,0,14);
        root.Children.Add(_cookBox);
        root.Children.Add(new TextBlock { Text = "Начальный размен, ₽", FontSize = 16, Margin = new Thickness(0,0,0,6) });
        _openingCashBox.MinHeight = 44;
        _openingCashBox.FontSize = 18;
        _openingCashBox.Padding = new Thickness(10,7,10,7);
        _openingCashBox.Text = "0";
        root.Children.Add(_openingCashBox);

        var actions = new WrapPanel { Margin = new Thickness(0,22,0,0) };
        actions.Children.Add(MakeButton("ОТКРЫТЬ СМЕНУ", OpenShift_Click));
        actions.Children.Add(MakeButton("ЗАКРЫТЬ СМЕНУ", CloseShift_Click));
        actions.Children.Add(MakeButton("ОБНОВИТЬ", (_,_) => RefreshState()));
        root.Children.Add(actions);
        root.Children.Add(new TextBlock { Text = "Смена общая для всех сотрудников. Максимальная продолжительность — 20 часов.", Foreground = new SolidColorBrush(Color.FromRgb(190,160,165)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,24,0,0) });
        Content = root;
        RefreshState();
    }

    private Button MakeButton(string caption, RoutedEventHandler handler)
    {
        var b = new Button { Content = caption, MinHeight = 52, MinWidth = 170, Padding = new Thickness(16,10,16,10), Margin = new Thickness(0,0,12,10), FontWeight = FontWeights.Bold, FontSize = 14, Background = new SolidColorBrush(Color.FromRgb(67,14,25)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(190,35,55)), BorderThickness = new Thickness(1.5) };
        b.Click += handler;
        return b;
    }

    private void RefreshState()
    {
        var cooks = StaffShiftRepository.GetStaff(_actor).Where(x => x.Role == "Cook" && x.IsActive).ToList();
        _cookBox.ItemsSource = cooks;
        var shiftId = StaffShiftRepository.GetOpenShiftId();
        if (shiftId is null)
        {
            _status.Text = "СМЕНА ЗАКРЫТА\nДля открытия выберите основного повара и укажите сумму размена.";
            _cookBox.IsEnabled = true;
            _openingCashBox.IsEnabled = true;
            return;
        }

        _cookBox.IsEnabled = false;
        _openingCashBox.IsEnabled = false;
        var summary = StaffShiftRepository.GetShiftCloseSummary(_actor, shiftId.Value);
        var expires = summary.OpenedAt.AddHours(20);
        var remaining = expires - DateTimeOffset.Now;
        _status.Text = remaining > TimeSpan.Zero
            ? $"СМЕНА ОТКРЫТА\nНачальный размен: {summary.OpeningCash:N2} ₽\nДо предельного срока: {remaining.TotalHours:N1} ч."
            : $"СМЕНА ПРОСРОЧЕНА\nНачальный размен: {summary.OpeningCash:N2} ₽\nЗакройте смену. Новые платежи и возвраты заблокированы.";
    }

    private void OpenShift_Click(object sender, RoutedEventArgs e)
    {
        if (StaffShiftRepository.GetOpenShiftId() is not null)
        {
            MessageBox.Show(this, "Кассовая смена уже открыта.", "Управление сменой", MessageBoxButton.OK, MessageBoxImage.Information);
            RefreshState();
            return;
        }
        if (_cookBox.SelectedValue is not long cookId)
        {
            MessageBox.Show(this, "Выберите основного повара.", "Открытие смены", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!decimal.TryParse(_openingCashBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var cash) &&
            !decimal.TryParse(_openingCashBox.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out cash) || cash < 0m)
        {
            MessageBox.Show(this, "Введите корректную неотрицательную сумму размена.", "Открытие смены", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (cash == 0m && MessageBox.Show(this, "Открыть смену без начальной наличности?", "Нулевой размен", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            StaffShiftRepository.OpenShift(_actor, cookId, cash, cash == 0m);
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось открыть смену", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void CloseShift_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var id = StaffShiftRepository.GetOpenShiftId();
            if (id is null) throw new InvalidOperationException("Нет открытой кассовой смены.");
            var preview = StaffShiftRepository.GetShiftCloseSummary(_actor, id.Value);
            var dialog = new ShiftCloseConfirmationWindow(preview) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var closed = StaffShiftRepository.CloseShift(_actor, dialog.CountedCashAmount, preview);
            var final = StaffShiftRepository.GetShiftCloseSummary(_actor, closed.Id);
            MessageBox.Show(this, $"Смена №{closed.Id} закрыта.\nОжидаемая наличность: {final.ExpectedCash:N2} ₽\nПересчитано: {final.CountedCashAmount:N2} ₽\nРасхождение: {final.CashVarianceAmount:N2} ₽\nЧистая выручка: {closed.NetRevenue:N2} ₽", "Смена закрыта", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось закрыть смену", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
