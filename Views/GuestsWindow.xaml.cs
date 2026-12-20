using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;
namespace FeniksBagan.Views;
public partial class GuestsWindow : Window
{
    private readonly AppUser _user;
    private Guest? SelectedGuest => GuestsGrid.SelectedItem as Guest;
    public GuestsWindow(AppUser user){InitializeComponent();_user=user;RoleAccess.Require(user,"Administrator");RefreshGuests();}
    private void RefreshGuests(){GuestsGrid.ItemsSource=GuestRepository.Search(SearchBox.Text);}
    private void Search_Changed(object s,TextChangedEventArgs e){if(IsLoaded)RefreshGuests();}
    private void Refresh_Click(object s,RoutedEventArgs e)=>RefreshGuests();
    private void Guest_Selected(object s,SelectionChangedEventArgs e)
    {
        if(SelectedGuest is not { } g)return;NameBox.Text=g.FullName;PhoneBox.Text=g.Phone;BirthBox.Text=DateTime.TryParseExact(g.BirthDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d.ToString("dd.MM.yyyy"):g.BirthDate;PreferencesBox.Text=g.Preferences??"";
        var st=GuestManagementRepository.Stats(g.Id);StatsText.Text=$"Заказов: {st.OrdersCount} · Оплачено: {st.TotalSpent:0.00} · Средний чек: {st.AverageCheck:0.00}";AddressesList.ItemsSource=GuestManagementRepository.Addresses(g.Id);OrdersGrid.ItemsSource=GuestManagementRepository.Orders(g.Id);
    }
    private void SaveGuest_Click(object s,RoutedEventArgs e)
    {
        if(SelectedGuest is not { } g){MessageBox.Show("Выберите гостя.");return;}
        if(string.IsNullOrWhiteSpace(NameBox.Text)||string.IsNullOrWhiteSpace(PhoneBox.Text)||!DateTime.TryParseExact(BirthBox.Text,"dd.MM.yyyy",CultureInfo.GetCultureInfo("ru-RU"),DateTimeStyles.None,out var birth)){MessageBox.Show("Проверьте ФИО, телефон и дату рождения (дд.мм.гггг).");return;}
        try{GuestManagementRepository.Update(g.Id,NameBox.Text,PhoneBox.Text,birth,PreferencesBox.Text);RefreshGuests();SelectById(g.Id);MessageBox.Show("Карточка сохранена.");}catch(Exception ex){MessageBox.Show("Не удалось сохранить: "+ex.Message);}
    }
    private void SelectById(long id){foreach(var item in GuestsGrid.Items)if(item is Guest g&&g.Id==id){GuestsGrid.SelectedItem=item;GuestsGrid.ScrollIntoView(item);break;}}
    private void AddAddress_Click(object s,RoutedEventArgs e){if(SelectedGuest is not { } g||string.IsNullOrWhiteSpace(AddressBox.Text))return;GuestManagementRepository.AddAddress(g.Id,AddressBox.Text);AddressBox.Clear();AddressesList.ItemsSource=GuestManagementRepository.Addresses(g.Id);}
    private void DeleteAddress_Click(object s,RoutedEventArgs e){if(AddressesList.SelectedItem is not GuestAddress a||SelectedGuest is not { } g)return;GuestManagementRepository.DeleteAddress(a.Id);AddressesList.ItemsSource=GuestManagementRepository.Addresses(g.Id);}
    private void Merge_Click(object s,RoutedEventArgs e)
    {
        var selected=GuestsGrid.SelectedItems.Cast<Guest>().ToList();if(selected.Count!=2){MessageBox.Show("Выберите ровно две карточки: первую оставить, вторую объединить в неё.");return;}
        if(MessageBox.Show($"Перенести заказы и адреса гостя «{selected[1].FullName}» в карточку «{selected[0].FullName}» и удалить дубликат?","Объединение гостей",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        try{GuestManagementRepository.Merge(selected[0].Id,selected[1].Id);RefreshGuests();MessageBox.Show("Карточки объединены.");}catch(Exception ex){MessageBox.Show("Ошибка объединения: "+ex.Message);}
    }
    private void Close_Click(object s,RoutedEventArgs e)=>Close();
}
