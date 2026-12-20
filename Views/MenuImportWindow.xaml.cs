using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class MenuImportWindow : Window
{
    public MenuImportWindow(AppUser user)
    {
        InitializeComponent();
        RoleAccess.Require(user, "Administrator");
        MenuImport.Initialize(user);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
