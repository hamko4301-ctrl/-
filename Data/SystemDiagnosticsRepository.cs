using Microsoft.Data.Sqlite;
using System.IO;
using System.Text;

namespace FeniksBagan.Data;

public sealed record DiagnosticItem(string Name, bool Success, string Details);

public static class SystemDiagnosticsRepository
{
    public static string LogDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "Logs");
    public static string LogPath => Path.Combine(LogDirectory, $"system-{DateTime.Now:yyyy-MM}.log");

    public static void WriteEvent(string level, string source, string message, Exception? exception = null)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var line = $"{DateTimeOffset.Now:O}\t{level}\t{Sanitize(source)}\t{Sanitize(message)}" +
                       (exception is null ? "" : "\t" + Sanitize(exception.ToString()));
            File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { /* Logging must never interrupt POS operations. */ }
    }

    public static IReadOnlyList<DiagnosticItem> Run()
    {
        var result = new List<DiagnosticItem>();
        try
        {
            using var db = new SqliteConnection(Database.ConnectionString);
            db.Open();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "PRAGMA integrity_check;";
                var integrity = Convert.ToString(q.ExecuteScalar()) ?? "нет ответа";
                result.Add(new("Целостность SQLite", integrity.Equals("ok", StringComparison.OrdinalIgnoreCase), integrity));
            }
            using (var q = db.CreateCommand())
            {
                q.CommandText = "PRAGMA foreign_key_check;";
                using var reader = q.ExecuteReader();
                var violations = 0;
                while (reader.Read()) violations++;
                result.Add(new("Внешние ключи", violations == 0, violations == 0 ? "Нарушений нет" : $"Нарушений: {violations}"));
            }
            using (var q = db.CreateCommand())
            {
                q.CommandText = "PRAGMA quick_check;";
                var quick = Convert.ToString(q.ExecuteScalar()) ?? "нет ответа";
                result.Add(new("Быстрая проверка SQLite", quick.Equals("ok", StringComparison.OrdinalIgnoreCase), quick));
            }
            result.Add(new("База данных", true, new SqliteConnectionStringBuilder(Database.ConnectionString).DataSource));
        }
        catch (Exception ex)
        {
            result.Add(new("База данных", false, ex.Message));
            WriteEvent("ERROR", "Diagnostics", "Ошибка проверки базы данных", ex);
        }

        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan");
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
            result.Add(new("Доступ к папке данных", true, dir));
        }
        catch (Exception ex) { result.Add(new("Доступ к папке данных", false, ex.Message)); }

        try
        {
            var latest = SettingsRepository.LatestBackup();
            result.Add(new("Последняя резервная копия", latest is not null && SettingsRepository.IsValidBackup(latest),
                latest is null ? "Копии отсутствуют" : Path.GetFileName(latest) + (SettingsRepository.IsValidBackup(latest) ? " · целостна" : " · повреждена")));
        }
        catch (Exception ex) { result.Add(new("Последняя резервная копия", false, ex.Message)); }

        var atolInitialization = AtolNativeFiscalProvider.InitializationDiagnostic;
        var atolConnection = AtolNativeFiscalProvider.ConnectionDiagnostic;
        var atolConnected = atolConnection.StartsWith("USB: СВЯЗЬ УСТАНОВЛЕНА", StringComparison.Ordinal);
        result.Add(new("АТОЛ Native API · USB и состояние смены", atolConnected, atolInitialization + " " + atolConnection));

        // This is a read-only pipeline check: queryData status + validateJson of
        // getDeviceStatus. It deliberately does not execute processJson or create a receipt.
        var nativeProvider = (System.Windows.Application.Current as App)?.AtolFiscalProvider;
        if (nativeProvider is null)
        {
            result.Add(new("АТОЛ Native API · готовность фискального обмена", false,
                "Native API провайдер не активен. Проверьте настройки ККТ и перезапустите программу."));
        }
        else
        {
            try
            {
                var pipeline = nativeProvider.RunReadOnlyFiscalDiagnostics();
                result.Add(new("АТОЛ Native API · готовность фискального обмена", pipeline.Success, pipeline.Details));
            }
            catch (Exception ex)
            {
                result.Add(new("АТОЛ Native API · готовность фискального обмена", false,
                    ex.GetType().Name + ": " + ex.Message));
            }
        }

        // WebRequests is a separate HTTP service. Probe only its read-only
        // serverInfo/device endpoints; never send a fiscal JSON task here.
        try
        {
            var settings = SettingsRepository.GetAll();
            var webRequestsEnabled = settings.TryGetValue("AtolFiscalProviderEnabled", out var enabled) && enabled == "1";
            if (!webRequestsEnabled)
            {
                result.Add(new("АТОЛ WebRequests · HTTP", true, "Провайдер WebRequests не включён; проверка пропущена."));
            }
            else
            {
                using var webRequests = AtolWebRequestsFiscalProvider.TryCreateFromSettings();
                if (webRequests is null)
                    result.Add(new("АТОЛ WebRequests · HTTP", false, "Провайдер включён, но конфигурация WebRequests неполная или недоступна."));
                else
                {
                    var available = webRequests.IsAvailable;
                    result.Add(new("АТОЛ WebRequests · HTTP", available,
                        available ? "Служба serverInfo и выбранный Device ID отвечают." :
                        "Не удалось получить успешный ответ от serverInfo или выбранного Device ID. JSON-валидация и фискальные команды не выполнялись."));
                }
            }
        }
        catch (Exception ex)
        {
            result.Add(new("АТОЛ WebRequests · HTTP", false, ex.GetType().Name + ": " + ex.Message));
        }

        var printerWarnings = ReceiptPrintingRepository.GetStartupWarnings();
        result.Add(new("Принтеры", printerWarnings.Count == 0, printerWarnings.Count == 0 ? "Ошибок конфигурации не обнаружено" : string.Join("; ", printerWarnings)));
        result.Add(new("Журнал событий", true, LogPath));
        result.Add(new("Операционная система", true, Environment.OSVersion.ToString()));
        result.Add(new("Среда .NET", true, Environment.Version.ToString()));
        return result;
    }

    private static string Sanitize(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
}

public sealed class AutomaticBackupService : IDisposable
{
    private readonly System.Threading.Timer _timer;
    private int _running;

    public AutomaticBackupService()
    {
        _timer = new System.Threading.Timer(_ => TryBackup(), null, TimeSpan.FromSeconds(20), TimeSpan.FromHours(1));
    }

    private void TryBackup()
    {
        if (Interlocked.Exchange(ref _running, 1) != 0) return;
        try
        {
            var settings = SettingsRepository.GetAll();
            if (settings.TryGetValue("AutoBackupEnabled", out var enabled) && enabled == "0") return;
            var last = settings.TryGetValue("LastAutomaticBackupAt", out var value) && DateTimeOffset.TryParse(value, out var parsed) ? parsed : DateTimeOffset.MinValue;
            if (last.LocalDateTime.Date == DateTime.Now.Date) return;
            var path = SettingsRepository.CreateBackup();
            SettingsRepository.Save(new() { ["LastAutomaticBackupAt"] = DateTimeOffset.Now.ToString("O") });
            SystemDiagnosticsRepository.WriteEvent("INFO", "AutomaticBackup", "Резервная копия создана: " + path);
        }
        catch (Exception ex) { SystemDiagnosticsRepository.WriteEvent("ERROR", "AutomaticBackup", "Не удалось создать автоматическую копию", ex); }
        finally { Volatile.Write(ref _running, 0); }
    }

    public void Dispose() => _timer.Dispose();
}
