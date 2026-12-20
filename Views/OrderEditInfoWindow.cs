using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed class OrderEditInfoWindow : Window
{
    private static readonly string[] PickupTimes = { "Ближайшее", "10:30", "11:00", "11:30", "12:00", "12:30", "13:00", "13:30", "14:00", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00", "17:30", "18:00", "18:30", "19:00", "19:30" };
    private readonly AppUser _user;
    private readonly OrderEditSession _session;
    private readonly ComboBox _guestBox = new();
    private readonly RadioButton _pickup = new() { Content = "САМОВЫВОЗ", GroupName = "pickup" };
    private readonly RadioButton _delivery = new() { Content = "ДОСТАВКА", GroupName = "pickup" };
    private readonly DatePicker _date = new();
    private readonly ComboBox _time = new();
    private readonly ComboBox _area = new();
    private readonly ComboBox _village = new();
    private readonly TextBox _address = new();
    private readonly TextBlock _fee = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.LightCoral, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _deliveryPanel = new();
    private bool _loading;

    public OrderEditInfoWindow(AppUser user, OrderEditSession session)
    {
        RoleAccess.Require(user, "Administrator", "Cashier");
        _user = user;
        _session = session;
        Title = "Данные существующего заказа";
        Width = 760;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(Color.FromRgb(12, 8, 10));
        Foreground = Brushes.White;
        Style = new Style(typeof(Window));

        BuildUi();
        LoadValues();
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var close = Button("✕", 52);
        close.Click += (_, _) => DialogResult = false;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = $"РЕДАКТИРОВАНИЕ · ЗАКАЗ № {_session.InitialSnapshot.OrderNumber}", FontSize = 25, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(header);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        var body = new StackPanel();
        scroll.Content = body;

        body.Children.Add(Label("ГОСТЬ"));
        _guestBox.DisplayMemberPath = "FullName";
        _guestBox.Height = 42;
        _guestBox.Margin = new Thickness(0, 4, 0, 12);
        _guestBox.ItemsSource = GuestRepository.Search("");
        body.Children.Add(_guestBox);

        body.Children.Add(Label("ПОЛУЧЕНИЕ"));
        var pickupPanel = new StackPanel { Orientation = Orientation.Horizontal };
        StyleRadio(_pickup); StyleRadio(_delivery);
        _pickup.Checked += (_, _) => ToggleDelivery();
        _delivery.Checked += (_, _) => ToggleDelivery();
        pickupPanel.Children.Add(_pickup); pickupPanel.Children.Add(_delivery);
        body.Children.Add(pickupPanel);

        var schedule = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 12) };
        _date.Width = 180; _date.Margin = new Thickness(0, 0, 8, 0);
        _time.Width = 180; _time.ItemsSource = PickupTimes;
        schedule.Children.Add(_date); schedule.Children.Add(_time);
        body.Children.Add(schedule);

        _deliveryPanel.Margin = new Thickness(0, 4, 0, 8);
        _deliveryPanel.Children.Add(Label("ЗОНА ДОСТАВКИ"));
        _area.ItemsSource = new[] { "Town", "Village" };
        _area.SelectedValuePath = ".";
        _area.Height = 38;
        _area.SelectionChanged += (_, _) => RefreshDelivery();
        _deliveryPanel.Children.Add(_area);
        _deliveryPanel.Children.Add(Label("НАСЕЛЁННЫЙ ПУНКТ"));
        _village.DisplayMemberPath = "Name";
        _village.Height = 38;
        _village.ItemsSource = DeliveryRepository.Villages();
        _village.SelectionChanged += (_, _) => RefreshDelivery();
        _deliveryPanel.Children.Add(_village);
        _deliveryPanel.Children.Add(Label("АДРЕС"));
        _address.MinHeight = 42; _address.TextWrapping = TextWrapping.Wrap;
        _deliveryPanel.Children.Add(_address);
        _fee.Margin = new Thickness(0, 6, 0, 0);
        _deliveryPanel.Children.Add(_fee);
        body.Children.Add(_deliveryPanel);
        body.Children.Add(_error);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(actions, 2);
        var cancel = Button("ОТМЕНА", 140); cancel.Click += (_, _) => DialogResult = false;
        var save = Button("СОХРАНИТЬ ДАННЫЕ", 220); save.Click += Save_Click;
        actions.Children.Add(cancel); actions.Children.Add(save);
        root.Children.Add(actions);
    }

    private void LoadValues()
    {
        _loading = true;
        var values = _session.EditableValues;
        _guestBox.SelectedItem = _guestBox.Items.Cast<Guest>().FirstOrDefault(x => x.Id == values.GuestId);
        _pickup.IsChecked = values.PickupType == "Pickup";
        _delivery.IsChecked = values.PickupType == "Delivery";
        _date.SelectedDate = DateTime.TryParseExact(values.PickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : DateTime.Today;
        _time.SelectedItem = values.PickupTime;
        _area.SelectedItem = values.DeliveryArea;
        _village.SelectedItem = _village.Items.Cast<DeliveryVillage>().FirstOrDefault(x => x.Id == values.DeliveryVillageId);
        _address.Text = values.DeliveryAddress ?? string.Empty;
        _loading = false;
        ToggleDelivery();
    }

    private void ToggleDelivery()
    {
        if (_deliveryPanel is null) return;
        _deliveryPanel.Visibility = _delivery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (!_loading && _delivery.IsChecked == true) RefreshDelivery();
    }

    private void RefreshDelivery()
    {
        if (_loading || _delivery.IsChecked != true) return;
        _village.Visibility = _area.SelectedItem?.ToString() == "Village" ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var area = _area.SelectedItem?.ToString();
            var villageId = _village.SelectedItem is DeliveryVillage village ? village.Id : (long?)null;
            _fee.Text = area is "Town" or "Village" ? $"Тариф: {DeliveryRepository.Quote(area, area == "Village" ? villageId : null):0.00} ₽" : "Тариф: выберите зону";
        }
        catch (Exception ex) { _fee.Text = "Тариф недоступен: " + ex.Message; }
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            _error.Text = string.Empty;
            if (_guestBox.SelectedItem is not Guest guest) throw new InvalidOperationException("Выберите гостя.");
            if (_date.SelectedDate is not DateTime date) throw new InvalidOperationException("Выберите дату выдачи.");
            if (_time.SelectedItem is not string time || string.IsNullOrWhiteSpace(time)) throw new InvalidOperationException("Выберите время выдачи.");

            var pickupType = _delivery.IsChecked == true ? "Delivery" : "Pickup";
            string? area = null; long? villageId = null; string? address = null; decimal fee = 0m;
            if (pickupType == "Delivery")
            {
                area = _area.SelectedItem?.ToString();
                if (area is not ("Town" or "Village")) throw new InvalidOperationException("Выберите зону доставки.");
                villageId = area == "Village" && _village.SelectedItem is DeliveryVillage village ? village.Id : null;
                if (area == "Village" && !villageId.HasValue) throw new InvalidOperationException("Выберите населённый пункт.");
                if (string.IsNullOrWhiteSpace(_address.Text)) throw new InvalidOperationException("Укажите адрес доставки.");
                fee = DeliveryRepository.Quote(area, villageId);
                address = _address.Text.Trim();
            }

            _session.UpdateEditableValues(_session.EditableValues with
            {
                GuestId = guest.Id,
                PickupType = pickupType,
                PickupDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PickupTime = time,
                DeliveryArea = area,
                DeliveryVillageId = villageId,
                DeliveryAddress = address,
                DeliveryFee = fee
            });
            DialogResult = true;
        }
        catch (Exception ex) { _error.Text = ex.Message; }
    }

    private static TextBlock Label(string text) => new() { Text = text, Foreground = Brushes.LightCoral, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 3) };
    private static Button Button(string text, double width) => new() { Content = text, Width = width, Height = 46, Margin = new Thickness(5), Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(125, 10, 22)), BorderBrush = Brushes.IndianRed, FontWeight = FontWeights.Bold };
    private static void StyleRadio(RadioButton radio) { radio.Margin = new Thickness(4); radio.Padding = new Thickness(14, 8, 14, 8); radio.Foreground = Brushes.White; radio.Background = new SolidColorBrush(Color.FromRgb(55, 15, 22)); }
}
