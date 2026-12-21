using System.Net;
using System.Net.Http;
using System.IO;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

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
    private readonly TextBox _host = Field("127.0.0.1");
    private readonly TextBox _port = Field("16732");
    private readonly TextBox _deviceId = Field("");
    private readonly TextBox _model = Field("АТОЛ 77Ф");
    private readonly TextBox _kktSerial = ReadOnlyField();
    private readonly TextBox _ffdVersion = ReadOnlyField();
    private readonly TextBox _fnSerial = ReadOnlyField();
    private readonly TextBox _fnExpiry = ReadOnlyField();
    private readonly TextBox _shiftState = ReadOnlyField();
    private readonly TextBox _ofdState = ReadOnlyField();
    private readonly TextBox _fnWarnings = ReadOnlyField();
    private readonly TextBox _cashier = Field("");
    private readonly TextBox _inn = Field("");
    private readonly ComboBox _tax = Choice(("Патент (ПСН)", "patent"), ("Общая система (ОСН)", "osn"), ("УСН — доходы", "usn_income"), ("УСН — доходы минус расходы", "usn_income_outcome"), ("ЕСХН", "esn"), ("НПД", "npd"), ("АвтоУСН", "auto_usn"));
    private readonly ComboBox _vat = Choice(("Не выбрано", ""), ("Без НДС", "none"), ("НДС 0%", "vat0"), ("НДС 5%", "vat5"), ("НДС 7%", "vat7"), ("НДС 10%", "vat10"), ("НДС 20%", "vat20"), ("НДС 22%", "vat22"));
    private readonly ComboBox _subject = Choice(("Не выбрано", ""), ("Товар", "commodity"), ("Продукция", "product"), ("Услуга", "service"), ("Работа", "job"));
    private readonly TextBox _address = Field("");
    private readonly TextBox _place = Field("");
    private readonly TextBox _email = Field("");
    private readonly TextBox _phone = Field("");
    private readonly TextBox _login = Field("");
    private readonly PasswordBox _password = new() { Height = 38, FontSize = 16, Margin = new Thickness(0, 4, 0, 10), Background = Brush("#171014"), Foreground = Brushes.White, BorderBrush = Brush("#75404A") };
    private readonly TextBlock _status = new() { Text = "Готов к поиску оборудования.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#FFE1A6"), Margin = new Thickness(0, 10, 0, 10) };
    private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 170, Background = Brush("#090708"), Foreground = Brush("#D8CDD0"), BorderBrush = Brush("#493039"), FontFamily = new FontFamily("Consolas") };
    private readonly Button _nativeProbe = ActionButton("ПРОВЕРИТЬ NATIVE API");
    private readonly Button _scan = ActionButton("АВТОПОИСК И НАСТРОЙКА");
    private readonly Button _check = ActionButton("ПРОВЕРИТЬ ПОДКЛЮЧЕНИЕ");
    private readonly Button _recoverCloseShift = ActionButton("ЗАКРЫТЬ СМЕНУ АТОЛ (ВОССТАНОВЛЕНИЕ)");
    private readonly Button _save = ActionButton("СОХРАНИТЬ В ОБЩУЮ КОНФИГУРАЦИЮ");
    private readonly CheckBox _enableFiscal = new()
    {
        Content = new TextBlock
        {
            Text = "Разрешить реальную фискализацию в основной программе (включать только после аппаратной проверки ККТ и проверки налоговых реквизитов)",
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
        _scan.Click += async (_, _) => await ScanAsync();
        _check.Click += async (_, _) => await CheckDeviceAsync();
        _recoverCloseShift.Click += async (_, _) => await CloseOrphanedAtolShiftAsync();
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
        footer.Children.Add(_nativeProbe); footer.Children.Add(_scan); footer.Children.Add(_check); footer.Children.Add(_recoverCloseShift); footer.Children.Add(_save);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();
        stack.Children.Add(Panel("ПРЯМОЕ ПОДКЛЮЧЕНИЕ АТОЛ · NATIVE API",
            new TextBlock
            {
                Text = "Проверка установленных библиотек Native API и их разрядности. Диагностика не открывает смену, не печатает и не создаёт фискальные документы. Целевой способ связи — прямое USB-подключение без WebRequests.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("#D8CDD0")
            }));
        stack.Children.Add(Panel("СТАРАЯ ИНТЕГРАЦИЯ WEBREQUESTS · ВРЕМЕННО ДО ЗАВЕРШЕНИЯ ПЕРЕХОДА", MakeGrid(
            ("Компьютер / IP службы WebRequests", _host), ("Порт службы", _port),
            ("Идентификатор устройства (Device ID)", _deviceId), ("Модель ККТ", _model),
            ("Локальные USB/COM-порты Windows", new TextBox { Text = ReadComPorts(), IsReadOnly = true, MinHeight = 54, TextWrapping = TextWrapping.Wrap }))));
        stack.Children.Add(Panel("ДАННЫЕ КАССИРА И НАЛОГОВЫЕ НАСТРОЙКИ", MakeGrid(
            ("Имя кассира", _cashier), ("ИНН кассира (если требуется)", _inn),
            ("Система налогообложения (проверить по патенту)", _tax), ("НДС (не выбирается автоматически)", _vat),
            ("Предмет расчёта (по фактической деятельности)", _subject))));
        stack.Children.Add(Panel("РЕКВИЗИТЫ МЕСТА РАСЧЁТА", MakeGrid(
            ("Адрес места расчёта", _address), ("Место расчёта / торговый объект", _place),
            ("E-mail для электронных чеков", _email), ("Телефон для электронных чеков", _phone))));
        stack.Children.Add(Panel("АВТОРИЗАЦИЯ WEBREQUESTS (ОБЯЗАТЕЛЬНА)", MakeGrid(
            ("Логин WebRequests", _login), ("Пароль WebRequests", _password))));
        stack.Children.Add(Panel("РЕЖИМ ФИСКАЛИЗАЦИИ", _enableFiscal));
        stack.Children.Add(Panel("ВОССТАНОВЛЕНИЕ СМЕНЫ ККТ",
            new TextBlock
            {
                Text = "Используйте только при расхождении состояния: смена АТОЛ открыта, а общая смена FeniksBagan закрыта. Перед командой программа проверит, что внутренняя смена закрыта. Закрытие создаёт фискальный отчёт на ККТ и требует явного подтверждения.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("#D8CDD0")
            }));
        stack.Children.Add(Panel("АВТОМАТИЧЕСКИ СЧИТАННЫЕ ДАННЫЕ ККТ / ФН / ОФД", MakeGrid(
            ("Заводской номер ККТ", _kktSerial), ("Версия ФФД ККТ / ФН", _ffdVersion),
            ("Серийный номер ФН", _fnSerial), ("Срок действия ФН", _fnExpiry),
            ("Состояние фискальной смены", _shiftState), ("Состояние обмена с ОФД", _ofdState),
            ("Предупреждения ФН", _fnWarnings))));
        stack.Children.Add(new TextBlock { Text = "ДИАГНОСТИКА", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brush("#FF8994"), Margin = new Thickness(4, 12, 4, 6) });
        stack.Children.Add(_status); stack.Children.Add(_details);
        stack.Children.Add(new TextBlock { Text = "WebRequests устанавливается отдельным компонентом драйвера АТОЛ и требует учётные данные Basic Auth; проверьте наличие лицензии WebRequests. Автоматически определяются только данные, которые реально возвращает служба/ККТ. Налоговый режим, НДС и предмет расчёта не угадываются и не меняются без подтверждения по документам ИП и регистрации ККТ. Диагностика выполняет только запросы чтения: не открывает/закрывает смену, не печатает и не отправляет фискальные чеки.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#D8CDD0"), Margin = new Thickness(4, 12, 4, 16) });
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
            Set(_host, values, "AtolHost", "127.0.0.1"); Set(_port, values, "AtolPort", "16732");
            Set(_deviceId, values, "AtolDeviceId", ""); Set(_model, values, "AtolModel", "АТОЛ 77Ф");
            Set(_cashier, values, "AtolOperatorName", ""); Set(_inn, values, "AtolOperatorInn", "");
            SetChoice(_tax, values, "FiscalTaxSystem", "patent"); SetChoice(_vat, values, "FiscalVatMode", "");
            SetChoice(_subject, values, "FiscalSubjectType", ""); Set(_address, values, "AtolSettlementAddress", "");
            Set(_place, values, "AtolSettlementPlace", ""); Set(_email, values, "AtolReceiptEmail", "");
            Set(_phone, values, "AtolReceiptPhone", ""); Set(_login, values, "AtolAuthUser", "");
            _enableFiscal.IsChecked = values.TryGetValue("AtolFiscalProviderEnabled", out var enabled) && enabled == "1";
            if (values.TryGetValue("AtolAuthPasswordProtected", out var protectedValue) && protectedValue.Length > 0)
            {
                try { _password.Password = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), null, DataProtectionScope.CurrentUser)); }
                catch { _status.Text = "Не удалось расшифровать сохранённый пароль WebRequests. Введите его заново."; }
            }
            _status.Text = "Общая конфигурация загружена из базы FeniksBagan.";
        }
        catch (Exception ex) { _status.Text = "Ошибка чтения общей конфигурации: " + ex.Message; }
    }

    private void ProbeNativeApi()
    {
        try
        {
            _nativeProbe.IsEnabled = false;
            _status.Text = "Проверяю установленные библиотеки АТОЛ Native API…";
            var report = AtolNativeApiProbe.Run();
            _details.Text = report;
            _status.Text = report.Contains("НЕСОВМЕСТИМА", StringComparison.OrdinalIgnoreCase)
                ? "Библиотеки найдены, но разрядность требует отдельного решения."
                : report.Contains("Native API найден", StringComparison.OrdinalIgnoreCase)
                    ? "Проверка файлов Native API завершена. Физическое подключение ещё не проверялось."
                    : "Полный комплект Native API не обнаружен.";
        }
        catch (Exception ex)
        {
            _status.Text = "Проверка Native API не выполнена: " + ex.Message;
        }
        finally { _nativeProbe.IsEnabled = true; }
    }

    private async Task ScanAsync()
    {
        _scan.IsEnabled = false; _status.Text = "Ищу локальную службу АТОЛ WebRequests и подключённые устройства…";
        var report = new StringBuilder();
        try
        {
            var ports = new[] { 16732, 16731, 16730, 16733, 16734, 16735, 16736 };
            foreach (var port in ports)
            {
                using var client = CreateClient();
                try
                {
                    using var response = await client.GetAsync($"http://127.0.0.1:{port}/api/v2/serverInfo");
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                    {
                        _host.Text = "127.0.0.1"; _port.Text = port.ToString();
                        report.AppendLine($"WebRequests найден: 127.0.0.1:{port}");
                        report.AppendLine("Служба требует Basic-аутентификацию. Введите логин и пароль WebRequests, затем нажмите «Проверить подключение».");
                        _status.Text = "Служба найдена, ожидаются учётные данные WebRequests.";
                        _details.Text = report.ToString();
                        return;
                    }
                    if (!response.IsSuccessStatusCode) continue;
                    var serverJson = await response.Content.ReadAsStringAsync();
                    _host.Text = "127.0.0.1"; _port.Text = port.ToString();
                    report.AppendLine($"WebRequests найден: 127.0.0.1:{port}");
                    report.AppendLine("Информация службы: " + Compact(serverJson));
                    var devicesJson = await TryGetAsync(client, $"http://127.0.0.1:{port}/api/v2/devices");
                    if (devicesJson is not null)
                    {
                        report.AppendLine("Список устройств: " + Compact(devicesJson));
                        var ids = ExtractDeviceIds(devicesJson).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (ids.Length == 1) _deviceId.Text = ids[0];
                        else if (ids.Length > 1) report.AppendLine("Найдено несколько Device ID: " + string.Join(", ", ids) + ". Выберите нужный вручную.");
                        if (ids.Length == 1) await ReadDeviceAsync(client, port, ids[0], report);
                    }
                    else report.AppendLine("Служба отвечает; список устройств не выдан endpoint /devices. Введите Device ID и нажмите проверку.");
                    _status.Text = "Служба WebRequests найдена. Автоматически заполнены подтверждённые параметры подключения.";
                    _details.Text = report.ToString(); return;
                }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) { }
            }
            _status.Text = "Локальная служба WebRequests не найдена. Проверьте установку драйвера АТОЛ и службу WebRequests.";
            report.AppendLine("Проверены localhost/127.0.0.1, порты: " + string.Join(", ", ports));
            report.AppendLine("COM-порты Windows: " + ReadComPorts());
        }
        catch (Exception ex) { _status.Text = "Ошибка поиска: " + ex.Message; }
        finally { _details.Text = report.ToString(); _scan.IsEnabled = true; }
    }

    private async Task CheckDeviceAsync()
    {
        if (!int.TryParse(_port.Text.Trim(), out var port) || port is < 1 or > 65535 || string.IsNullOrWhiteSpace(_deviceId.Text))
        { _status.Text = "Укажите корректный порт и Device ID."; return; }
        if (string.IsNullOrWhiteSpace(_login.Text) || string.IsNullOrEmpty(_password.Password))
        { _status.Text = "WebRequests требует логин и пароль. Введите учётные данные службы."; return; }
        _check.IsEnabled = false; _status.Text = "Проверяю службу, устройство, ФН и ОФД. Только чтение: фискальные документы и смены не создаются.";
        try
        {
            using var client = CreateClient();
            var root = $"http://{_host.Text.Trim()}:{port}/api/v2/";
            var deviceId = _deviceId.Text.Trim();
            var server = await client.GetStringAsync(root + "serverInfo");
            var device = await client.GetStringAsync(root + "devices/" + Uri.EscapeDataString(deviceId));
            var report = new StringBuilder();
            report.AppendLine("SERVER INFO"); report.AppendLine(Pretty(server));
            report.AppendLine(); report.AppendLine("DEVICE INFO"); report.AppendLine(Pretty(device));
            report.AppendLine(); report.AppendLine("ДИАГНОСТИКА ККТ / СМЕНЫ / ФН / ОФД (ТОЛЬКО ЧТЕНИЕ)");
            var diagnostics = await RunReadOnlyDiagnosticsAsync(client, root, deviceId);
            report.AppendLine(diagnostics.Report);
            _details.Text = report.ToString();
            _status.Text = "Диагностика завершена. Статус каждого запроса указан в отчёте; ошибки не считаются подтверждением готовности. Смена не открывалась, фискальные документы не отправлялись.";
            ApplyDeviceFacts(device);
            ApplyReadOnlyDiagnostics(diagnostics.ResultJson);
        }
        catch (Exception ex) { _status.Text = "Проверка не пройдена: " + ex.Message; }
        finally { _check.IsEnabled = true; }
    }

    private static async Task<(string Report, string ResultJson)> RunReadOnlyDiagnosticsAsync(HttpClient client, string root, string deviceId)
    {
        var requestId = Guid.NewGuid().ToString("D");
        var payload = JsonSerializer.Serialize(new
        {
            deviceID = deviceId,
            uuid = requestId,
            request = new[]
            {
                new { type = "getDeviceInfo" },
                new { type = "getDeviceStatus" },
                new { type = "getShiftStatus" },
                new { type = "getShiftTotals" },
                new { type = "getFnInfo" },
                new { type = "getFnStatus" },
                new { type = "ofdExchangeStatus" }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, root + "requests")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.ExpectContinue = false;
        using var accepted = await client.SendAsync(request);
        var acceptedBody = await accepted.Content.ReadAsStringAsync();
        if (accepted.StatusCode != System.Net.HttpStatusCode.Created)
            throw new InvalidOperationException($"WebRequests не принял диагностическое задание ({(int)accepted.StatusCode}): {acceptedBody}");

        string resultJson = acceptedBody;
        var completed = false;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var poll = await client.GetAsync(root + "requests/" + Uri.EscapeDataString(requestId));
            resultJson = await poll.Content.ReadAsStringAsync();
            if (!poll.IsSuccessStatusCode)
                throw new InvalidOperationException($"Не удалось получить результат диагностики ({(int)poll.StatusCode}): {resultJson}");

            using var document = JsonDocument.Parse(resultJson);
            if (document.RootElement.TryGetProperty("results", out var results) &&
                results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            {
                var inProgress = results.EnumerateArray().Any(item =>
                    item.TryGetProperty("status", out var status) &&
                    string.Equals(status.GetString(), "inProgress", StringComparison.OrdinalIgnoreCase));
                if (!inProgress) { completed = true; break; }
            }
            await Task.Delay(1000);
        }
        if (!completed)
            throw new TimeoutException("АТОЛ WebRequests не завершил диагностическое задание за 30 секунд. Повторите проверку позже.");

        using var final = JsonDocument.Parse(resultJson);
        var report = new StringBuilder();
        if (final.RootElement.TryGetProperty("results", out var finalResults) && finalResults.ValueKind == JsonValueKind.Array)
        {
            var names = new[] { "Информация о ККТ", "Состояние ККТ", "Состояние смены", "Итоги смены", "Информация о ФН", "Состояние ФН", "Обмен с ОФД" };
            var index = 0;
            foreach (var item in finalResults.EnumerateArray())
            {
                var name = index < names.Length ? names[index] : $"Результат {index + 1}";
                var status = item.TryGetProperty("status", out var statusValue) ? statusValue.ToString() : "неизвестно";
                report.AppendLine($"{name}: {status}");
                if (item.TryGetProperty("result", out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    report.AppendLine(Pretty(value.GetRawText()));
                if (item.TryGetProperty("error", out var error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    report.AppendLine("Ошибка: " + Pretty(error.GetRawText()));
                index++;
            }
        }
        else report.AppendLine(Pretty(resultJson));
        return (report.ToString(), resultJson);
    }

    private void ApplyReadOnlyDiagnostics(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var deviceInfo = FindObject(root, "deviceInfo");
            if (deviceInfo.HasValue)
            {
                var modelName = FindValue(deviceInfo.Value, "modelName");
                if (!string.IsNullOrWhiteSpace(modelName)) _model.Text = modelName;
                _kktSerial.Text = FindValue(deviceInfo.Value, "serial") ?? "Не определён";
                var kktFfd = FindValue(deviceInfo.Value, "ffdVersion") ?? "—";
                var fnFfd = FindValue(deviceInfo.Value, "fnFfdVersion") ?? "—";
                _ffdVersion.Text = "ККТ: " + kktFfd + " / ФН: " + fnFfd;
            }

            var fnInfo = FindObject(root, "fnInfo");
            if (fnInfo.HasValue)
            {
                _fnSerial.Text = FindValue(fnInfo.Value, "serial") ?? "Не определён";
                _fnExpiry.Text = FindValue(fnInfo.Value, "validityDate") ?? "Не определён";
                var warnings = FindObject(fnInfo.Value, "warnings");
                _fnWarnings.Text = warnings.HasValue
                    ? string.Join("; ", new[]
                    {
                        Flag(warnings.Value, "criticalError", "Критическая ошибка"),
                        Flag(warnings.Value, "needReplacement", "Требуется замена ФН"),
                        Flag(warnings.Value, "ofdTimeout", "Нет связи с ОФД"),
                        Flag(warnings.Value, "resourceExhausted", "Ресурс ФН исчерпан"),
                        Flag(warnings.Value, "memoryOverflow", "Память ФН переполнена")
                    }.Where(x => x is not null)!)
                    : "Предупреждения не получены";
                if (warnings.HasValue && string.IsNullOrWhiteSpace(_fnWarnings.Text))
                    _fnWarnings.Text = "Предупреждений нет";
            }

            var shift = FindObject(root, "shiftStatus");
            if (shift.HasValue)
            {
                var state = FindValue(shift.Value, "state", "status") ?? "не определено";
                var number = FindValue(shift.Value, "number");
                var expired = FindValue(shift.Value, "expiredTime");
                _shiftState.Text = state + (number is null ? "" : " №" + number) +
                    (expired is null ? "" : " до " + expired);
            }

            var ofdStatus = FindObject(root, "status");
            var ofdErrors = FindObject(root, "errors");
            var ofd = ofdErrors.HasValue ? FindObject(ofdErrors.Value, "ofd") : null;
            var network = ofdErrors.HasValue ? FindObject(ofdErrors.Value, "network") : null;
            var unsent = ofdStatus.HasValue ? FindValue(ofdStatus.Value, "notSentCount") : null;
            var ofdDescription = ofd.HasValue ? FindValue(ofd.Value, "description") : null;
            var networkDescription = network.HasValue ? FindValue(network.Value, "description") : null;
            _ofdState.Text = string.Join("; ", new[]
            {
                unsent is null ? null : "Не отправлено ФД: " + unsent,
                ofdDescription,
                networkDescription
            }.Where(x => !string.IsNullOrWhiteSpace(x))!);
            if (string.IsNullOrWhiteSpace(_ofdState.Text)) _ofdState.Text = "Данные ОФД не получены";
        }
        catch (Exception ex)
        {
            _status.Text += " Не удалось разобрать считанные данные: " + ex.Message;
        }
    }

    private static JsonElement? FindObject(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Object)
                    return property.Value.Clone();
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var found = FindObject(property.Value, name);
                    if (found.HasValue) return found;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindObject(item, name);
                if (found.HasValue) return found;
            }
        }
        return null;
    }

    private static string? Flag(JsonElement element, string name, string label)
    {
        var value = FindValue(element, name);
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? label : null;
    }

    private async Task CloseOrphanedAtolShiftAsync()
    {
        if (!File.Exists(DbPath)) { _status.Text = "Общая база FeniksBagan не найдена."; return; }
        if (string.IsNullOrWhiteSpace(_host.Text) || !int.TryParse(_port.Text.Trim(), out var port) ||
            port is < 1 or > 65535 || string.IsNullOrWhiteSpace(_deviceId.Text) ||
            string.IsNullOrWhiteSpace(_login.Text) || string.IsNullOrEmpty(_password.Password) ||
            string.IsNullOrWhiteSpace(_cashier.Text))
        { _status.Text = "Сначала заполните подключение и авторизацию WebRequests."; return; }

        try
        {
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DbPath, Mode = SqliteOpenMode.ReadOnly
            }.ToString()))
            {
                db.Open();
                using var check = db.CreateCommand();
                check.CommandText = @"SELECT
 (SELECT COUNT(*) FROM Shifts WHERE Status='Open'),
 (SELECT COUNT(*) FROM FiscalOperations WHERE Status IN ('Created','Sending','AwaitingResult','Unknown','ManualReview'))";
                using var reader = check.ExecuteReader();
                reader.Read();
                if (reader.GetInt64(0) > 0)
                { _status.Text = "В FeniksBagan ещё открыта общая смена. Закройте её штатно в основной программе."; return; }
                if (reader.GetInt64(1) > 0)
                { _status.Text = "Есть неразрешённые фискальные операции. Сначала выполните сверку в основной программе."; return; }
            }

            using var client = CreateClient();
            var root = $"http://{_host.Text.Trim()}:{port}/api/v2/";
            var deviceId = _deviceId.Text.Trim();
            _status.Text = "Проверяю состояние ККТ перед восстановлением смены…";
            var statusJson = await ExecuteSingleTaskAsync(client, root, deviceId, "getShiftStatus");
            using var statusDocument = JsonDocument.Parse(statusJson);
            var shiftStatus = FindObject(statusDocument.RootElement, "shiftStatus");
            var state = shiftStatus.HasValue ? FindValue(shiftStatus.Value, "state", "status") : null;
            if (string.Equals(state, "closed", StringComparison.OrdinalIgnoreCase))
            { _status.Text = "Смена АТОЛ уже закрыта. Восстановление не требуется."; return; }
            if (!string.Equals(state, "opened", StringComparison.OrdinalIgnoreCase) && !string.Equals(state, "expired", StringComparison.OrdinalIgnoreCase))
            { _status.Text = "Состояние смены АТОЛ не определено. Фискальная команда не отправлялась."; return; }

            var deviceJson = await ExecuteSingleTaskAsync(client, root, deviceId, "getDeviceStatus");
            using var deviceDocument = JsonDocument.Parse(deviceJson);
            var deviceStatus = FindObject(deviceDocument.RootElement, "deviceStatus");
            var deviceError = GetDeviceReadinessError(deviceStatus);
            if (deviceError is not null)
            { _status.Text = "ККТ не готова к закрытию: " + deviceError; return; }

            var confirm = MessageBox.Show(
                "В FeniksBagan нет открытой общей смены и нет неразрешённых фискальных операций.\n\n" +
                "Смена АТОЛ сейчас: " + state + ".\n" +
                "Будет отправлена команда ЗАКРЫТЬ СМЕНУ и сформирован фискальный отчёт. Продолжить?",
                "Подтверждение закрытия смены АТОЛ", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            { _status.Text = "Закрытие смены АТОЛ отменено."; return; }

            _status.Text = "Отправляю команду закрытия смены АТОЛ…";
            var closeJson = await ExecuteSingleTaskAsync(client, root, deviceId, "closeShift");
            using var closeDocument = JsonDocument.Parse(closeJson);
            var fiscalParams = FindObject(closeDocument.RootElement, "fiscalParams");
            var fd = fiscalParams.HasValue ? FindValue(fiscalParams.Value, "fiscalDocumentNumber") : null;
            var sign = fiscalParams.HasValue ? FindValue(fiscalParams.Value, "fiscalDocumentSign") : null;
            if (string.IsNullOrWhiteSpace(fd) || string.IsNullOrWhiteSpace(sign))
            {
                _status.Text = "АТОЛ не вернул ФД/ФПД. Результат неоднозначен — не повторяйте команду, выполните ручную сверку.";
                return;
            }

            var afterJson = await ExecuteSingleTaskAsync(client, root, deviceId, "getShiftStatus");
            using var afterDocument = JsonDocument.Parse(afterJson);
            var after = FindObject(afterDocument.RootElement, "shiftStatus");
            var afterState = after.HasValue ? FindValue(after.Value, "state", "status") : null;
            if (!string.Equals(afterState, "closed", StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "Фискальные реквизиты получены (ФД " + fd + "), но закрытое состояние смены не подтверждено. Требуется сверка.";
                return;
            }
            _status.Text = "Смена АТОЛ закрыта. ФД: " + fd + " · ФПД: " + sign + ". Теперь можно открыть новую общую смену в FeniksBagan.";
        }
        catch (Exception ex)
        {
            _status.Text = "Восстановление не завершено: " + ex.Message + ". При неоднозначном результате не повторяйте фискальную команду до сверки.";
        }
    }

    private async Task<string> ExecuteSingleTaskAsync(HttpClient client, string root, string deviceId, string taskType)
    {
        var requestId = Guid.NewGuid().ToString("D");
        var payload = JsonSerializer.Serialize(new
        {
            deviceID = deviceId,
            uuid = requestId,
            request = new[]
            {
                new { type = taskType, @operator = new { name = _cashier.Text.Trim(), vatin = _inn.Text.Trim() } }
            }
        });
        using (var request = new HttpRequestMessage(HttpMethod.Post, root + "requests")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        })
        {
            request.Headers.ExpectContinue = false;
            using var accepted = await client.SendAsync(request);
            var acceptedBody = await accepted.Content.ReadAsStringAsync();
            if (accepted.StatusCode != System.Net.HttpStatusCode.Created)
                throw new InvalidOperationException("АТОЛ не принял " + taskType + " (" + (int)accepted.StatusCode + "): " + acceptedBody);
        }

        for (var attempt = 0; attempt < 60; attempt++)
        {
            using var poll = await client.GetAsync(root + "requests/" + Uri.EscapeDataString(requestId));
            var body = await poll.Content.ReadAsStringAsync();
            if (poll.StatusCode == System.Net.HttpStatusCode.NotFound)
            { await Task.Delay(500); continue; }
            if (!poll.IsSuccessStatusCode)
                throw new InvalidOperationException("Ошибка чтения результата " + taskType + " (" + (int)poll.StatusCode + "): " + body);

            using var document = JsonDocument.Parse(body);
            JsonElement taskResult;
            if (document.RootElement.TryGetProperty("results", out var results) &&
                results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
                taskResult = results[0];
            else taskResult = document.RootElement;

            var status = FindValue(taskResult, "status");
            if (string.Equals(status, "inProgress", StringComparison.OrdinalIgnoreCase))
            { await Task.Delay(500); continue; }
            if (!string.Equals(status, "ready", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("АТОЛ не подтвердил " + taskType + ": " + body);
            return taskResult.TryGetProperty("result", out var result) ? result.GetRawText() : taskResult.GetRawText();
        }
        throw new TimeoutException("АТОЛ не вернул результат " + taskType + " за 30 секунд.");
    }

    private static string? GetDeviceReadinessError(JsonElement? status)
    {
        if (!status.HasValue) return "АТОЛ не вернул состояние устройства.";
        var value = status.Value;
        if (!string.Equals(FindValue(value, "blocked"), "false", StringComparison.OrdinalIgnoreCase))
            return "ККТ заблокирована или признак блокировки не считан.";
        if (!string.Equals(FindValue(value, "fiscal"), "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(FindValue(value, "fnFiscal"), "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(FindValue(value, "fnPresent"), "true", StringComparison.OrdinalIgnoreCase))
            return "ККТ или ФН не находятся в рабочем фискальном режиме.";
        if (!string.Equals(FindValue(value, "paperPresent"), "true", StringComparison.OrdinalIgnoreCase))
            return "Нет чековой ленты.";
        return null;
    }

    private async Task ReadDeviceAsync(HttpClient client, int port, string id, StringBuilder report)
    {
        try
        {
            var json = await client.GetStringAsync($"http://127.0.0.1:{port}/api/v2/devices/{Uri.EscapeDataString(id)}");
            report.AppendLine("Сведения устройства: " + Compact(json)); ApplyDeviceFacts(json);
        }
        catch (Exception ex) { report.AppendLine("Не удалось прочитать сведения устройства: " + ex.Message); }
    }

    private void ApplyDeviceFacts(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var model = FindValue(doc.RootElement, "model", "modelName", "deviceModel");
        if (!string.IsNullOrWhiteSpace(model)) _model.Text = model;
        // Fiscal registration, FN and OFD data are displayed for verification, never used to overwrite tax choices.
    }

    private HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        if (!string.IsNullOrWhiteSpace(_login.Text))
        {
            var raw = Encoding.UTF8.GetBytes(_login.Text.Trim() + ":" + _password.Password);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
        }
        return client;
    }

    private void SaveSharedSettings()
    {
        if (!File.Exists(DbPath)) { _status.Text = "Общая база FeniksBagan не найдена."; return; }
        if (!int.TryParse(_port.Text.Trim(), out var port) || port is < 1 or > 65535) { _status.Text = "Порт должен быть от 1 до 65535."; return; }
        if (string.IsNullOrWhiteSpace(_host.Text) || string.IsNullOrWhiteSpace(_deviceId.Text)) { _status.Text = "Для сохранения нужны адрес службы и Device ID."; return; }
        if (_inn.Text.Length > 0 && (_inn.Text.Length is not (10 or 12) || !_inn.Text.All(char.IsDigit))) { _status.Text = "ИНН кассира должен содержать 10 или 12 цифр."; return; }
        if (_enableFiscal.IsChecked == true &&
            (string.IsNullOrWhiteSpace(_login.Text) || string.IsNullOrWhiteSpace(_password.Password) ||
             string.IsNullOrWhiteSpace(_cashier.Text) || string.IsNullOrWhiteSpace(_address.Text) ||
             string.IsNullOrWhiteSpace(SelectedTag(_tax)) || string.IsNullOrWhiteSpace(SelectedTag(_vat)) ||
             string.IsNullOrWhiteSpace(SelectedTag(_subject))))
        { _status.Text = "Для включения фискализации заполните авторизацию, кассира, адрес расчётов, СНО, НДС и предмет расчёта."; return; }
        if (_enableFiscal.IsChecked == true && SelectedTag(_tax) is "npd" or "auto_usn")
        { _status.Text = "Выбранный налоговый режим пока не поддерживается производственным адаптером АТОЛ. Фискализация останется выключенной."; return; }
        try
        {
            var values = new Dictionary<string, string>
            {
                ["AtolHost"] = _host.Text.Trim(), ["AtolPort"] = port.ToString(),
                ["AtolDeviceId"] = _deviceId.Text.Trim(), ["AtolModel"] = _model.Text.Trim(),
                ["AtolConnection"] = "WebRequests", ["AtolOperatorName"] = _cashier.Text.Trim(),
                ["AtolOperatorInn"] = _inn.Text.Trim(), ["FiscalTaxSystem"] = SelectedTag(_tax),
                ["FiscalVatMode"] = SelectedTag(_vat), ["FiscalSubjectType"] = SelectedTag(_subject),
                ["AtolSettlementAddress"] = _address.Text.Trim(), ["AtolSettlementPlace"] = _place.Text.Trim(),
                ["AtolReceiptEmail"] = _email.Text.Trim(), ["AtolReceiptPhone"] = _phone.Text.Trim(),
                ["AtolAuthUser"] = _login.Text.Trim(),
                ["AtolFiscalProviderEnabled"] = _enableFiscal.IsChecked == true ? "1" : "0",
                ["AtolAuthPasswordProtected"] = _password.Password.Length == 0 ? "" :
                    Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(_password.Password), null, DataProtectionScope.CurrentUser))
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
            _status.Text = "Настройки сохранены в общей базе FeniksBagan. Перезапустите основную программу, если она была открыта.";
        }
        catch (Exception ex) { _status.Text = "Не удалось сохранить общую конфигурацию: " + ex.Message; }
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

    private static async Task<string?> TryGetAsync(HttpClient client, string url)
    {
        try { using var response = await client.GetAsync(url); return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : null; }
        catch { return null; }
    }

    private static IEnumerable<string> ExtractDeviceIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var ids = new List<string>();
        Walk(doc.RootElement, ids);
        return ids.Where(x => x.Length is > 0 and < 128);
        static void Walk(JsonElement element, List<string> ids)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Equals("deviceId", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("device_id", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = property.Value.ToString(); if (!string.IsNullOrWhiteSpace(value)) ids.Add(value);
                    }
                    else if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Walk(property.Value, ids);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Walk(item, ids);
        }
    }

    private static string? FindValue(JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
            {
                if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) return property.Value.ToString();
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                { var found = FindValue(property.Value, names); if (found is not null) return found; }
            }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) { var found = FindValue(item, names); if (found is not null) return found; }
        return null;
    }

    private static string ReadComPorts()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            var ports = key?.GetValueNames().Select(name => Convert.ToString(key.GetValue(name))).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray() ?? Array.Empty<string>();
            return ports.Length == 0 ? "COM-порты не обнаружены" : string.Join(", ", ports);
        }
        catch { return "Не удалось прочитать список COM-портов Windows"; }
    }

    private static string Compact(string json) => json.Length > 4000 ? json[..4000] + " …" : json;
    private static string Pretty(string json)
    { try { using var doc = JsonDocument.Parse(json); return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }); } catch { return json; } }
}
