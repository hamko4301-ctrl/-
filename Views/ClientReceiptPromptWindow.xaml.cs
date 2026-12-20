using System.Windows;

namespace FeniksBagan.Views;

public partial class ClientReceiptPromptWindow : Window
{
    public ClientReceiptPromptWindow()
    {
        InitializeComponent();
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
