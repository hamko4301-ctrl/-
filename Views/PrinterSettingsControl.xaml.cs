using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class PrinterSettingsControl : UserControl
{
    private AppUser? _user;
    public PrinterSettingsControl() => InitializeComponent();

    private void PrinterSettingsControl_Loaded(object sender, RoutedEventArgs e)
    {
        // Defer document creation until WPF has measured the selected tab and
        // FlowDocumentScrollViewer. This prevents a blank preview on first open.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            RefreshKitchenPreview();
            RefreshClientPreview();
        }));
    }

    public void ShowReceiptSection(string section)
    {
        SettingsTabs.SelectedIndex = section switch
        {
            "KitchenReceipt" => 0,
            "ClientReceipt" => 1,
            _ => SettingsTabs.SelectedIndex
        };
    }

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
                foreach (var name in selected)
                {
                    var actualName = printers.FirstOrDefault(candidate =>
                        string.Equals(candidate.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (actualName is not null && !box.SelectedItems.Cast<string>().Contains(actualName, StringComparer.OrdinalIgnoreCase))
                        box.SelectedItems.Add(actualName);
                }
                if (box.SelectedItems.Count == 0)
                {
                    var preferred = printers.FirstOrDefault(name =>
                        name.Contains("SAM4S GIANT-100", StringComparison.OrdinalIgnoreCase));
                    if (preferred is not null) box.SelectedItems.Add(preferred);
                }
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
                else Set(ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo, s with { PaperWidthMm = 80 });
            }
            var layout = ReceiptPrintingRepository.GetKitchenLayout();
            SelectText(KitchenDishFont, layout.DishNameFontSize);
            SelectText(KitchenQuantityFont, layout.QuantityFontSize);
            SelectText(KitchenDetailsFont, layout.DetailsFontSize);
            SelectText(KitchenCardSpacing, layout.CardSpacing);
            KitchenFrameEnabled.IsChecked = layout.FrameEnabled;
            LoadClientLayout(ReceiptPrintingRepository.GetClientLayout());
            RefreshClientPreview();
            RefreshKitchenPreview();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }
    private static void Set(ListBox printer, ComboBox width, ComboBox copies, ComboBox font, ComboBox align, CheckBox enabled, TextBox logo, ReceiptPrinterSetting s)
    {
        foreach (var name in s.PrinterName.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var actualName = printer.Items.Cast<string>().FirstOrDefault(candidate =>
                string.Equals(candidate.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (actualName is not null && !printer.SelectedItems.Cast<string>().Contains(actualName, StringComparer.OrdinalIgnoreCase))
                printer.SelectedItems.Add(actualName);
        }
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
            ReceiptPrintingRepository.SaveKitchenLayout(user, ReadKitchenLayout());
            ReceiptPrintingRepository.SaveSettings(user, Read("Kitchen", KitchenPrinter, KitchenWidth, KitchenCopies, KitchenFont, KitchenAlign, KitchenEnabled, KitchenLogo));
            ReceiptPrintingRepository.SaveSettings(user, Read("Client", ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo));
            ReceiptPrintingRepository.SaveClientLayout(user, ReadClientLayout());
            RefreshClientPreview();
            RefreshKitchenPreview();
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
    private ClientReceiptLayout ReadClientLayout()
    {
        string order = string.Join(",", ClientElementsList.Items.Cast<ListBoxItem>().Select(x => x.Tag?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)));
        return new ClientReceiptLayout(
            ClientVenueNameBox.Text, ClientVenueAddressBox.Text, ClientQrPathBox.Text, ClientThankYouBox.Text, order,
            ReadSelectedDouble(ClientTitleFontBox, 14), ReadSelectedDouble(ClientItemFontBox, 10),
            ReadSelectedDouble(ClientLineSpacingBox, 2), ReadSelectedDouble(ClientPagePaddingBox, 7),
            ClientShowLogo.IsChecked == true, ClientShowVenueName.IsChecked == true, ClientShowTitle.IsChecked == true,
            ClientShowGuest.IsChecked == true, ClientShowPickup.IsChecked == true, ClientShowItems.IsChecked == true,
            ClientShowTotal.IsChecked == true, ClientShowPrepayment.IsChecked == true, ClientShowBalance.IsChecked == true,
            ClientShowQr.IsChecked == true, ClientShowAddress.IsChecked == true, ClientShowThanks.IsChecked == true);
    }

    private static string NormalizeClientElementOrder(string order)
    {
        var items = order.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (items.Contains("Finance", StringComparer.Ordinal)) return string.Join(",", items.Distinct(StringComparer.Ordinal));
        var financeParts = new[] { "Total", "Prepayment", "Balance" };
        var firstFinanceIndex = items.FindIndex(x => financeParts.Contains(x, StringComparer.Ordinal));
        if (firstFinanceIndex < 0) return order;
        items.RemoveAll(x => financeParts.Contains(x, StringComparer.Ordinal));
        items.Insert(Math.Min(firstFinanceIndex, items.Count), "Finance");
        return string.Join(",", items);
    }

    private void LoadClientLayout(ClientReceiptLayout layout)
    {
        layout = layout with { ElementOrder = NormalizeClientElementOrder(layout.ElementOrder) };
        ClientVenueNameBox.Text = layout.VenueName; ClientVenueAddressBox.Text = layout.VenueAddress;
        ClientQrPathBox.Text = layout.QrPath; ClientThankYouBox.Text = layout.ThankYou;
        SelectText(ClientTitleFontBox, layout.TitleFontSize);
        SelectText(ClientItemFontBox, layout.ItemFontSize);
        SelectText(ClientLineSpacingBox, layout.LineSpacing);
        SelectText(ClientPagePaddingBox, layout.PagePadding);
        ClientShowLogo.IsChecked = layout.ShowLogo; ClientShowVenueName.IsChecked = layout.ShowVenueName;
        ClientShowTitle.IsChecked = layout.ShowTitle; ClientShowGuest.IsChecked = layout.ShowGuest;
        ClientShowPickup.IsChecked = layout.ShowPickup; ClientShowItems.IsChecked = layout.ShowItems;
        ClientShowTotal.IsChecked = layout.ShowTotal; ClientShowPrepayment.IsChecked = layout.ShowPrepayment;
        ClientShowBalance.IsChecked = layout.ShowBalance; ClientShowQr.IsChecked = layout.ShowQr;
        ClientShowAddress.IsChecked = layout.ShowAddress; ClientShowThanks.IsChecked = layout.ShowThanks;
        var items = ClientElementsList.Items.Cast<ListBoxItem>().ToDictionary(x => x.Tag?.ToString() ?? "", x => x);
        var ordered = layout.ElementOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(items.ContainsKey).Select(key => items[key]).ToList();
        if (ordered.Count == items.Count) { ClientElementsList.Items.Clear(); foreach (var item in ordered) ClientElementsList.Items.Add(item); }
    }

    private static double ReadSelectedDouble(ComboBox box, double fallback)
    {
        return double.TryParse((box.SelectedItem as ComboBoxItem)?.Content?.ToString(),
            System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    private KitchenReceiptLayout ReadKitchenLayout() => new(
        ReadSelectedDouble(KitchenDishFont, 21),
        ReadSelectedDouble(KitchenQuantityFont, 28),
        ReadSelectedDouble(KitchenDetailsFont, 10),
        KitchenFrameEnabled.IsChecked == true,
        ReadSelectedDouble(KitchenCardSpacing, 5));

    private void RefreshKitchenPreview()
    {
        try
        {
            if (KitchenPreview is null || KitchenWidth.SelectedItem is null || KitchenCopies.SelectedItem is null ||
                KitchenFont.SelectedItem is null || KitchenAlign.SelectedItem is null) return;
            var setting = Read("Kitchen", KitchenPrinter, KitchenWidth, KitchenCopies, KitchenFont, KitchenAlign, KitchenEnabled, KitchenLogo);
            KitchenPreview.Document = ReceiptPrintingRepository.BuildKitchenPreview(setting, ReadKitchenLayout());
        }
        catch (Exception ex) { StatusText.Text = "Предпросмотр кухонного чека: " + ex.Message; }
    }

    private void KitchenPreview_Changed(object sender, RoutedEventArgs e) => RefreshKitchenPreview();
    private void KitchenPreview_Changed(object sender, SelectionChangedEventArgs e) => RefreshKitchenPreview();

    private void RefreshClientPreview()
    {
        try
        {
            if (ClientPreview is null || ClientElementsList is null || ClientWidth.SelectedItem is null || ClientCopies.SelectedItem is null
                || ClientFont.SelectedItem is null || ClientAlign.SelectedItem is null) return;
            var setting = Read("Client", ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo);
            ClientPreview.Document = ReceiptPrintingRepository.BuildClientPreview(setting, ReadClientLayout());
        }
        catch (Exception ex) { StatusText.Text = "Предпросмотр гостевого чека: " + ex.Message; }
    }

    private void ClientPreview_Changed(object sender, RoutedEventArgs e) => RefreshClientPreview();
    private void ClientPreview_Changed(object sender, SelectionChangedEventArgs e) => RefreshClientPreview();
    private void ClientPreview_Changed(object sender, TextChangedEventArgs e) => RefreshClientPreview();

    private void ClientElementUp_Click(object sender, RoutedEventArgs e) => MoveClientElement(-1);
    private void ClientElementDown_Click(object sender, RoutedEventArgs e) => MoveClientElement(1);
    private void MoveClientElement(int offset)
    {
        var index = ClientElementsList.SelectedIndex;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= ClientElementsList.Items.Count) return;
        var item = ClientElementsList.Items[index];
        ClientElementsList.Items.RemoveAt(index); ClientElementsList.Items.Insert(target, item);
        ClientElementsList.SelectedIndex = target;
        RefreshClientPreview();
    }

    private void ClientQrReset_Click(object sender, RoutedEventArgs e)
    {
        ClientQrPathBox.Text = ReceiptPrintingRepository.DefaultClientQrUrl;
    }

    private void KitchenTest_Click(object sender, RoutedEventArgs e) => ShowTest("Kitchen");
    private void ClientTest_Click(object sender, RoutedEventArgs e) => ShowTest("Client");
    private void ShowTest(string type)
    {
        try
        {
            var user = _user ?? throw new InvalidOperationException("Пользователь не инициализирован.");
            // Test the current selection from the screen, even before Save is pressed.
            // "Автоматическая печать" controls automatic jobs, not an explicit test print.
            var setting = type == "Client"
                ? Read("Client", ClientPrinter, ClientWidth, ClientCopies, ClientFont, ClientAlign, ClientEnabled, ClientLogo)
                : Read("Kitchen", KitchenPrinter, KitchenWidth, KitchenCopies, KitchenFont, KitchenAlign, KitchenEnabled, KitchenLogo);
            var result = type == "Client"
                ? ReceiptPrintingRepository.PrintTest(user, type, setting, ReadClientLayout())
                : ReceiptPrintingRepository.PrintTest(user, type, setting, null, ReadKitchenLayout());
            StatusText.Text = result.Message;
            MessageBox.Show(result.Message, "Тестовая печать", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Тестовая печать", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
