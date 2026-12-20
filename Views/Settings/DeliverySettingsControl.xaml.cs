using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views.Settings;

public sealed class DeliverySettingsStatusEventArgs : EventArgs
{
    public DeliverySettingsStatusEventArgs(string message, bool isSuccess)
    {
        Message = message;
        IsSuccess = isSuccess;
    }

    public string Message { get; }
    public bool IsSuccess { get; }
}

public partial class DeliverySettingsControl : UserControl
{
    private AppUser? _user;
    private DeliveryVillage? _selected;

    public DeliverySettingsControl()
    {
        InitializeComponent();
    }

    public event EventHandler<DeliverySettingsStatusEventArgs>? StatusChanged;

    public void Initialize(AppUser user)
    {
        RoleAccess.Require(user, "Administrator");
        _user = user;
        TownTariffBox.Text = DeliveryRepository.TownTariff().ToString("0.00", CultureInfo.CurrentCulture);
        ReloadVillages();
    }

    private void ReloadVillages()
    {
        var villages = DeliveryRepository.Villages(includeInactive: true);
        VillagesList.ItemsSource = villages;
        if (_selected != null)
            VillagesList.SelectedItem = villages.FirstOrDefault(v => v.Id == _selected.Id);
    }

    private static bool TryMoney(string text, out decimal amount) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out amount)
        || decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);

    private void SaveTown_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureInitialized();
            if (!TryMoney(TownTariffBox.Text, out var tariff)) throw new FormatException("Введите корректный тариф.");
            DeliveryRepository.SetTownTariff(_user!, tariff);
            TownTariffBox.Text = tariff.ToString("0.00", CultureInfo.CurrentCulture);
            SetStatus("Тариф по Багану сохранён.", true);
        }
        catch (Exception ex) { SetStatus(ex.Message, false); }
    }

    private void Village_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VillagesList.SelectedItem is not DeliveryVillage village) return;
        _selected = village;
        VillageNameBox.Text = village.Name;
        VillageTariffBox.Text = village.Tariff.ToString("0.00", CultureInfo.CurrentCulture);
        ErrorText.Text = village.IsActive ? "" : "Деревня архивирована. Сохранение повторно активирует её.";
    }

    private void SaveVillage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureInitialized();
            if (!TryMoney(VillageTariffBox.Text, out var tariff)) throw new FormatException("Введите корректный тариф деревни.");
            DeliveryRepository.SaveVillage(_user!, _selected?.Id, VillageNameBox.Text, tariff);
            _selected = null;
            ReloadVillages();
            NewVillageFields();
            SetStatus("Деревня и тариф сохранены.", true);
        }
        catch (Exception ex) { SetStatus(ex.Message, false); }
    }

    private void DeactivateVillage_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) { SetStatus("Выберите деревню.", false); return; }
        if (MessageBox.Show($"Архивировать деревню «{_selected.Name}»? Существующие адреса и заказы сохранятся.",
            "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            EnsureInitialized();
            DeliveryRepository.DeactivateVillage(_user!, _selected.Id);
            _selected = null;
            ReloadVillages();
            NewVillageFields();
            SetStatus("Деревня архивирована.", true);
        }
        catch (Exception ex) { SetStatus(ex.Message, false); }
    }

    private void NewVillage_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        NewVillageFields();
        ErrorText.Text = "Готово к добавлению новой деревни.";
    }

    private void NewVillageFields()
    {
        VillageNameBox.Clear();
        VillageTariffBox.Text = "0,00";
        VillagesList.SelectedItem = null;
    }

    private void EnsureInitialized()
    {
        if (_user is null) throw new InvalidOperationException("Раздел доставки не инициализирован.");
        RoleAccess.Require(_user, "Administrator");
    }

    private void SetStatus(string message, bool isSuccess)
    {
        ErrorText.Text = message;
        StatusChanged?.Invoke(this, new DeliverySettingsStatusEventArgs(message, isSuccess));
    }
}
