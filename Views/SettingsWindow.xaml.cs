using System.IO;
using System.Net.Sockets;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.Data.Sqlite;
using System.Windows.Input;
using FeniksBagan.Data;
using FeniksBagan.Views.Settings;

namespace FeniksBagan.Views;
public partial class SettingsWindow : Window
{
    private readonly AppUser _user;
    private string _currentCategory = "System";
    private string _currentSubsection = "General";
    private bool _isSwitchingNavigation;
    private bool _settingsDirty;

    public SettingsWindow(AppUser user, string initialCategory = "System", string? initialSubsection = null)
    {
        InitializeComponent(); _user = user;
        try { RoleAccess.Require(user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); Close(); return; }
        LoadSettings(); RefreshBackupStatus();
        AttachDirtyTracking();
        DeliverySettings.Initialize(_user);
        AdminMenu.Initialize(_user);
        MenuImport.Initialize(_user);
        LoyaltySettings.Initialize(_user);
        GuestDirectory.Initialize(_user);
        PrinterSettings.InitializeForUser(_user);
        StaffShiftControl.Initialize(_user);
        var target = CategoryList.Items.OfType<ListBoxItem>().FirstOrDefault(x => string.Equals(x.Tag?.ToString(), initialCategory, StringComparison.Ordinal));
        CategoryList.SelectedItem = target ?? CategoryList.Items[0];
        if (!string.IsNullOrWhiteSpace(initialSubsection))
        {
            var subsection = SubsectionList.Items.OfType<ListBoxItem>().FirstOrDefault(x => string.Equals(x.Tag?.ToString(), initialSubsection, StringComparison.Ordinal));
            if (subsection is not null) SubsectionList.SelectedItem = subsection;
        }
    }
    private void LoadSettings()
    {
        var d=SettingsRepository.GetAll();
        VenueNameBox.Text=Get(d,"VenueName","ФЕНИКС-БАГАН"); LogoPathBox.Text=Get(d,"LogoPath",""); BackgroundPathBox.Text=Get(d,"BackgroundPath","");
        SelectTag(ThemeBox,Get(d,"Theme","Dark")); SelectText(FontSizeBox,Get(d,"FontSize","16")); SelectText(ScaleBox,Get(d,"UiScale","100")+"%");
        SoundsCheck.IsChecked=Get(d,"SoundsEnabled","0")=="1"; VolumeSlider.Value=double.TryParse(Get(d,"SoundVolume","50"),out var v)?v:50;
        HotkeyNewBox.Text=Get(d,"HotkeyNewOrder","F1");HotkeyCalendarBox.Text=Get(d,"HotkeyCalendar","F2");HotkeyOrdersBox.Text=Get(d,"HotkeyOrders","F3");HotkeyPaymentBox.Text=Get(d,"HotkeyPayment","F4");
        NotifyNewCheck.IsChecked=Get(d,"NotifyNewOrder","1")=="1";NotifyBeforeCheck.IsChecked=Get(d,"NotifyBeforeDue","1")=="1";NotifyDueCheck.IsChecked=Get(d,"NotifyDue","1")=="1";
        NotifyBeforeMinutesBox.Text=Get(d,"NotifyBeforeMinutes","10");NotifyRepeatMinutesBox.Text=Get(d,"NotifyRepeatMinutes","5");
        AutoBackupCheck.IsChecked=Get(d,"AutoBackupEnabled","1")=="1";
        AtolHostBox.Text=Get(d,"AtolHost","127.0.0.1"); AtolPortBox.Text=Get(d,"AtolPort","16732"); AtolDeviceIdBox.Text=Get(d,"AtolDeviceId","");
        AtolOperatorNameBox.Text=Get(d,"AtolOperatorName",""); AtolOperatorInnBox.Text=Get(d,"AtolOperatorInn","");
        SelectTag(AtolModelBox,Get(d,"AtolModel","ATOL_77F")); SelectTag(AtolConnectionBox,Get(d,"AtolConnection","WebRequests"));
        SelectTag(FiscalTaxSystemBox,Get(d,"FiscalTaxSystem","patent"));
        SelectTag(FiscalVatModeBox,Get(d,"FiscalVatMode",""));
        SelectTag(FiscalSubjectTypeBox,Get(d,"FiscalSubjectType",""));
        AtolConnectionStatusText.Text=string.IsNullOrWhiteSpace(AtolDeviceIdBox.Text)?"Укажите Device ID из настроек WebRequests.":"Сохранённая конфигурация загружена; проверка связи с ККТ не выполнялась.";
    }
    private static string Get(Dictionary<string,string>d,string k,string fallback)=>d.TryGetValue(k,out var v)?v:fallback;
    private static void SelectTag(ComboBox c,string tag){foreach(ComboBoxItem i in c.Items)if((string?)i.Tag==tag){c.SelectedItem=i;return;}c.SelectedIndex=0;}
    private static void SelectText(ComboBox c,string value){foreach(ComboBoxItem i in c.Items)if((string?)i.Content==value){c.SelectedItem=i;return;}c.SelectedIndex=0;}
    private void Save_Click(object sender,RoutedEventArgs e)
    {
        if (_currentSubsection == "Fiscal")
        {
            SaveAtolSettings();
            return;
        }
        if (_currentSubsection == "Loyalty")
        {
            LoyaltySettings.TrySave();
            return;
        }
        if (_currentSubsection != "General")
        {
            StatusText.Text = "Изменения этого подраздела сохраняются непосредственно при операции";
            return;
        }
        TrySaveSettings(showSuccess: true);
    }

