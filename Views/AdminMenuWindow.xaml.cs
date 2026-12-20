using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class AdminMenuWindow : Window
{
    public AdminMenuWindow(AppUser user)
    {
        InitializeComponent();
        RoleAccess.Require(user, "Administrator");
        AdminMenu.Initialize(user);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
