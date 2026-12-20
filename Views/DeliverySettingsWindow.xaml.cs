using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class DeliverySettingsWindow : Window
{
    public DeliverySettingsWindow(AppUser user)
    {
        InitializeComponent();
        DeliveryControl.Initialize(user);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}