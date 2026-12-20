using System.Windows;
using Microsoft.Data.Sqlite;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class GuestEditorWindow : Window
{
    private readonly Guest? _guest;
    public long? SavedGuestId { get; private set; }

    public GuestEditorWindow(Guest? guest)
    {
        InitializeComponent();
        _guest = guest;
        if (guest is null) return;
        HeaderText.Text = "РЕДАКТИРОВАНИЕ КАРТЫ";
        var parts = guest.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        SurnameBox.Text = parts.ElementAtOrDefault(0) ?? "";
        FirstNameBox.Text = parts.ElementAtOrDefault(1) ?? "";
        PatronymicBox.Text = parts.Length > 2 ? string.Join(" ", parts.Skip(2)) : "";
        PhoneBox.Text = guest.Phone;
        if (DateTime.TryParseExact(guest.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var birth)) BirthDatePicker.SelectedDate = birth;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var name = string.Join(" ", new[] { SurnameBox.Text.Trim(), FirstNameBox.Text.Trim(), PatronymicBox.Text.Trim() }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        var phone = PhoneBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(SurnameBox.Text) || string.IsNullOrWhiteSpace(FirstNameBox.Text)
            || string.IsNullOrWhiteSpace(phone) || BirthDatePicker.SelectedDate is null)
        { ErrorText.Text = "Заполните фамилию, имя, номер телефона и дату рождения."; return; }
        try
        {
            if (_guest is null)
                SavedGuestId = GuestRepository.Create(name, phone, BirthDatePicker.SelectedDate.Value, null);
            else
            {
                GuestManagementRepository.Update(_guest.Id, name, phone, BirthDatePicker.SelectedDate.Value, _guest.Preferences);
                SavedGuestId = _guest.Id;
            }
            DialogResult = true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        { ErrorText.Text = "Гость с таким номером телефона уже существует."; }
        catch (Exception ex) { ErrorText.Text = "Не удалось сохранить карточку: " + ex.Message; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}