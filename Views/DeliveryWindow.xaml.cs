using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class DeliveryWindow : Window
{
    private readonly AppUser _user;
    private readonly long _draftId;
    private readonly long _guestId;
    private readonly List<GuestDeliveryAddress> _addresses;
    private long? _selectedAddressId;
    private bool _loading;
    public DraftDelivery? Result { get; private set; }

    public DeliveryWindow(AppUser user, long draftId, long guestId)
    {
        _loading = true;
        InitializeComponent();
        _user = user; _draftId = draftId; _guestId = guestId;
        SettingsButton.Visibility = user.Role == "Administrator" ? Visibility.Visible : Visibility.Collapsed;
        VillageCombo.ItemsSource = DeliveryRepository.Villages();
        _addresses = DeliveryRepository.GuestAddresses(guestId);
        AddressCombo.ItemsSource = _addresses;
        var saved = DeliveryRepository.GetDraftDelivery(draftId);
        if (saved?.Area == "Village") VillageRadio.IsChecked = true;
        else TownRadio.IsChecked = true;
        if (saved != null)
        {
            AddressBox.Text = saved.Address ?? "";
            if (saved.VillageId.HasValue)
                VillageCombo.SelectedItem = VillageCombo.Items.Cast<DeliveryVillage>().FirstOrDefault(v => v.Id == saved.VillageId.Value);
            var matchingAddress = _addresses.FirstOrDefault(a => a.Address == saved.Address
                && a.Area == saved.Area && a.VillageId == saved.VillageId);
            if (matchingAddress != null)
            {
                AddressCombo.SelectedItem = matchingAddress;
                _selectedAddressId = matchingAddress.Id;
            }
        }
        else if (_addresses.Count > 0)
        {
            AddressCombo.SelectedItem = _addresses[0];
            _selectedAddressId = _addresses[0].Id;
        }
        _loading = false;
        FilterAddresses();
        if (saved is null && AddressCombo.SelectedItem is not GuestDeliveryAddress)
        {
            _loading = true;
            AddressCombo.SelectedItem = (AddressCombo.Items.Cast<object>().FirstOrDefault() as GuestDeliveryAddress);
            _loading = false;
        }
        if (saved is null && AddressCombo.SelectedItem is GuestDeliveryAddress initialAddress)
        {
            _selectedAddressId = initialAddress.Id;
            AddressBox.Text = initialAddress.Address;
        }
        RefreshQuote();
        if (saved != null) FeeBox.Text = saved.Fee.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
    }

    private string Area => VillageRadio?.IsChecked == true ? "Village" : "Town";
    private void Area_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _selectedAddressId = null;
        AddressBox.Clear();
        FilterAddresses();
        RefreshQuote();
    }

    private void Village_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (Area == "Village")
        {
            _selectedAddressId = null;
            AddressBox.Clear();
        }
        FilterAddresses();
        RefreshQuote();
    }

    private void FilterAddresses()
    {
        if (AddressCombo is null) return;
        var area = Area;
        var villageId = (VillageCombo.SelectedItem as DeliveryVillage)?.Id;
        var filtered = _addresses.Where(a => a.Area == area
            && (area == "Town" ? a.VillageId is null : villageId.HasValue && a.VillageId == villageId.Value)).ToList();
        _loading = true;
        AddressCombo.ItemsSource = filtered;
        AddressCombo.SelectedItem = filtered.FirstOrDefault(a => a.Id == _selectedAddressId);
        _loading = false;
    }

    private void Address_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AddressCombo.SelectedItem is not GuestDeliveryAddress address) return;
        _loading = true;
        _selectedAddressId = address.Id;
        if (address.Area == "Village")
        {
            VillageRadio.IsChecked = true;
            VillageCombo.SelectedItem = VillageCombo.Items.Cast<DeliveryVillage>().FirstOrDefault(v => v.Id == address.VillageId);
        }
        else TownRadio.IsChecked = true;
        AddressBox.Text = address.Address;
        _loading = false;
        FilterAddresses();
        RefreshQuote();
    }

    private void RefreshQuote()
    {
        if (_loading || VillageCombo == null || VillageLabel == null || AreaText == null || FeeBox == null)
            return;

        var village = VillageCombo.SelectedItem as DeliveryVillage;
        VillageLabel.Visibility = VillageCombo.Visibility = VillageRadio?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AreaText.Text = Area == "Village" ? $"Доставка в деревню: {village?.Name ?? "не выбрана"}" : "Доставка по Багану";
        try
        {
            var fee = DeliveryRepository.Quote(Area, Area == "Village" ? village?.Id : null);
            FeeBox.Text = fee.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch
        {
            FeeBox.Text = "";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var village = VillageCombo.SelectedItem as DeliveryVillage;
            if (Area == "Village" && village == null) { ErrorText.Text = "Выберите деревню."; return; }
            if (!decimal.TryParse(FeeBox.Text, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.CurrentCulture, out var fee)
                && !decimal.TryParse(FeeBox.Text, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out fee))
            { ErrorText.Text = "Введите корректную стоимость доставки."; return; }
            DeliveryRepository.SaveDraftDelivery(_user, _draftId, _guestId, Area, Area == "Village" ? village!.Id : null,
                AddressBox.Text, fee, SaveAddressCheck.IsChecked == true, _selectedAddressId);
            Result = DeliveryRepository.GetDraftDelivery(_draftId);
            DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var settings = new DeliverySettingsWindow(_user) { Owner = this };
        if (settings.ShowDialog() == true)
        {
            _loading = true; VillageCombo.ItemsSource = DeliveryRepository.Villages();
            _loading = false; RefreshQuote();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
