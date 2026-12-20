using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Globalization;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class NewOrderWindow : Window
{
    private readonly AppUser _user;
    private readonly long _draftId;
    private long? _guestId;
    private bool _loading;
    private bool _deliveryWindowOpen;
    private bool _deliveryConfigured;
    private DateTime _selectedPickupDate = DateTime.Today;
    private string? _selectedPickupTime;
    private static readonly string[] PickupTimes =
    {
        "Ближайшее","10:30","11:00","11:30","12:00","12:30","13:00","13:30",
        "14:00","14:30","15:00","15:30","16:00","16:30","17:00","17:30",
        "18:00","18:30","19:00","19:30"
    };

    public NewOrderWindow(AppUser user, long draftId)
    {
        // XAML can raise RadioButton.Checked while InitializeComponent is still
        // creating named controls. Suppress handlers until every control exists.
        RoleAccess.Require(user, "Administrator", "Cashier");
        _loading = true;
        InitializeComponent();
        _user = user;
        _draftId = draftId;
        LoadGuests("");
        var draft = DraftRepository.GetById(user.Id, draftId);
        if (draft is null)
            throw new InvalidOperationException("Черновик не найден или принадлежит другому сотруднику.");

        _guestId = draft.GuestId;
        PickupRadio.IsChecked = draft.PickupType != "Delivery";
        DeliveryRadio.IsChecked = draft.PickupType == "Delivery";
        _selectedPickupDate = DateTime.TryParseExact(draft.PickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var savedDate)
            ? savedDate.Date
            : DateTime.Today;
        PickupDatePicker.SelectedDate = _selectedPickupDate;
        _selectedPickupTime = draft.PickupTime;
        if (_guestId.HasValue)
        {
            var guest = GuestRepository.Search("").FirstOrDefault(g => g.Id == _guestId.Value);
            if (guest != null) SelectedGuestText.Text = $"Выбран: {guest.FullName} · {guest.Phone} · {guest.BirthDate}";
        }
        BuildTimeTiles();
        _loading = false;
        SaveDraft();
        try
        {
            _deliveryConfigured = DeliveryRepository.GetDraftDelivery(_draftId)?.IsComplete == true;
        }
        catch
        {
            _deliveryConfigured = false;
        }
        RefreshDeliverySummary();
        UpdateConfirmState();
    }

    private void BuildTimeTiles()
    {
        TimeGrid.Children.Clear();
        IReadOnlyList<ScheduleOrder> orders;
        try { orders = ScheduleRepository.GetOrders(_user, _selectedPickupDate); }
        catch (Exception ex)
        {
            orders = Array.Empty<ScheduleOrder>();
            System.Diagnostics.Debug.WriteLine("New-order schedule load failed: " + ex);
        }

        foreach (string time in PickupTimes)
        {
            List<ScheduleOrder> slotOrders;
            if (time == "Ближайшее")
            {
                var upcoming = orders.Where(o =>
                    string.Equals(o.PickupTime, "Ближайшее", StringComparison.OrdinalIgnoreCase) ||
                    (TimeSpan.TryParse(o.PickupTime, out var t) && t >= DateTime.Now.TimeOfDay))
                    .ToList();
                slotOrders = upcoming;
            }
            else
            {
                slotOrders = orders.Where(o => string.Equals(o.PickupTime, time, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var colors = GetTileColors(slotOrders, time);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = time, FontSize = time == "Ближайшее" ? 17 : 20, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
                Foreground = Brushes.White
            });
            if (time != "Ближайшее")
                labels.Children.Add(new TextBlock
                {
                    Text = $"Заказов: {slotOrders.Count}", FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(235, 222, 225)),
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0)
                });

            var button = new Button
            {
                Content = labels, Style = (Style)FindResource("TileButton"),
                Background = colors.Background, BorderBrush = colors.Border,
                MinHeight = 58, Tag = time,
                Effect = new DropShadowEffect { Color = colors.Glow, BlurRadius = slotOrders.Count == 0 ? 2 : 10, ShadowDepth = 0, Opacity = slotOrders.Count == 0 ? 0.05 : 0.3 }
            };
            if (string.Equals(_selectedPickupTime, time, StringComparison.OrdinalIgnoreCase))
            {
                button.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 75, 91));
                button.BorderThickness = new Thickness(3);
                button.Effect = new DropShadowEffect { Color = Color.FromRgb(255, 35, 55), BlurRadius = 18, ShadowDepth = 0, Opacity = 0.75 };
            }
            button.Click += TimeTile_Click;
            TimeGrid.Children.Add(button);
        }
    }

    private (Brush Background, Brush Border, Color Glow) GetTileColors(IReadOnlyList<ScheduleOrder> orders, string time)
    {
        if (orders.Count == 0)
            return (new SolidColorBrush(Color.FromRgb(23, 20, 23)), new SolidColorBrush(Color.FromRgb(85, 65, 70)), Color.FromRgb(90, 60, 65));

        bool overdue;
        if (time == "Ближайшее")
            overdue = orders.Any(o => o.CookingStatus != "Ready" && TimeSpan.TryParse(o.PickupTime, out var t) && _selectedPickupDate.Date + t < DateTime.Now);
        else
            overdue = orders.Any(o => o.CookingStatus != "Ready" && _selectedPickupDate.Date + TimeSpan.Parse(time) < DateTime.Now);

        if (overdue)
            return (new LinearGradientBrush(Color.FromRgb(115, 8, 18), Color.FromRgb(35, 5, 9), 90), new SolidColorBrush(Color.FromRgb(255, 54, 65)), Color.FromRgb(255, 35, 48));
        if (orders.Any(o => o.CookingStatus != "Ready"))
            return (new LinearGradientBrush(Color.FromRgb(105, 65, 5), Color.FromRgb(35, 21, 5), 90), new SolidColorBrush(Color.FromRgb(255, 184, 35)), Color.FromRgb(255, 166, 25));
        return (new LinearGradientBrush(Color.FromRgb(5, 95, 35), Color.FromRgb(4, 30, 17), 90), new SolidColorBrush(Color.FromRgb(48, 235, 91)), Color.FromRgb(40, 235, 80));
    }

    private void TimeTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string time })
        {
            _selectedPickupTime = time;
            SaveDraft();
            BuildTimeTiles();
            UpdateConfirmState();
        }
    }

    private void LoadGuests(string query) => GuestsList.ItemsSource = GuestRepository.Search(query);

    private void FindGuest_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        LoadGuests("");
        GuestPopup.IsOpen = true;
        SearchBox.Focus();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) LoadGuests(SearchBox.Text);
    }

    private void GuestsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GuestsList.SelectedItem is Guest guest)
        {
            _guestId = guest.Id;
            SelectedGuestText.Text = $" {guest.FullName}   ·   {guest.BirthDate}   ·   {guest.Phone}";
            GuestPopup.IsOpen = false;
            SaveDraft();
            UpdateConfirmState();
            if (DeliveryRadio.IsChecked == true)
                OpenDeliveryWindow();
        }
    }

    private void NewGuest_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new GuestCreateWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.CreatedGuestId.HasValue)
        {
            _guestId = dialog.CreatedGuestId.Value;
            LoadGuests("");
            var guest = GuestRepository.Search("").FirstOrDefault(g => g.Id == _guestId.Value);
            SelectedGuestText.Text = guest == null ? "Новый гость выбран" : $" {guest.FullName}   ·   {guest.BirthDate}   ·   {guest.Phone}";
            SaveDraft();
            UpdateConfirmState();
            if (DeliveryRadio.IsChecked == true)
                OpenDeliveryWindow();
        }
    }

    private void PickupType_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveDraft();
        RefreshDeliverySummary();
        UpdateConfirmState();

        if (DeliveryRadio.IsChecked == true)
        {
            OpenDeliveryWindow();
        }
        else
        {
            _deliveryConfigured = false;
            UpdateConfirmState();
        }
    }

    private void PickupDate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (PickupDatePicker.SelectedDate is DateTime date)
        {
            _selectedPickupDate = date.Date;
            SaveDraft();
            BuildTimeTiles();
            UpdateConfirmState();
        }
    }

    private void UpdateConfirmState()
    {
        if (ConfirmButton == null) return;

        bool deliveryComplete;
        if (DeliveryRadio?.IsChecked == true)
        {
            try
            {
                _deliveryConfigured = DeliveryRepository.GetDraftDelivery(_draftId)?.IsComplete == true || _deliveryConfigured;
            }
            catch
            {
            }
            deliveryComplete = _deliveryConfigured;
        }
        else
        {
            deliveryComplete = true;
        }

        ConfirmButton.IsEnabled = _guestId.HasValue
            && !string.IsNullOrWhiteSpace(_selectedPickupTime)
            && PickupDatePicker?.SelectedDate.HasValue == true
            && deliveryComplete;
    }

    private void RefreshDeliverySummary()
    {
        // Checked events may occur during XAML construction; named controls
        // are not guaranteed to be assigned until InitializeComponent returns.
        if (DeliveryRadio == null || DeliverySummaryText == null) return;

        if (DeliveryRadio.IsChecked != true)
        {
            DeliverySummaryText.Text = "Самовывоз";
            return;
        }
        var delivery = DeliveryRepository.GetDraftDelivery(_draftId);
        DeliverySummaryText.Text = delivery?.IsComplete == true
            ? $"{delivery.AreaDisplay} · {delivery.Address} · {delivery.Fee:0.00} ₽"
            : "Адрес доставки ещё не выбран";
    }

    private string? SelectedPickupType => DeliveryRadio.IsChecked == true ? "Delivery" : "Pickup";

    private void SaveDraft()
    {
        if (_loading || _draftId <= 0) return;
        DraftRepository.Update(_user.Id, _draftId, _guestId, SelectedPickupType, _selectedPickupDate, _selectedPickupTime);
    }

    private void OpenDeliveryWindow()
    {
        if (_loading || _deliveryWindowOpen) return;
        if (!_guestId.HasValue)
        {
            MessageBox.Show("Сначала выберите или создайте гостя.", "Не выбран гость", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _deliveryWindowOpen = true;
        try
        {
            var delivery = new DeliveryWindow(_user, _draftId, _guestId.Value) { Owner = this };
            if (delivery.ShowDialog() == true && delivery.Result?.IsComplete == true)
            {
                _deliveryConfigured = true;
                RefreshDeliverySummary();
                UpdateConfirmState();
            }
            else
            {
                UpdateConfirmState();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть оформление доставки:\n\n" + ex.Message,
                "Доставка", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _deliveryWindowOpen = false;
        }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        SaveDraft();
        if (!_guestId.HasValue) { MessageBox.Show("Сначала выберите или создайте гостя.", "Не выбран гость", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (string.IsNullOrWhiteSpace(_selectedPickupTime))
        { MessageBox.Show("Выберите время заказа.", "Не выбрано время", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (PickupDatePicker.SelectedDate is not DateTime)
        { MessageBox.Show("Выберите дату выдачи заказа.", "Не выбрана дата", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

        if (DeliveryRadio.IsChecked == true)
        {
            var savedDelivery = DeliveryRepository.GetDraftDelivery(_draftId);
            if (savedDelivery?.IsComplete != true)
            {
                OpenDeliveryWindow();
                savedDelivery = DeliveryRepository.GetDraftDelivery(_draftId);
                if (savedDelivery?.IsComplete != true) return;
            }
            RefreshDeliverySummary();
        }

        var menu = new MenuWindow(_draftId, _user) { Owner = this };
        menu.ShowDialog();
        if (menu.OrderCreated) Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Отменить создание заказа? Черновик будет удалён.",
            "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            DraftRepository.Delete(_user.Id, _draftId);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Не удалось удалить черновик", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Close();
}
