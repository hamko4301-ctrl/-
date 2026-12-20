using System.Windows;
using FeniksBagan.Data;
namespace FeniksBagan.Views;
public partial class FirstRunWindow : Window
{
    public FirstRunWindow() => InitializeComponent();
    private void Create_Click(object sender, RoutedEventArgs e)
    {
        string name=DisplayNameBox.Text.Trim(), login=LoginBox.Text.Trim(), pass=PasswordBox.Password;
        if (name.Length==0 || login.Length<3) { StatusText.Text="Укажите имя и логин длиной не менее 3 символов."; return; }
        if (pass.Length<10) { StatusText.Text="Пароль должен содержать не менее 10 символов."; return; }
        if (pass!=ConfirmPasswordBox.Password) { StatusText.Text="Пароли не совпадают."; return; }
        if (UserRepository.HasAdministrator()) { StatusText.Text="Администратор уже создан. Перезапустите программу."; return; }
        try {
            UserRepository.CreateAdministrator(name,login,pass);
            MessageBox.Show("Администратор создан. Теперь войдите в систему.","Феникс-Баган");
            var w=new LoginWindow(); Application.Current.MainWindow=w; w.Show(); Close();
        } catch(Exception ex) { StatusText.Text="Ошибка создания: "+ex.Message; }
    }
}