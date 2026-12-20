using System.Windows;
using Microsoft.Data.Sqlite;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class GuestCreateWindow : Window
{
    public long? CreatedGuestId { get; private set; }
    public GuestCreateWindow() => InitializeComponent();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim(), phone = PhoneBox.Text.Trim();
        if (name.Length == 0 || phone.Length == 0 || BirthDatePicker.SelectedDate == null)
        { ErrorText.Text = "Заполните ФИО, телефон и дату рождения."; return; }
        try
        {
            CreatedGuestId = GuestRepository.Create(name, phone, BirthDatePicker.SelectedDate.Value, PreferencesBox.Text);
            DialogResult = true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            ErrorText.Text = "Этот телефон уже зарегистрирован. Найдите гостя по номеру телефона.";
        }
        catch (Exception ex) { ErrorText.Text = "Не удалось сохранить гостя: " + ex.Message; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
