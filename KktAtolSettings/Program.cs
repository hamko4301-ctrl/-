using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;

namespace KktAtolSettings;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            // The password window is shown before Application.Run. Keep the application
            // alive when that first (modal) window closes, otherwise WPF can shut down
            // its dispatcher before the settings window is created.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var gate = new AdminGateWindow();
            if (gate.ShowDialog() != true)
            {
                app.Shutdown();
                return;
            }

            var mainWindow = new MainWindow();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.Run(mainWindow);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Не удалось запустить утилиту настройки АТОЛ после проверки пароля.\n\n" + ex,
                "KKT ATOL SETTINGS — ошибка запуска",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}


internal sealed class AdminGateWindow : Window
{
    private readonly PasswordBox _password = new() { Height = 40, FontSize = 17, Margin = new Thickness(0, 10, 0, 12), Background = new SolidColorBrush(Color.FromRgb(23, 16, 20)), Foreground = Brushes.White };
    private readonly TextBlock _message = new() { Text = "Для изменения настроек ККТ требуется пароль администратора FeniksBagan.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
    private int _attempts;

    public AdminGateWindow()
    {
        Title = "Проверка администратора";
        Width = 480; Height = 260; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize; Background = new SolidColorBrush(Color.FromRgb(11, 8, 10));
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "KKT ATOL SETTINGS", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(255, 89, 104)) });
        panel.Children.Add(_message); panel.Children.Add(_password);
        var button = new Button { Content = "ПРОДОЛЖИТЬ", Height = 42, Background = new SolidColorBrush(Color.FromRgb(74, 23, 35)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(255, 89, 104)) };
        button.Click += (_, _) => Verify(); panel.Children.Add(button);
        Content = panel; Loaded += (_, _) => _password.Focus();
    }

    private void Verify()
    {
        try
        {
            if (VerifyAdministrator(_password.Password))
            { DialogResult = true; Close(); return; }
            _attempts++; _password.Clear();
            _message.Text = "Пароль неверный. Осталось попыток: " + Math.Max(0, 5 - _attempts) + ".";
            if (_attempts >= 5) { DialogResult = false; Close(); }
        }
        catch (Exception ex) { _message.Text = "Проверка администратора невозможна: " + ex.Message; }
    }

    private static bool VerifyAdministrator(string password)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "feniksbagan.db");
        if (!File.Exists(path) || string.IsNullOrEmpty(password)) return false;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT CredentialSalt,CredentialHash FROM Users WHERE Role='Administrator' AND IsActive=1";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            try
            {
                var salt = Convert.FromBase64String(reader.GetString(0));
                var expected = Convert.FromBase64String(reader.GetString(1));
                var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, expected.Length);
                if (CryptographicOperations.FixedTimeEquals(actual, expected)) return true;
            }
            catch (FormatException) { }
        }
        return false;
    }
}

