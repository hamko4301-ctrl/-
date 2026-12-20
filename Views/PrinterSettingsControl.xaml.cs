using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class PrinterSettingsControl : UserControl
{
    private AppUser? _user;
    public PrinterSettingsControl() => InitializeComponent();

    public void InitializeForUser(AppUser user)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        RoleAccess.Require(user, "Administrator");
        RefreshPrinters(); LoadSettings();
    }

    private void RefreshPrinters()
    {
        try
        {
            var printers = ReceiptPrintingRepository.GetInstalledPrinters();
            foreach (var box in new[] { KitchenPrinter, ClientPrinter })
            {
                var selected = box.SelectedItems.Cast<string>().ToArray(); box.ItemsSource = printers;
                foreach (var name in selected) if (printers.Contains(name)) box.SelectedItems.Add(name);
            }
            StatusText.Text = printers.Count == 0 ? "Windows не обнаружила принтеры." : $"Найдено принтеров: {printers.Count}";
        }
        catch (Exception ex) { StatusText.Text = "Не удалось получить список принтеров: " + ex.Message; }
    }

    private void LoadSettings()
    {
        try
        {
            foreach (var s in ReceiptPrintingRepository.GetSettings())
            {
                if (s.ReceiptType == "Kitchen") Set(KitchenPrinter, KitchenWidth, KitchenCopies, KitchenFont, KitchenAlign, KitchenEnabled, KitchenLogo, s with { PaperWidthMm = 80, FontSize = s.FontSize >= 15 ? 16 : s.FontSize >= 13 ? 14 : 12, TextAlignment = "Left", LogoPath = null });
                else Set(ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo, s);
            }
            var layout = ReceiptPrintingRepository.GetKitchenLayout();
            SelectText(KitchenDishFont, layout.DishNameFontSize);
            SelectText(KitchenQuantityFont, layout.QuantityFontSize);
            SelectText(KitchenDetailsFont, layout.DetailsFontSize);
            SelectText(KitchenCardSpacing, layout.CardSpacing);
            KitchenFrameEnabled.IsChecked = layout.FrameEnabled;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }
    private static void Set(ListBox printer, ComboBox width, ComboBox copies, ComboBox font, ComboBox align, CheckBox enabled, TextBox logo, ReceiptPrinterSetting s)
    {
        foreach (var name in s.PrinterName.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (printer.Items.Contains(name)) printer.SelectedItems.Add(name);
        width.SelectedValue = s.PaperWidthMm.ToString();
        width.SelectedItem = width.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string?)x.Tag == s.PaperWidthMm.ToString());
        copies.SelectedItem = copies.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string?)x.Content == s.Copies.ToString());
        font.SelectedItem = font.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string?)x.Content == s.FontSize.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        align.SelectedItem = align.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string?)x.Tag == s.TextAlignment);
        enabled.IsChecked = s.IsEnabled; logo.Text = s.LogoPath ?? "";
    }
    private static void SelectText(ComboBox box, double value)
    {
        var text = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(x => string.Equals(x.Content?.ToString(), text, StringComparison.Ordinal));
        if (box.SelectedItem is null) box.SelectedIndex = 0;
    }
    private static ReceiptPrinterSetting Read(string type, ListBox printer, ComboBox width, ComboBox copies, ComboBox font, ComboBox align, CheckBox enabled, TextBox logo)
    {
        int w = int.Parse((string)((ComboBoxItem)width.SelectedItem!).Tag);
        int c = int.Parse((string)((ComboBoxItem)copies.SelectedItem!).Content);
        double f = double.Parse((string)((ComboBoxItem)font.SelectedItem!).Content, System.Globalization.CultureInfo.InvariantCulture);
        string a = (string)((ComboBoxItem)align.SelectedItem!).Tag;
        return new(type, string.Join(Environment.NewLine, printer.SelectedItems.Cast<string>()), w, c, enabled.IsChecked == true, f, a, string.IsNullOrWhiteSpace(logo.Text) ? null : logo.Text.Trim());
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var user = _user ?? throw new InvalidOperationException("Пользователь не инициализирован.");
            ReceiptPrintingRepository.SaveKitchenLayout(user, new KitchenReceiptLayout(
                double.Parse((KitchenDishFont.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "21", System.Globalization.CultureInfo.InvariantCulture),
                double.Parse((KitchenQuantityFont.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "28", System.Globalization.CultureInfo.InvariantCulture),
                double.Parse((KitchenDetailsFont.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "10", System.Globalization.CultureInfo.InvariantCulture),
                KitchenFrameEnabled.IsChecked == true,
                double.Parse((KitchenCardSpacing.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "5", System.Globalization.CultureInfo.InvariantCulture)));
            ReceiptPrintingRepository.SaveSettings(user, Read("Kitchen", KitchenPrinter, KitchenWidth, KitchenCopies, KitchenFont, KitchenAlign, KitchenEnabled, KitchenLogo));
            ReceiptPrintingRepository.SaveSettings(user, Read("Client", ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo));
            StatusText.Text = "Настройки сохранены.";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Настройки печати", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void RefreshPrinters_Click(object sender, RoutedEventArgs e) => RefreshPrinters();
    private void KitchenLogoBrowse_Click(object sender, RoutedEventArgs e) => BrowseLogo(KitchenLogo);
    private void ClientLogoBrowse_Click(object sender, RoutedEventArgs e) => BrowseLogo(ClientLogo);
    private static void BrowseLogo(TextBox target)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Выберите логотип чека", Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp|Все файлы|*.*" };
        if (dialog.ShowDialog() == true) target.Text = dialog.FileName;
    }
    private void KitchenTest_Click(object sender, RoutedEventArgs e) => ShowTest("Kitchen");
    private void ClientTest_Click(object sender, RoutedEventArgs e) => ShowTest("Client");
    private void ShowTest(string type)
    {
        try { var result = ReceiptPrintingRepository.PrintTest(_user ?? throw new InvalidOperationException("Пользователь не инициализирован."), type); StatusText.Text = result.Message; MessageBox.Show(result.Message, "Тестовая печать", MessageBoxButton.OK, result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Тестовая печать", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