    private bool TrySaveSettings(bool showSuccess)
    {
        try { RoleAccess.Require(_user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); return false; }
        var name=VenueNameBox.Text.Trim(); if(name.Length==0){MessageBox.Show("Введите название заведения.");return false;}
        var hotkeys=new[]{HotkeyNewBox.Text.Trim().ToUpperInvariant(),HotkeyCalendarBox.Text.Trim().ToUpperInvariant(),HotkeyOrdersBox.Text.Trim().ToUpperInvariant(),HotkeyPaymentBox.Text.Trim().ToUpperInvariant()};
        if(hotkeys.Any(k=>!Enum.TryParse<Key>(k,true,out var parsed)||(int)parsed<(int)Key.F1||(int)parsed>(int)Key.F12)){MessageBox.Show("Для горячих клавиш используйте F1–F12.");return false;}
        if(hotkeys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=hotkeys.Length){MessageBox.Show("Горячие клавиши должны отличаться.");return false;}
        if(!int.TryParse(NotifyBeforeMinutesBox.Text,out var before)||before<1||before>120||!int.TryParse(NotifyRepeatMinutesBox.Text,out var repeat)||repeat<1||repeat>60){MessageBox.Show("Интервал уведомлений должен быть от 1 до 120 минут, повтор — от 1 до 60 минут.");return false;}
        var theme=(ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()??"Dark";
        try
        {
            SettingsRepository.Save(new(){["VenueName"]=name,["LogoPath"]=LogoPathBox.Text.Trim(),["BackgroundPath"]=BackgroundPathBox.Text.Trim(),["Theme"]=theme,["FontSize"]=(FontSizeBox.SelectedItem as ComboBoxItem)?.Content?.ToString()??"16",["UiScale"]=((ScaleBox.SelectedItem as ComboBoxItem)?.Content?.ToString()??"100%").Replace("%",""),["SoundsEnabled"]=SoundsCheck.IsChecked==true?"1":"0",["SoundVolume"]=VolumeSlider.Value.ToString("0"),["HotkeyNewOrder"]=hotkeys[0],["HotkeyCalendar"]=hotkeys[1],["HotkeyOrders"]=hotkeys[2],["HotkeyPayment"]=hotkeys[3],
            ["AutoBackupEnabled"]=AutoBackupCheck.IsChecked==true?"1":"0",["NotifyNewOrder"]=NotifyNewCheck.IsChecked==true?"1":"0",["NotifyBeforeDue"]=NotifyBeforeCheck.IsChecked==true?"1":"0",["NotifyDue"]=NotifyDueCheck.IsChecked==true?"1":"0",["NotifyBeforeMinutes"]=before.ToString(),["NotifyRepeatMinutes"]=repeat.ToString()});
            _settingsDirty=false;
            StatusText.Text="Изменения сохранены";
            if(showSuccess) MessageBox.Show("Настройки сохранены. Изменения оформления и масштаба полностью применятся после перезапуска программы.","Феникс-Баган");
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text="Ошибка сохранения: "+ex.Message;
            MessageBox.Show("Не удалось сохранить настройки: "+ex.Message,"Ошибка сохранения",MessageBoxButton.OK,MessageBoxImage.Error);
            return false;
        }
         }

    private void SaveAtolSettings()
    {
        try
        {
            RoleAccess.Require(_user, "Administrator");
            var host = AtolHostBox.Text.Trim();
            if (!IsLoopbackHost(host)) throw new InvalidOperationException("Для защиты пароля АТОЛ разрешено подключение только к localhost/127.0.0.1/::1.");
            if (string.IsNullOrWhiteSpace(host) || host.Contains('/') || host.Contains('\\') || host.Contains(' '))
                throw new InvalidOperationException("Укажите имя компьютера или IP-адрес службы WebRequests.");
            if (!int.TryParse(AtolPortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("Порт должен быть числом от 1 до 65535.");
            var deviceId = AtolDeviceIdBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new InvalidOperationException("Укажите Device ID кассы из настроек АТОЛ WebRequests.");
            var operatorInn = AtolOperatorInnBox.Text.Trim();
            if (operatorInn.Length > 0 && (operatorInn.Length is not (10 or 12) || !operatorInn.All(char.IsDigit)))
                throw new InvalidOperationException("ИНН должен содержать 10 или 12 цифр.");
            var taxSystem = (FiscalTaxSystemBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            var vatMode = (FiscalVatModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            var subjectType = (FiscalSubjectTypeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            SettingsRepository.Save(new Dictionary<string, string>
            {
                ["AtolModel"] = (AtolModelBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ATOL_77F",
                ["AtolConnection"] = (AtolConnectionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "WebRequests",
                ["AtolHost"] = host,
                ["AtolPort"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["AtolDeviceId"] = deviceId,
                ["AtolOperatorName"] = AtolOperatorNameBox.Text.Trim(),
                ["AtolOperatorInn"] = operatorInn,
                ["FiscalTaxSystem"] = taxSystem,
                ["FiscalVatMode"] = vatMode,
                ["FiscalSubjectType"] = subjectType
            });
            var fiscalReady = !string.IsNullOrWhiteSpace(taxSystem) &&
                !string.IsNullOrWhiteSpace(vatMode) && !string.IsNullOrWhiteSpace(subjectType);
            AtolConnectionStatusText.Text = fiscalReady
                ? "Настройки подключения и налоговые реквизиты сохранены. Выполните проверку связи с ККТ."
                : "Параметры подключения сохранены. Для подготовки фискализации выберите НДС и предмет расчёта согласно регистрации ККТ.";
            StatusText.Text = "Настройки кассы сохранены";
        }
        catch (Exception ex)
        {
            AtolConnectionStatusText.Text = "Не удалось сохранить: " + ex.Message;
            StatusText.Text = "Ошибка настроек кассы";
        }
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));

    private async void AtolTestConnection_Click(object sender, RoutedEventArgs e)
    {
        var host = AtolHostBox.Text.Trim();
        if (!int.TryParse(AtolPortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
        {
            AtolConnectionStatusText.Text = "Укажите корректный порт от 1 до 65535.";
            return;
        }
        var deviceId = AtolDeviceIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(deviceId))
        {
            AtolConnectionStatusText.Text = "Укажите адрес WebRequests и Device ID кассы.";
            return;
        }

        AtolConnectionStatusText.Text = "Проверка службы WebRequests и выбранной ККТ…";
        try
        {
            var baseUri = new UriBuilder(Uri.UriSchemeHttp, host, port, "/api/v2/").Uri;
            if (!IsLoopbackHost(host))
                throw new InvalidOperationException("Basic Auth по HTTP разрешён только для локального WebRequests.");
            var saved = SettingsRepository.GetAll();
            if (!saved.TryGetValue("AtolAuthUser", out var login) || string.IsNullOrWhiteSpace(login) ||
                !saved.TryGetValue("AtolAuthPasswordProtected", out var protectedPassword) || string.IsNullOrWhiteSpace(protectedPassword))
                throw new InvalidOperationException("Учётные данные WebRequests не найдены. Сначала сохраните логин и пароль в утилите настройки АТОЛ.");
            var password = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser));
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(login + ":" + password)));
            using var serverResponse = await client.GetAsync(new Uri(baseUri, "serverInfo"));
            if (!serverResponse.IsSuccessStatusCode)
                throw new InvalidOperationException("WebRequests ответил " + (int)serverResponse.StatusCode + " " + serverResponse.ReasonPhrase + ".");
            var serverJson = await serverResponse.Content.ReadAsStringAsync();
            using var serverDoc = JsonDocument.Parse(serverJson);
            var serverVersion = serverDoc.RootElement.TryGetProperty("version", out var version)
                ? version.ToString()
                : "версия не указана";

            using var deviceResponse = await client.GetAsync(new Uri(baseUri, "devices/" + Uri.EscapeDataString(deviceId)));
            if (!deviceResponse.IsSuccessStatusCode)
                throw new InvalidOperationException("Служба отвечает, но Device ID '" + deviceId + "' не найден или недоступен. Ответ: " +
                    (int)deviceResponse.StatusCode + " " + deviceResponse.ReasonPhrase + ".");
            var deviceJson = await deviceResponse.Content.ReadAsStringAsync();
            AtolConnectionStatusText.Text = "Связь подтверждена: WebRequests доступен (версия " + serverVersion +
                "), выбранный Device ID отвечает. Это проверка API и устройства; фискальная операция и печать ещё не выполнялись.";
        }
        catch (Exception ex)
        {
            AtolConnectionStatusText.Text = "Проверка не пройдена: " + ex.Message +
                " Проверьте драйвер ККТ, службу WebRequests, адрес, порт и Device ID.";
        }
    }

    private void BrowseLogo_Click(object s,RoutedEventArgs e)=>LogoPathBox.Text=PickImage();
    private void BrowseBackground_Click(object s,RoutedEventArgs e)=>BackgroundPathBox.Text=PickImage();
    private static string PickImage(){var d=new OpenFileDialog{Filter="Изображения|*.png;*.jpg;*.jpeg;*.bmp"};return d.ShowDialog()==true?d.FileName:"";}
    private void Guests_Click(object s,RoutedEventArgs e)=>new GuestsWindow(_user){Owner=this}.ShowDialog();
    private void Delivery_Click(object s,RoutedEventArgs e)=>new DeliverySettingsWindow(_user){Owner=this}.ShowDialog();

    private void MenuImport_Click(object s,RoutedEventArgs e)
    {
        try { RoleAccess.Require(_user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); return; }
        new MenuImportWindow(_user) { Owner = this }.ShowDialog();
    }
    private void Backup_Click(object s,RoutedEventArgs e){try{RoleAccess.Require(_user, "Administrator");var path=SettingsRepository.CreateBackup();RefreshBackupStatus();MessageBox.Show("Резервная копия создана:\n"+path,"Резервное копирование");}catch(Exception ex){MessageBox.Show("Не удалось создать копию: "+ex.Message,"Ошибка");}}
    private void ExportBackup_Click(object s,RoutedEventArgs e)
    {
        try { RoleAccess.Require(_user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); return; }
        var dialog = new SaveFileDialog { Title = "Сохранить резервную копию на флешку", Filter = "База данных FeniksBagan (*.db)|*.db", FileName = $"FeniksBagan_{DateTime.Now:yyyyMMdd_HHmmss}.db", AddExtension = true, DefaultExt = ".db" };
        if (dialog.ShowDialog(this) != true) return;
        try { var path = SettingsRepository.ExportBackup(dialog.FileName); MessageBox.Show("Проверенная резервная копия сохранена:\n" + path, "Резервное копирование"); }
        catch (Exception ex) { MessageBox.Show("Не удалось сохранить копию: " + ex.Message, "Ошибка"); }
    }
    private void RestoreFromUsb_Click(object s,RoutedEventArgs e)
    {
        try { RoleAccess.Require(_user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); return; }
        var dialog = new OpenFileDialog { Title = "Выберите резервную копию на флешке", Filter = "База данных FeniksBagan (*.db)|*.db", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        if (!SettingsRepository.IsValidBackup(dialog.FileName)) { MessageBox.Show("Файл не прошёл проверку целостности. Восстановление невозможно.", "Повреждённая копия", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        var password = PasswordPrompt(); if (password == null) return;
        if (!UserRepository.VerifyAdministratorPassword(_user.Id, password)) { MessageBox.Show("Неверный пароль администратора.", "Доступ запрещён"); return; }
        if (MessageBox.Show("Текущая база будет заменена выбранной копией. Перед заменой будет сохранена контрольная копия текущих данных. Продолжить?", "Подтверждение восстановления", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { SettingsRepository.RestoreFromFile(dialog.FileName); MessageBox.Show("База восстановлена. Программа будет закрыта. Запустите её повторно.", "Восстановление"); Application.Current.Shutdown(); }
        catch (Exception ex) { MessageBox.Show("Восстановление отменено: " + ex.Message, "Ошибка"); }
    }
    private void Restore_Click(object s,RoutedEventArgs e)
    {
        try { RoleAccess.Require(_user, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); return; }
        var path=SettingsRepository.LatestBackup();if(path==null){MessageBox.Show("Резервные копии не найдены.");return;}
        var password=PasswordPrompt();if(password==null)return;if(!UserRepository.VerifyAdministratorPassword(_user.Id,password)){MessageBox.Show("Неверный пароль администратора.","Доступ запрещён");return;}
        if(MessageBox.Show("Текущая база будет заменена последней резервной копией. Продолжить?","Подтверждение восстановления",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        try{SettingsRepository.RestoreLatest();MessageBox.Show("База восстановлена. Программа будет закрыта. Запустите её повторно.");Application.Current.Shutdown();}catch(Exception ex){MessageBox.Show("Восстановление отменено: "+ex.Message,"Ошибка");}
    }
    private string? PasswordPrompt(){var w=new Window{Title="Подтверждение администратора",Width=390,Height=170,WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=this,Background=(System.Windows.Media.Brush)Application.Current.Resources["PanelBrush"],ResizeMode=ResizeMode.NoResize};var panel=new StackPanel{Margin=new Thickness(15)};panel.Children.Add(new TextBlock{Text="Введите пароль администратора",Foreground=System.Windows.Media.Brushes.White});var box=new PasswordBox{Margin=new Thickness(5),Padding=new Thickness(8)};panel.Children.Add(box);var b=new Button{Content="ПОДТВЕРДИТЬ"};b.Click+=(_,_)=>{w.DialogResult=true;w.Close();};panel.Children.Add(b);w.Content=panel;return w.ShowDialog()==true?box.Password:null;}
    private void RefreshBackupStatus(){var p=SettingsRepository.LatestBackup();BackupStatusText.Text=p==null?"Резервные копии ещё не создавались.":$"Последняя копия: {File.GetCreationTime(p):dd.MM.yyyy HH:mm:ss} · {(SettingsRepository.IsValidBackup(p)?"целостность подтверждена":"ОШИБКА ЦЕЛОСТНОСТИ")}";}
    private void Diagnostics_Click(object s,RoutedEventArgs e)
    {
        var lines=SystemDiagnosticsRepository.Run().Select(x=>$"{(x.Success?"[OK]":"[ОШИБКА]")} {x.Name}: {x.Details}").ToList();
        DiagnosticsBox.Text=string.Join(Environment.NewLine,lines);
        SystemDiagnosticsRepository.WriteEvent(lines.Any(x=>x.StartsWith("[ОШИБКА]"))?"WARN":"INFO","Diagnostics","Выполнена ручная диагностика.");
    }
    private void Close_Click(object s,RoutedEventArgs e)
    {
        if (_settingsDirty || LoyaltySettings.IsDirty)
        {
            var choice=MessageBox.Show("Есть несохранённые изменения. Сохранить настройки перед закрытием окна?","Несохранённые настройки",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning);
            if(choice==MessageBoxResult.Cancel)return;
            if(choice==MessageBoxResult.Yes)
            {
                if(_settingsDirty&&!TrySaveSettings(showSuccess:false))return;
                if(LoyaltySettings.IsDirty&&!LoyaltySettings.TrySave(showStatus:false))return;
            }
        }
        Close();
    }

    private void CloseApplication_Click(object s,RoutedEventArgs e)
    {
        if (_settingsDirty || LoyaltySettings.IsDirty)
        {
            var choice=MessageBox.Show("Есть несохранённые изменения. Сохранить настройки перед выходом?","Несохранённые настройки",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning);
            if(choice==MessageBoxResult.Cancel)return;
            if(choice==MessageBoxResult.Yes)
            {
                if(_settingsDirty&&!TrySaveSettings(showSuccess:false))return;
                if(LoyaltySettings.IsDirty&&!LoyaltySettings.TrySave(showStatus:false))return;
            }
        }
        if(MessageBox.Show("Вы действительно хотите закрыть программу?","Завершение работы",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes)
            Application.Current.Shutdown();
    }

    private void AttachDirtyTracking()
    {
        VenueNameBox.TextChanged+=MarkSettingsDirty;
        LogoPathBox.TextChanged+=MarkSettingsDirty;
        BackgroundPathBox.TextChanged+=MarkSettingsDirty;
        FontSizeBox.SelectionChanged+=MarkSettingsDirty;
        ScaleBox.SelectionChanged+=MarkSettingsDirty;
        SoundsCheck.Checked+=MarkSettingsDirty;
        SoundsCheck.Unchecked+=MarkSettingsDirty;
        VolumeSlider.ValueChanged+=(_,_)=>MarkSettingsDirty();
        HotkeyNewBox.TextChanged+=MarkSettingsDirty;
        HotkeyCalendarBox.TextChanged+=MarkSettingsDirty;
        HotkeyOrdersBox.TextChanged+=MarkSettingsDirty;
        HotkeyPaymentBox.TextChanged+=MarkSettingsDirty;
        NotifyNewCheck.Checked+=MarkSettingsDirty;
        NotifyNewCheck.Unchecked+=MarkSettingsDirty;
        NotifyBeforeCheck.Checked+=MarkSettingsDirty;
        NotifyBeforeCheck.Unchecked+=MarkSettingsDirty;
        NotifyDueCheck.Checked+=MarkSettingsDirty;
        NotifyDueCheck.Unchecked+=MarkSettingsDirty;
        NotifyBeforeMinutesBox.TextChanged+=MarkSettingsDirty;
        NotifyRepeatMinutesBox.TextChanged+=MarkSettingsDirty;
        AutoBackupCheck.Checked+=MarkSettingsDirty;
        AutoBackupCheck.Unchecked+=MarkSettingsDirty;
    }

    private void MarkSettingsDirty(object? sender=null,RoutedEventArgs? e=null)
    {
        _settingsDirty=true;
        StatusText.Text="Есть несохранённые изменения";
    }

    private void DeliverySettings_StatusChanged(object? sender, FeniksBagan.Views.Settings.DeliverySettingsStatusEventArgs e)
    { StatusText.Text = e.IsSuccess ? e.Message : "Ошибка сохранения: " + e.Message; }

    private void AdminMenu_StatusChanged(object? sender, FeniksBagan.Views.Settings.AdminMenuStatusEventArgs e)
    { StatusText.Text = e.IsSuccess ? e.Message : "Ошибка сохранения: " + e.Message; }

    private void MenuImport_StatusChanged(object? sender, FeniksBagan.Views.Settings.MenuImportStatusEventArgs e)
    { StatusText.Text = e.IsSuccess ? e.Message : "Ошибка импорта: " + e.Message; }

    private void LoyaltySettings_StatusChanged(object? sender, LoyaltyStatusEventArgs e)
    { StatusText.Text = e.IsSuccess ? e.Message : "Ошибка лояльности: " + e.Message; }

    private void LoyaltySettings_DirtyChanged(object? sender, EventArgs e)
    {
        StatusText.Text = LoyaltySettings.IsDirty ? "Есть несохранённые параметры лояльности" : "Параметры лояльности сохранены";
    }

    private void Category_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSwitchingNavigation) return;
        if (CategoryList.SelectedItem is not ListBoxItem item || item.Tag is not string category) return;
        if (_currentSubsection == "Loyalty" && LoyaltySettings.IsDirty && category != _currentCategory)
        {
            var choice=MessageBox.Show("Параметры лояльности не сохранены. Сохранить перед переходом?","Несохранённые параметры",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning);
            if(choice==MessageBoxResult.Cancel){RevertCategorySelection();return;}
            if(choice==MessageBoxResult.Yes&&!LoyaltySettings.TrySave(showStatus:false)){RevertCategorySelection();return;}
        }
        _currentCategory = category;
        SubsectionList.Items.Clear();
        var subsections = category switch
        {
            "System" => new[] { ("Общие настройки", "General"), ("Резервные копии", "Backup"), ("Диагностика", "Diagnostics"), ("Сотрудники и доступ", "Staff") },
            "Menu" => new[] { ("Категории", "MenuCategories"), ("Блюда", "MenuDishes"), ("Модификаторы", "MenuModifiers"), ("Импорт Excel", "MenuImport") },
            "Guests" => new[] { ("Гости", "Guests"), ("Система лояльности", "Loyalty") },
            "Delivery" => new[] { ("Тарифы доставки", "DeliveryTariffs") },
            "Printing" => new[] { ("Кухонный чек", "KitchenReceipt"), ("Гостевой чек", "ClientReceipt") },
            "Fiscal" => new[] { ("Фискализация и АТОЛ", "Fiscal"), ("Диагностика кассы", "CashDiagnostics") },
            _ => Array.Empty<(string, string)>()
        };
        foreach (var subsection in subsections)
            SubsectionList.Items.Add(new ListBoxItem { Content = subsection.Item1, Tag = subsection.Item2 });
        if (SubsectionList.Items.Count > 0) SubsectionList.SelectedIndex = 0;
    }

    private void Subsection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSwitchingNavigation) return;
        if (SubsectionList.SelectedItem is not ListBoxItem item || item.Tag is not string section) return;
        if (_currentSubsection == "Loyalty" && section != "Loyalty" && LoyaltySettings.IsDirty)
        {
            var choice=MessageBox.Show("Параметры лояльности не сохранены. Сохранить перед переходом?","Несохранённые параметры",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning);
            if(choice==MessageBoxResult.Cancel){RevertSubsectionSelection("Loyalty");return;}
            if(choice==MessageBoxResult.Yes&&!LoyaltySettings.TrySave(showStatus:false)){RevertSubsectionSelection("Loyalty");return;}
        }
        ShowSection(section);
    }

    private void RevertCategorySelection()
    {
        _isSwitchingNavigation=true;
        foreach(ListBoxItem candidate in CategoryList.Items)
            if((string?)candidate.Tag==_currentCategory){CategoryList.SelectedItem=candidate;break;}
        _isSwitchingNavigation=false;
    }

    private void RevertSubsectionSelection(string section)
    {
        _isSwitchingNavigation=true;
        foreach(ListBoxItem candidate in SubsectionList.Items)
            if((string?)candidate.Tag==section){SubsectionList.SelectedItem=candidate;break;}
        _isSwitchingNavigation=false;
    }

    private void ShowSection(string section)
    {
        _currentSubsection = section;
        SectionGeneral.Visibility = section == "General" ? Visibility.Visible : Visibility.Collapsed;
        SectionAdminMenu.Visibility = section is "MenuCategories" or "MenuDishes" or "MenuModifiers" ? Visibility.Visible : Visibility.Collapsed;
        SectionMenuImport.Visibility = section == "MenuImport" ? Visibility.Visible : Visibility.Collapsed;
        SectionDelivery.Visibility = section == "DeliveryTariffs" ? Visibility.Visible : Visibility.Collapsed;
        SectionBackup.Visibility = section == "Backup" ? Visibility.Visible : Visibility.Collapsed;
        SectionDiagnostics.Visibility = section == "Diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        SectionGuests.Visibility = section == "Guests" ? Visibility.Visible : Visibility.Collapsed;
        SectionLoyalty.Visibility = section == "Loyalty" ? Visibility.Visible : Visibility.Collapsed;
        SectionPrinting.Visibility = section is "KitchenReceipt" or "ClientReceipt" ? Visibility.Visible : Visibility.Collapsed;
        if (section is "KitchenReceipt" or "ClientReceipt") PrinterSettings.ShowReceiptSection(section);
        SectionFiscal.Visibility = section is "Fiscal" or "CashDiagnostics" ? Visibility.Visible : Visibility.Collapsed;
        SectionStaff.Visibility = section == "Staff" ? Visibility.Visible : Visibility.Collapsed;

        if (section is "MenuCategories" or "MenuDishes" or "MenuModifiers")
            AdminMenu.MenuTabs.SelectedIndex = section switch { "MenuDishes" => 1, "MenuModifiers" => 2, _ => 0 };

        (SectionTitleText.Text, SectionDescriptionText.Text) = section switch
        {
            "General" => ("Системные · Общие настройки", "Параметры заведения, оформления, звуков и уведомлений."),
            "MenuCategories" => ("Меню · Категории", "Категории меню и фотографические карточки."),
            "MenuDishes" => ("Меню · Блюда", "Цены, вес, фотографии и архивирование блюд."),
            "MenuModifiers" => ("Меню · Модификаторы", "Общий каталог и назначение модификаторов блюдам."),
            "MenuImport" => ("Меню · Импорт Excel", "Проверка и транзакционный импорт XLSX-файла."),
            "DeliveryTariffs" => ("Доставка · Тарифы", "Тариф по Багану и тарифы деревень."),
            "Guests" => ("Гости и лояльность · Гости", "Карточки и адреса гостей."),
            "Loyalty" => ("Гости и лояльность · Система лояльности", "Навигационный раздел. Бизнес-логика скидок не изменяется."),
            "Printers" => ("Печать и оборудование · Принтеры", "Настройки принтеров."),
            "Equipment" => ("Печать и оборудование · Оборудование", "Оборудование и подключённые устройства."),
            "Fiscal" => ("Касса и фискализация · Фискализация", "Информационный и диагностический раздел АТОЛ."),
            "CashDiagnostics" => ("Касса и фискализация · Диагностика кассы", "Локальная диагностика без изменения финансовых операций."),
            "Backup" => ("Системные · Резервные копии", "Создание и восстановление копий базы данных."),
            "Diagnostics" => ("Системные · Диагностика", "Проверка локальной системы и журналов."),
            "Staff" => ("Системные · Сотрудники и доступ", "Защищённое управление персоналом и сменами."),
            _ => ("Общие настройки", "Параметры заведения и системы.")
        };
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {

    }
}
