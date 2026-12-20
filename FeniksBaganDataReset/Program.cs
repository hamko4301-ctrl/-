using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;

namespace FeniksBaganDataReset;

public sealed class ResetWindow : Window
{
    private readonly TextBox _name = Field();
    private readonly TextBox _login = Field();
    private readonly PasswordBox _password = new() { Margin = new Thickness(0, 5, 0, 12), Padding = new Thickness(10), FontSize = 16, MinHeight = 42 };
    private readonly PasswordBox _confirmPassword = new() { Margin = new Thickness(0, 5, 0, 12), Padding = new Thickness(10), FontSize = 16, MinHeight = 42 };
    private readonly TextBox _confirmation = Field();
    private readonly TextBlock _status = new() { Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _reset = new() { Content = "ПОЛНЫЙ СБРОС И СОЗДАНИЕ АДМИНИСТРАТОРА", Height = 54, FontSize = 15, FontWeight = FontWeights.Bold, Background = new SolidColorBrush(Color.FromRgb(155, 32, 48)), Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12) };
    private readonly string _dbPath = ResolveDatabasePath();

    public ResetWindow()
    {
        Title = "Феникс-Баган — сброс данных и восстановление администратора";
        Width = 760; Height = 900; MinWidth = 680; MinHeight = 780;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(17, 19, 23));
        Foreground = Brushes.White;
        var panel = new StackPanel { Margin = new Thickness(34), MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = "PHOENIX / DATA RESET  ·  By Hamko", FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(220, 65, 78)), FontWeight = FontWeights.Bold });
        panel.Children.Add(new TextBlock { Text = "Сброс базы данных", FontSize = 30, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 12) });
        panel.Children.Add(new TextBlock { Text = "Утилита восстановления доступа к Феникс-Баган. Выполняйте операцию только если действительно хотите начать работу с чистой базой.", FontSize = 15, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gainsboro, Margin = new Thickness(0, 0, 0, 18) });
        var warning = new Border { Background = new SolidColorBrush(Color.FromRgb(55, 27, 31)), BorderBrush = new SolidColorBrush(Color.FromRgb(170, 48, 61)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 18) };
        warning.Child = new TextBlock { Text = "ВНИМАНИЕ: будут удалены все заказы, гости, меню, платежи, возвраты, смены, сотрудники, настройки, фискальные записи и старый администратор. Перед сбросом утилита создаст отдельную резервную копию базы. Резервная копия не удаляется автоматически.", TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        panel.Children.Add(warning);
        panel.Children.Add(Label("Файл базы данных"));
        panel.Children.Add(new TextBlock { Text = _dbPath, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 4, 0, 14) });
        panel.Children.Add(Label("Новый администратор"));
        panel.Children.Add(Label("Отображаемое имя")); panel.Children.Add(_name);
        panel.Children.Add(Label("Логин (не менее 3 символов)")); panel.Children.Add(_login);
        panel.Children.Add(Label("Новый пароль (не менее 12 символов)")); panel.Children.Add(_password);
        panel.Children.Add(Label("Повторите пароль")); panel.Children.Add(_confirmPassword);
        panel.Children.Add(Label("Для подтверждения введите: СБРОСИТЬ ВСЁ"));
        panel.Children.Add(_confirmation);
        panel.Children.Add(_reset);
        panel.Children.Add(_status);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        _reset.Click += Reset_Click;
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var name = _name.Text.Trim(); var login = _login.Text.Trim(); var password = _password.Password;
        if (name.Length < 2 || login.Length < 3) { SetStatus("Укажите имя (не менее 2 символов) и логин (не менее 3 символов).", true); return; }
        if (password.Length < 12) { SetStatus("Пароль должен содержать не менее 12 символов.", true); return; }
        if (password != _confirmPassword.Password) { SetStatus("Пароли не совпадают.", true); return; }
        if (_confirmation.Text.Trim() != "СБРОСИТЬ ВСЁ") { SetStatus("Текст подтверждения введён неверно. Данные не изменены.", true); return; }
        if (Process.GetProcessesByName("FeniksBagan").Length > 0) { SetStatus("Сначала полностью закройте Феникс-Баган. Сброс не выполнен.", true); return; }
        var result = MessageBox.Show("Это удалит все рабочие данные и старого администратора. Резервная копия будет создана автоматически. Продолжить?", "Подтверждение полного сброса", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;

        _reset.IsEnabled = false;
        try
        {
            var backup = await Task.Run(() => ResetDatabase(_dbPath, name, login, password));
            SetStatus("Готово. Создана новая база и новый администратор. Резервная копия старой базы: " + backup + ". Запустите Феникс-Баган и войдите под новым логином.", false);
            MessageBox.Show("Новая база создана, новый администратор зарегистрирован.\n\nРезервная копия:\n" + backup, "Феникс-Баган", MessageBoxButton.OK, MessageBoxImage.Information);
            _reset.Content = "СБРОС ВЫПОЛНЕН";
        }
        catch (Exception ex) { SetStatus("Сброс не завершён: " + ex.Message + " Если резервная копия уже создана, она сохранена отдельно.", true); _reset.IsEnabled = true; }
    }

    private static string ResetDatabase(string dbPath, string name, string login, string password)
    {
        var directory = Path.GetDirectoryName(dbPath) ?? throw new InvalidOperationException("Не удалось определить папку базы данных.");
        Directory.CreateDirectory(directory);
        var backupDirectory = Path.Combine(directory, "ResetBackups");
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory, "feniksbagan-before-reset-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".db");
        var tempPath = dbPath + ".reset-" + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            // Сначала делаем резервную копию. Исходная база до полной проверки новой не меняется.
            if (File.Exists(dbPath))
            {
                using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString()))
                {
                    source.Open();
                    using (var checkpoint = source.CreateCommand()) { checkpoint.CommandText = "PRAGMA wal_checkpoint(FULL);"; checkpoint.ExecuteNonQuery(); }
                    using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString());
                    destination.Open();
                    source.BackupDatabase(destination);
                }
                if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
                    throw new IOException("Резервная копия не создана или пуста. Исходная база не изменялась.");
            }

            var (salt, hash) = HashPassword(password);
            using (var fresh = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tempPath, Pooling = false, ForeignKeys = true }.ToString()))
            {
                fresh.Open();
                using var transaction = fresh.BeginTransaction();
                using var command = fresh.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = @"CREATE TABLE Users(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, DisplayName TEXT NOT NULL,
 Login TEXT NOT NULL COLLATE NOCASE UNIQUE,
 Role TEXT NOT NULL CHECK(Role IN ('Administrator','Cashier','Cook')),
 CredentialSalt TEXT NOT NULL, CredentialHash TEXT NOT NULL,
 IsActive INTEGER NOT NULL DEFAULT 1, CreatedAt TEXT NOT NULL);
INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
VALUES($name,$login,'Administrator',$salt,$hash,1,$created);";
                command.Parameters.AddWithValue("$name", name);
                command.Parameters.AddWithValue("$login", login);
                command.Parameters.AddWithValue("$salt", salt);
                command.Parameters.AddWithValue("$hash", hash);
                command.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O"));
                command.ExecuteNonQuery();
                transaction.Commit();

                using var verify = fresh.CreateCommand();
                verify.CommandText = "PRAGMA quick_check;";
                if (!string.Equals(Convert.ToString(verify.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Проверка новой базы не пройдена. Исходная база не изменялась.");
                using var adminCheck = fresh.CreateCommand();
                adminCheck.CommandText = "SELECT COUNT(*) FROM Users WHERE Login=$login AND Role='Administrator' AND IsActive=1;";
                adminCheck.Parameters.AddWithValue("$login", login);
                if (Convert.ToInt64(adminCheck.ExecuteScalar()) != 1)
                    throw new IOException("Новый администратор не прошёл проверку. Исходная база не изменялась.");
            }

            SqliteConnection.ClearAllPools();
            // После проверки готовый файл подменяет исходный одним файловым действием.
            if (File.Exists(dbPath))
            {
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var sidecar = dbPath + suffix;
                    if (File.Exists(sidecar)) File.Delete(sidecar);
                }
                File.Replace(tempPath, dbPath, null);
            }
            else
            {
                File.Move(tempPath, dbPath);
            }

            return File.Exists(backupPath) ? backupPath : "Старая база отсутствовала; создана новая база.";
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(tempPath + "-wal")) File.Delete(tempPath + "-wal");
            if (File.Exists(tempPath + "-shm")) File.Delete(tempPath + "-shm");
        }
    }

    private static (string Salt, string Hash) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    private static string ResolveDatabasePath()
    {
        var overridePath = Environment.GetEnvironmentVariable("FENIKSBAGAN_DB_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath)) return Path.GetFullPath(overridePath);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "feniksbagan.db");
    }

    private static TextBox Field() => new() { Margin = new Thickness(0, 5, 0, 12), Padding = new Thickness(10), FontSize = 16, MinHeight = 42, Background = new SolidColorBrush(Color.FromRgb(32, 35, 40)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(90, 94, 102)) };
    private static TextBlock Label(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 5, 0, 0) };
    private void SetStatus(string message, bool error) => _status.Text = message;
}

public static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new ResetWindow());
    }
}