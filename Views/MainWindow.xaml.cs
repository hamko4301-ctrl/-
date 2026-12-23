using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using System.Media;
using System.Windows.Media.Effects;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class MainWindow : Window
{
    private readonly AppUser _user;
    private DateTime _selectedDate = DateTime.Today;
    private readonly DispatcherTimer _notificationTimer;
    private readonly DispatcherTimer _clockTimer;
    private bool _openingNewOrder;
    private long _lastSeenOrderId;
    private readonly HashSet<long> _beforeDueNotified = new();
    private readonly Dictionary<long, DateTime> _lastOverdueNotification = new();
    private Dictionary<string, string> _runtimeSettings = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Times = Enumerable.Range(0, 20)
        .Select(i => TimeSpan.FromHours(10) + TimeSpan.FromMinutes(30 + i * 30))
        .Select(t => t.ToString(@"hh\:mm")).ToArray();

    public MainWindow(AppUser user)
    {
        InitializeComponent();
        _user = user;
        UserText.Text = user.IsTestMode
            ? $"ТЕСТОВЫЙ РЕЖИМ · {user.DisplayName} · {RoleName(user.Role)}"
            : $"Кассир: {user.DisplayName} · {RoleName(user.Role)}";
        _runtimeSettings = SettingsRepository.GetAll();
        RefreshScreen();
        _lastSeenOrderId = NotificationRepository.GetLatestOrderId();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
        _clockTimer.Start();
        _notificationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _notificationTimer.Tick += NotificationTimer_Tick;
        _notificationTimer.Start();
        Closed += (_, _) => { _clockTimer.Stop(); _notificationTimer.Stop(); };
    }

    private void RefreshScreen()
    {
        DateText.Text = _selectedDate.ToString("dddd, dd.MM.yyyy");
        ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
        DateCalendar.SelectedDate = _selectedDate;
        BuildTimeTiles();
    }

    private void BuildTimeTiles()
    {
        TimeGrid.Children.Clear();
        IReadOnlyList<ScheduleOrder> orders;
        try { orders = ScheduleRepository.GetOrders(_user, _selectedDate); }
        catch (Exception ex)
        {
            orders = Array.Empty<ScheduleOrder>();
            System.Diagnostics.Debug.WriteLine("Schedule load failed: " + ex);
        }

        foreach (string time in Times)
        {
            var slotOrders = orders.Where(o => TimeSpan.TryParse(o.PickupTime, out var t) && t == TimeSpan.Parse(time)).ToList();
            var (background, border, glow) = GetSlotColors(slotOrders, time);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = time, FontSize = 37, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brushes.White
            });
            labels.Children.Add(new TextBlock
            {
                Text = $"Заказов: {slotOrders.Count}", FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(235, 222, 225)),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0)
            });
            var button = new Button
            {
                Content = labels, Style = (Style)FindResource("TimeTileButtonStyle"),
                Background = background, BorderBrush = border, BorderThickness = new Thickness(1.5),
                MinHeight = 75, Tag = time, Cursor = Cursors.Hand,
                Effect = new DropShadowEffect { Color = glow, BlurRadius = slotOrders.Count == 0 ? 4 : 15, ShadowDepth = 0, Opacity = slotOrders.Count == 0 ? 0.08 : 0.45 }
            };
            button.Click += TimeTile_Click;
            TimeGrid.Children.Add(button);
        }

        var nearestCount = orders.Count(o =>
            string.Equals(o.PickupTime, "Ближайшее", StringComparison.OrdinalIgnoreCase));
        NearestSubtitleText.Text = nearestCount == 0
            ? "Только заказы с пометкой «Ближайшее» · нет заказов"
            : $"Только заказы с пометкой «Ближайшее» · {nearestCount}"; 
        RefreshDailyDashboard();
    }

    private void RefreshDailyDashboard()
    {
        try
        {
            var summary = ShiftOrderDashboardRepository.GetDailySummary(_user, _selectedDate);
            DailyOrdersCountText.Text = summary.OrderCount.ToString();
            DailyExpectedAmountText.Text = summary.ExpectedAmountDisplay;
        }
        catch (Exception ex)
        {
            DailyOrdersCountText.Text = "—";
            DailyExpectedAmountText.Text = "—";
            System.Diagnostics.Debug.WriteLine("Daily orders summary failed: " + ex.Message);
        }

        try
        {
            var shiftState = StaffShiftRepository.GetDashboardShiftStatus();
            if (!shiftState.IsOpen)
            {
                ShiftStatusText.Text = "СМЕНА: ЗАКРЫТА";
                ShiftManagementButton.Content = "ОТКРЫТЬ СМЕНУ";
                ShiftStatusText.Foreground = Brushes.LightGray;
                ShiftStatusDot.Fill = Brushes.Gray;
            }
            else if (shiftState.IsExpired)
            {
                ShiftStatusText.Text = "СМЕНА: ПРОСРОЧЕНА";
                ShiftManagementButton.Content = "ЗАКРЫТЬ СМЕНУ";
                ShiftStatusText.Foreground = Brushes.OrangeRed;
                ShiftStatusDot.Fill = Brushes.OrangeRed;
            }
            else
            {
                ShiftStatusText.Text = "СМЕНА ОТКРЫТА";
                ShiftManagementButton.Content = "ЗАКРЫТЬ СМЕНУ";
                ShiftStatusText.Foreground = Brushes.LightGreen;
                ShiftStatusDot.Fill = Brushes.LimeGreen;
            }
        }
        catch (Exception ex)
        {
            ShiftStatusText.Text = "СМЕНА: НЕТ ДАННЫХ";
            ShiftManagementButton.Content = "УПРАВЛЕНИЕ СМЕНОЙ";
            ShiftStatusText.Foreground = Brushes.OrangeRed;
            ShiftStatusDot.Fill = Brushes.OrangeRed;
            System.Diagnostics.Debug.WriteLine("Shift state lookup failed: " + ex.Message);
        }
    }

    private (Brush Background, Brush Border, Color Glow) GetSlotColors(IReadOnlyList<ScheduleOrder> orders, string time)
    {
        if (orders.Count == 0)
            return (new SolidColorBrush(Color.FromRgb(15, 13, 15)), new SolidColorBrush(Color.FromRgb(85, 65, 70)), Color.FromRgb(90, 60, 65));

        var due = _selectedDate.Date + TimeSpan.Parse(time);
        bool overdue = orders.Any(o => o.CookingStatus != "Ready" && due < DateTime.Now);
        if (overdue)
            return (new LinearGradientBrush(Color.FromRgb(115, 8, 18), Color.FromRgb(35, 5, 9), 90), new SolidColorBrush(Color.FromRgb(255, 54, 65)), Color.FromRgb(255, 35, 48));
        bool waiting = orders.Any(o => o.CookingStatus != "Ready");
        if (waiting)
            return (new LinearGradientBrush(Color.FromRgb(105, 65, 5), Color.FromRgb(35, 21, 5), 90), new SolidColorBrush(Color.FromRgb(255, 184, 35)), Color.FromRgb(255, 166, 25));
        return (new LinearGradientBrush(Color.FromRgb(5, 95, 35), Color.FromRgb(4, 30, 17), 90), new SolidColorBrush(Color.FromRgb(48, 235, 91)), Color.FromRgb(40, 235, 80));
    }

    private void TimeTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string time })
            new TimeSlotOrdersWindow(_user, _selectedDate, time) { Owner = this }.ShowDialog();
        BuildTimeTiles();
    }

    private void NotificationTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            _runtimeSettings = SettingsRepository.GetAll();
            var shiftWarning = StaffShiftRepository.TryMarkShiftExpiryWarning(DateTimeOffset.Now);
            if (shiftWarning is not null)
            {
                var title = shiftWarning.IsExpired ? "СМЕНА ПРОСРОЧЕНА" : "СМЕНА ЗАКАНЧИВАЕТСЯ";
                var message = shiftWarning.IsExpired
                    ? "Смена превысила 20 часов. Новые платежи и возвраты заблокированы; закройте смену."
                    : "До окончания кассовой смены осталось два часа. Подготовьте пересчёт и закрытие.";
                ShowNotification(title, message);
            }
            var fresh = NotificationRepository.GetOrdersAfter(_lastSeenOrderId);
            if (GetSetting("NotifyNewOrder", "1") == "1")
                foreach (var order in fresh) ShowNotification("НОВЫЙ ЗАКАЗ", $"Заказ №{order.Number} · {order.Guest}");
            if (fresh.Count > 0) _lastSeenOrderId = Math.Max(_lastSeenOrderId, fresh.Max(x => x.Id));
            var active = NotificationRepository.GetActiveTimedOrders();
            var activeIds = active.Select(x => x.Id).ToHashSet();
            foreach (var id in _beforeDueNotified.Where(x => !activeIds.Contains(x)).ToArray()) _beforeDueNotified.Remove(id);
            foreach (var id in _lastOverdueNotification.Keys.Where(x => !activeIds.Contains(x)).ToArray()) _lastOverdueNotification.Remove(id);
            var now = DateTime.Now;
            int beforeMinutes = int.TryParse(GetSetting("NotifyBeforeMinutes", "10"), out var bm) ? Math.Clamp(bm, 1, 120) : 10;
            int repeatMinutes = int.TryParse(GetSetting("NotifyRepeatMinutes", "5"), out var rm) ? Math.Clamp(rm, 1, 60) : 5;
            foreach (var order in active)
            {
                if (order.DueAt is not DateTime due) continue;
                if (GetSetting("NotifyBeforeDue", "1") == "1" && now >= due.AddMinutes(-beforeMinutes) && now < due && _beforeDueNotified.Add(order.Id))
                    ShowNotification("СКОРО ВЫДАЧА", $"Заказ №{order.Number} · до выдачи {Math.Max(1, (int)Math.Ceiling((due-now).TotalMinutes))} мин.");
                if (now >= due && GetSetting("NotifyDue", "1") == "1" && (!_lastOverdueNotification.TryGetValue(order.Id, out var last) || now - last >= TimeSpan.FromMinutes(repeatMinutes)))
                { ShowNotification("ВРЕМЯ ВЫДАЧИ НАСТУПИЛО", $"Заказ №{order.Number} не отмечен как готовый."); _lastOverdueNotification[order.Id] = now; }
            }
            if (_selectedDate.Date == DateTime.Today) BuildTimeTiles();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Notification polling failed: " + ex.Message); }
    }

    private string GetSetting(string key, string fallback) => _runtimeSettings.TryGetValue(key, out var value) ? value : fallback;
    private void ShowNotification(string title, string message)
    {
        var toast = new NotificationToast(title, message); toast.Show();
        if (GetSetting("SoundsEnabled", "0") == "1") SystemSounds.Exclamation.Play();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
        if (MatchesHotkey("HotkeyNewOrder", "F1", pressed)) { NewOrder_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (MatchesHotkey("HotkeyCalendar", "F2", pressed)) { DateCalendar.SelectedDate = _selectedDate; DatePopup.IsOpen = true; e.Handled = true; return; }
        if (MatchesHotkey("HotkeyOrders", "F3", pressed)) { OpenOrders("Заказы"); e.Handled = true; return; }
        if (MatchesHotkey("HotkeyPayment", "F4", pressed)) { OpenOrders("Оплата"); e.Handled = true; return; }
    }
    private bool MatchesHotkey(string setting, string fallback, Key pressed) => Enum.TryParse<Key>(GetSetting(setting, fallback), true, out var key) && key == pressed;
    private void OpenOrders(string mode)
    {
        if (_user.Role is not ("Administrator" or "Cashier" or "Cook")) return;
        var actor = mode == "Оплата" && _user.Role == "Cook" ? RequestAdministrator() : _user;
        if (actor is null) return;
        new OrdersWindow(actor) { Owner = this, Title = mode + " — Феникс-Баган" }.ShowDialog();
        BuildTimeTiles();
    }
    private static string RoleName(string role) => role switch { "Administrator" => "Администратор", "Cashier" => "Кассир", "Cook" => "Повар", _ => role };

    private void NewOrder_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role is "Administrator" or "Cashier" ? _user : RequestAdministrator();
        if (actor is null) return;
        if (_openingNewOrder) return;

        _openingNewOrder = true;
        try
        {
            var existing = DraftRepository.GetActive(actor.Id);
            long draftId;

            if (existing != null)
            {
                var choice = MessageBox.Show("У вас есть сохранённый черновик.\n\nДа — продолжить существующий черновик.\nНет — удалить его вместе с позициями и начать заново.\nОтмена — вернуться.", "Черновик заказа", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel) return;

                if (choice == MessageBoxResult.Yes)
                {
                    draftId = existing.Id;
                }
                else
                {
                    draftId = DraftRepository.ReplaceActive(actor.Id, existing.Id);
                }
            }
            else
            {
                draftId = DraftRepository.CreateNew(actor.Id);
            }

            new NewOrderWindow(actor, draftId) { Owner = this }.ShowDialog();
            BuildTimeTiles();
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Черновик заказа", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (UnauthorizedAccessException ex)
        {
            MessageBox.Show(ex.Message, "Доступ запрещён", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _openingNewOrder = false;
        }
    }

    private void Nearest_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var nearestOrders = ScheduleRepository.GetOrders(_user, _selectedDate)
                .Where(o => string.Equals(o.PickupTime, "Ближайшее", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (nearestOrders.Count == 0)
            {
                MessageBox.Show("На выбранный день нет заказов с пометкой «Ближайшее». Заказы с конкретным временем находятся в своих временных ячейках.",
                    "Ближайшее", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            new TimeSlotOrdersWindow(_user, _selectedDate, "Ближайшее") { Owner = this }.ShowDialog();
            BuildTimeTiles();
        }
        catch (Exception ex) { MessageBox.Show("Не удалось открыть ближайшие заказы: " + ex.Message, "Ошибка"); }
    }

    private void CalendarButton_Click(object sender, RoutedEventArgs e) { DateCalendar.SelectedDate = _selectedDate; DatePopup.IsOpen = true; }
    private void DateCalendar_SelectedDatesChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!DatePopup.IsOpen) return;
        if (DateCalendar.SelectedDate is DateTime date) { _selectedDate = date.Date; DatePopup.IsOpen = false; RefreshScreen(); }
    }
    private void PreviousDay_Click(object sender, RoutedEventArgs e) { _selectedDate = _selectedDate.AddDays(-1); RefreshScreen(); }
    private void NextDay_Click(object sender, RoutedEventArgs e) { _selectedDate = _selectedDate.AddDays(1); RefreshScreen(); }
    private void SettingsMenu_Click(object sender, RoutedEventArgs e)
    {
        Settings_Click(sender, e);
    }

    private void ShiftManagement_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        new ShiftManagementWindow(actor) { Owner = this }.ShowDialog();
        _runtimeSettings = SettingsRepository.GetAll();
        RefreshScreen();
    }
    private void SwitchUser_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Вернуться к окну авторизации?", "Смена пользователя", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var login = new LoginWindow(); Application.Current.MainWindow = login; login.Show(); Close();
    }
    private AppUser? RequestAdministrator()
    {
        var prompt = new AdminPasswordWindow { Owner = this };
        if (prompt.ShowDialog() != true || prompt.Administrator is null) return null;
        // Временное право администратора только для этого окна/действия.
        // Идентификатор и имя остаются текущего сотрудника для корректной атрибуции.
        return new AppUser(_user.Id, _user.DisplayName, _user.Login, "Administrator", _user.IsTestMode);
    }

    private void AdminMenu_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        new SettingsWindow(actor, "Menu", "MenuDishes") { Owner = this }.ShowDialog();
    }
    private void Orders_Click(object sender, RoutedEventArgs e) => OpenOrders("Заказы");
    private void Staff_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        new SettingsWindow(actor, "System", "Staff") { Owner = this }.ShowDialog();
        RefreshScreen();
    }
    private void Reports_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        new ReportsWindow(actor) { Owner = this }.ShowDialog();
    }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        try { new SettingsWindow(actor) { Owner = this }.ShowDialog(); }
        finally { _runtimeSettings = SettingsRepository.GetAll(); RefreshScreen(); }
    }
    private void Printers_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        new SettingsWindow(actor, "Printing") { Owner = this }.ShowDialog();
    }
    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        var actor = _user.Role == "Administrator" ? _user : RequestAdministrator();
        if (actor is null) return;
        if (MessageBox.Show("Закрыть программу?", "Выход", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Application.Current.Shutdown();
    }
}