internal sealed class MainWindow : Window
{
    private static readonly string DbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "feniksbagan.db");
    private readonly TextBox _deviceId = ReadOnlyField();
    private readonly TextBox _model = ReadOnlyField();
    private readonly TextBox _cashier = Field("");
    private readonly TextBox _inn = Field("");
    private readonly ComboBox _tax = Choice(("Патент (ПСН)", "patent"), ("Общая система (ОСН)", "osn"), ("УСН — доходы", "usn_income"), ("УСН — доходы минус расходы", "usn_income_outcome"), ("ЕСХН", "esn"), ("НПД", "npd"), ("АвтоУСН", "auto_usn"));
    private readonly ComboBox _vat = Choice(("Не выбрано", ""), ("Без НДС", "none"), ("НДС 0%", "vat0"), ("НДС 5%", "vat5"), ("НДС 7%", "vat7"), ("НДС 10%", "vat10"), ("НДС 20%", "vat20"), ("НДС 22%", "vat22"));
    private readonly ComboBox _subject = Choice(("Не выбрано", ""), ("Товар", "commodity"), ("Продукция", "product"), ("Услуга", "service"), ("Работа", "job"));
    private readonly TextBox _address = Field("");
    private readonly TextBox _place = Field("");
    private readonly TextBox _email = Field("");
    private readonly TextBox _phone = Field("");
    private readonly TextBlock _status = new() { Text = "Готов к проверке Native API.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#FFE1A6"), Margin = new Thickness(0, 10, 0, 10) };
    private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 170, Background = Brush("#090708"), Foreground = Brush("#D8CDD0"), BorderBrush = Brush("#493039"), FontFamily = new FontFamily("Consolas") };
    private readonly Button _nativeProbe = ActionButton("ПРОВЕРИТЬ USB / NATIVE API");
    private readonly Button _save = ActionButton("СОХРАНИТЬ НАСТРОЙКИ NATIVE API");
    private bool _nativeConnectionVerified;
    private readonly CheckBox _enableFiscal = new()
    {
        Content = new TextBlock
        {
            Text = "Разрешить реальную фискализацию через Native API (только после полной аппаратной проверки ККТ и налоговых реквизитов)",
            TextWrapping = TextWrapping.Wrap
        },
        IsChecked = false, Foreground = Brush("#FFFFD18B"), FontSize = 14,
        Margin = new Thickness(4, 8, 4, 8)
    };

    public MainWindow()
    {
        Title = "KKT ATOL SETTINGS — PHOENIX";
        Width = 1180; Height = 700; MinWidth = 980; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush("#0B080A"); Foreground = Brushes.White;
        Content = BuildUi();
        Loaded += (_, _) => LoadSharedSettings();
        _nativeProbe.Click += (_, _) => ProbeNativeApi();
        _save.Click += (_, _) => SaveSharedSettings();
    }

    private UIElement BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        header.Children.Add(new TextBlock { Text = "KKT ATOL SETTINGS  ·  By Hamko", FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Brush("#FF5968") });
        header.Children.Add(new TextBlock { Text = "Автоматический поиск · диагностика · единая конфигурация FeniksBagan", Foreground = Brush("#B9AEB0"), FontSize = 14 });
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(_nativeProbe); footer.Children.Add(_save);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();
        stack.Children.Add(Panel("ПРЯМОЕ ПОДКЛЮЧЕНИЕ АТОЛ · NATIVE API / USB",
            new TextBlock
            {
                Text = "Работа без WebRequests, HTTP, локального веб-сервера и Basic Auth. Кнопка проверки определяет комплект библиотек, разрядность и выполняет только чтение состояния ККТ через USB. Проверка не открывает/закрывает смену и не создаёт фискальные документы.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("#D8CDD0")
            }));
        stack.Children.Add(Panel("УСТРОЙСТВО", MakeGrid(
            ("Модель ККТ", _model), ("Идентификатор USB-устройства", _deviceId))));
        stack.Children.Add(Panel("ДАННЫЕ КАССИРА И НАЛОГОВЫЕ НАСТРОЙКИ", MakeGrid(
            ("Имя кассира", _cashier), ("ИНН кассира (если требуется)", _inn),
            ("Система налогообложения (сверить с регистрацией ККТ)", _tax), ("НДС (сверить с регистрацией ККТ)", _vat),
            ("Предмет расчёта (по фактической деятельности)", _subject))));
        stack.Children.Add(Panel("РЕКВИЗИТЫ МЕСТА РАСЧЁТА", MakeGrid(
            ("Адрес места расчёта", _address), ("Место расчёта / торговый объект", _place),
            ("E-mail для электронных чеков", _email), ("Телефон для электронных чеков", _phone))));
        stack.Children.Add(Panel("РЕЖИМ ФИСКАЛИЗАЦИИ", _enableFiscal));
        stack.Children.Add(Panel("АВТОМАТИЧЕСКИ СЧИТАННЫЕ ДАННЫЕ ККТ / ФН / ОФД", MakeGrid(
            ("Заводской номер ККТ", _kktSerial), ("Версия ФФД ККТ / ФН", _ffdVersion),
            ("Серийный номер ФН", _fnSerial), ("Срок действия ФН", _fnExpiry),
            ("Состояние фискальной смены", _shiftState), ("Состояние обмена с ОФД", _ofdState),
            ("Предупреждения ФН", _fnWarnings))));
        stack.Children.Add(new TextBlock { Text = "ДИАГНОСТИКА", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brush("#FF8994"), Margin = new Thickness(4, 12, 4, 6) });
        stack.Children.Add(_status); stack.Children.Add(_details);
        stack.Children.Add(new TextBlock { Text = "Фискализация по умолчанию выключена. Перед включением требуется полная проверка АТОЛ 77Ф, ФН, ФФД, налоговых реквизитов и всех видов чеков. Старые параметры WebRequests будут отключены при сохранении.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#D8CDD0"), Margin = new Thickness(4, 12, 4, 16) });
        body.Content = stack; root.Children.Add(body);
        return root;
    }

    private static UIElement MakeGrid(params (string Label, Control Control)[] fields)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < fields.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = fields[i].Label, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("#D8CDD0"), Margin = new Thickness(4, 5, 14, 5), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, i); Grid.SetColumn(label, 0); grid.Children.Add(label);
            fields[i].Control.Margin = new Thickness(0, 4, 0, 6);
            Grid.SetRow(fields[i].Control, i); Grid.SetColumn(fields[i].Control, 1); grid.Children.Add(fields[i].Control);
        }
        return grid;
    }

    private static Border Panel(string title, UIElement content)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brush("#FF8994"), Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(content);
        return new Border { Background = Brush("#171014"), BorderBrush = Brush("#55303A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = stack };
    }

    private static TextBox Field(string value) => new() { Text = value, Height = 38, FontSize = 16, Padding = new Thickness(8, 5, 8, 5), Background = Brush("#171014"), Foreground = Brushes.White, BorderBrush = Brush("#75404A") };
    private static TextBox ReadOnlyField() => new() { IsReadOnly = true, Height = 38, FontSize = 15, Padding = new Thickness(8, 5, 8, 5), Background = Brush("#100B0E"), Foreground = Brush("#FFE1A6"), BorderBrush = Brush("#493039") };
    private static ComboBox Choice(params (string Label, string Value)[] items)
    {
        var box = new ComboBox { Height = 38, FontSize = 16, Background = Brush("#171014"), Foreground = Brushes.White, BorderBrush = Brush("#75404A") };
        foreach (var item in items) box.Items.Add(new ComboBoxItem { Content = item.Label, Tag = item.Value });
        box.SelectedIndex = 0; return box;
    }
    private static string SelectedTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
    private static void SetChoice(ComboBox box, Dictionary<string, string> values, string key, string fallback)
    {
        var selected = values.TryGetValue(key, out var value) ? value : fallback;
        foreach (ComboBoxItem item in box.Items)
            if (string.Equals(item.Tag?.ToString(), selected, StringComparison.OrdinalIgnoreCase)) { box.SelectedItem = item; return; }
        box.SelectedIndex = 0;
    }
    private static Button ActionButton(string text) => new() { Content = text, Height = 44, MinWidth = 190, Margin = new Thickness(5), Padding = new Thickness(12, 5, 12, 5), Background = Brush("#4A1723"), Foreground = Brushes.White, BorderBrush = Brush("#FF5968"), FontWeight = FontWeights.Bold };
    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));

    private void LoadSharedSettings()
    {
        if (!File.Exists(DbPath))
        {
            _status.Text = "База FeniksBagan не найдена. Сначала установите и один раз запустите основную программу.";
            return;
        }
        try
        {
            var values = ReadSettings();
            _deviceId.Text = "ATOL77F-USB";
            _model.Text = "АТОЛ 77Ф";
            Set(_cashier, values, "AtolOperatorName", ""); Set(_inn, values, "AtolOperatorInn", "");
            SetChoice(_tax, values, "FiscalTaxSystem", "patent"); SetChoice(_vat, values, "FiscalVatMode", "");
            SetChoice(_subject, values, "FiscalSubjectType", ""); Set(_address, values, "AtolSettlementAddress", "");
            Set(_place, values, "AtolSettlementPlace", ""); Set(_email, values, "AtolReceiptEmail", "");
            Set(_phone, values, "AtolReceiptPhone", "");
            _enableFiscal.IsChecked = values.TryGetValue("AtolNativeFiscalProviderEnabled", out var enabled) && enabled == "1";
            _nativeConnectionVerified = false;
            _status.Text = "Общая конфигурация загружена из базы FeniksBagan.";
        }
        catch (Exception ex) { _status.Text = "Ошибка чтения общей конфигурации: " + ex.Message; }
    }

    private async void ProbeNativeApi()
    {
        try
        {
            _nativeProbe.IsEnabled = false;
            _status.Text = "Проверяю установленные библиотеки АТОЛ Native API…";
            var report = await Task.Run(AtolNativeApiProbe.Run);
            _nativeConnectionVerified = report.Contains("USB: СВЯЗЬ УСТАНОВЛЕНА", StringComparison.OrdinalIgnoreCase);
            _details.Text = report;
            _status.Text = _nativeConnectionVerified
                ? "USB-связь с АТОЛ подтверждена запросом состояния смены. Фискальные операции не выполнялись."
                : report.Contains("НЕСОВМЕСТИМА", StringComparison.OrdinalIgnoreCase)
                    ? "Библиотеки найдены, но разрядность требует отдельного решения."
                    : "Проверка Native API не подтвердила прямую USB-связь.";
        }
        catch (Exception ex)
        {
            _status.Text = "Проверка Native API не выполнена: " + ex.Message;
        }
        finally { _nativeProbe.IsEnabled = true; }
    }

    private void SaveSharedSettings()
    {
        if (!File.Exists(DbPath)) { _status.Text = "Общая база FeniksBagan не найдена."; return; }
        if (_inn.Text.Length > 0 && (_inn.Text.Length is not (10 or 12) || !_inn.Text.All(char.IsDigit)))
        { _status.Text = "ИНН кассира должен содержать 10 или 12 цифр."; return; }
        if (_enableFiscal.IsChecked == true && !_nativeConnectionVerified)
        { _status.Text = "Нельзя включить фискализацию: сначала подтвердите прямую USB-связь кнопкой проверки Native API."; return; }
        if (_enableFiscal.IsChecked == true &&
            (string.IsNullOrWhiteSpace(_cashier.Text) || string.IsNullOrWhiteSpace(_address.Text) ||
             string.IsNullOrWhiteSpace(SelectedTag(_tax)) || string.IsNullOrWhiteSpace(SelectedTag(_vat)) ||
             string.IsNullOrWhiteSpace(SelectedTag(_subject))))
        { _status.Text = "Для Native API заполните кассира, адрес расчётов, СНО, НДС и предмет расчёта."; return; }
        if (_enableFiscal.IsChecked == true && SelectedTag(_tax) is "npd" or "auto_usn")
        { _status.Text = "Выбранный налоговый режим пока не поддерживается производственным адаптером АТОЛ. Фискализация останется выключенной."; return; }

        try
        {
            const string deviceIdentity = "ATOL77F-USB";
            var values = new Dictionary<string, string>
            {
                ["AtolHost"] = "", ["AtolPort"] = "", ["AtolDeviceId"] = deviceIdentity,
                ["AtolModel"] = "АТОЛ 77Ф", ["AtolConnection"] = "NativeAPI-USB",
                ["AtolOperatorName"] = _cashier.Text.Trim(), ["AtolOperatorInn"] = _inn.Text.Trim(),
                ["FiscalTaxSystem"] = SelectedTag(_tax), ["FiscalVatMode"] = SelectedTag(_vat),
                ["FiscalSubjectType"] = SelectedTag(_subject), ["AtolSettlementAddress"] = _address.Text.Trim(),
                ["AtolSettlementPlace"] = _place.Text.Trim(), ["AtolReceiptEmail"] = _email.Text.Trim(),
                ["AtolReceiptPhone"] = _phone.Text.Trim(), ["AtolAuthUser"] = "",
                ["AtolAuthPasswordProtected"] = "", ["AtolFiscalProviderEnabled"] = "0",
                ["AtolNativeFiscalProviderEnabled"] = _enableFiscal.IsChecked == true ? "1" : "0"
            };
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, ForeignKeys = true, Pooling = false }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction();
            foreach (var pair in values)
            {
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "INSERT INTO AppSettings(Key,Value,UpdatedAt) VALUES($k,$v,$t) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value,UpdatedAt=excluded.UpdatedAt";
                command.Parameters.AddWithValue("$k", pair.Key); command.Parameters.AddWithValue("$v", pair.Value);
                command.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O")); command.ExecuteNonQuery();
            }
            transaction.Commit();
            _status.Text = _enableFiscal.IsChecked == true
                ? "Настройки Native API сохранены. Фискализация будет доступна после перезапуска основной программы."
                : "Параметры Native API сохранены, фискализация оставлена выключенной. WebRequests отключён.";
        }
        catch (Exception ex) { _status.Text = "Не удалось сохранить конфигурацию Native API: " + ex.Message; }
    }

    private static Dictionary<string, string> ReadSettings()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "SELECT Key,Value FROM AppSettings";
        using var reader = command.ExecuteReader(); var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) values[reader.GetString(0)] = reader.GetString(1);
        return values;
    }

    private static void Set(TextBox box, Dictionary<string, string> values, string key, string fallback)
    { if (values.TryGetValue(key, out var value)) box.Text = value; else box.Text = fallback; }


}
