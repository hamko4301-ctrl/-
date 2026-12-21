using System.IO;
using System.Windows;
using System.Windows.Threading;
using FeniksBagan.Data;
using FeniksBagan.Views;
namespace FeniksBagan;
public partial class App : Application
{
    private AutomaticBackupService? _backupService;
    private AtolNativeFiscalProvider? _atolFiscalProvider;
    internal AtolNativeFiscalProvider? AtolFiscalProvider => _atolFiscalProvider;
    private SplashWindow? _startupSplash;

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            SystemDiagnosticsRepository.WriteEvent("FATAL", "AppDomain", "Необработанное исключение", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            SystemDiagnosticsRepository.WriteEvent("ERROR", "TaskScheduler", "Необработанная ошибка фоновой задачи", args.Exception);
            args.SetObserved();
        };

#if DEBUG
        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_ATOL_PROVIDER_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var result = AtolWebRequestsFiscalProviderSmokeTest.Run();
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "feniksbagan-atol-provider-smoke-result.txt"),
                (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Report);
            Shutdown(result.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_ATOL_NATIVE_PROVIDER_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var result = AtolNativeFiscalProviderSmokeTest.Run();
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "feniksbagan-atol-native-provider-smoke-result.txt"),
                (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Report);
            Shutdown(result.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_FISCAL_SHIFT_RECONCILIATION_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var result = FiscalShiftReconciliationSmokeTest.Run();
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "feniksbagan-fiscal-shift-reconciliation-smoke-result.txt"),
                (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Report);
            Shutdown(result.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_FISCAL_CORE_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var resultPath = Path.Combine(Path.GetTempPath(), "feniksbagan-fiscal-core-smoke-result.txt");
            try
            {
                var result = FiscalCoreSmokeTest.Run();
                File.WriteAllText(resultPath, (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Report);
                Shutdown(result.Success ? 0 : -1);
            }
            catch (Exception ex)
            {
                File.WriteAllText(resultPath, "FAIL: FiscalCoreSmokeTest.Run threw an exception." +
                    Environment.NewLine + ex);
                Shutdown(-1);
            }
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_SHIFT_CASH_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var result = ShiftCashSmokeTest.Run();
            var resultPath = Path.Combine(Path.GetTempPath(), "feniksbagan-shift-cash-smoke-result.txt");
            File.WriteAllText(resultPath, (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Report);
            Shutdown(result.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_FISCAL_SHIFT_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "FeniksBaganFiscalShiftSmokeTest");
            Directory.CreateDirectory(tempDirectory);
            var dbPath = Path.Combine(tempDirectory, "fiscal-shift-smoke.db");
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            var fiscalResult = FiscalShiftSmokeTest.Run();
            File.WriteAllText(Path.Combine(tempDirectory, "fiscal-shift-smoke-result.txt"),
                (fiscalResult.Success ? "PASS" : "FAIL") + Environment.NewLine + fiscalResult.Report);
            Shutdown(fiscalResult.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_REPORTING_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "FeniksBaganReportingSmokeTest");
            Directory.CreateDirectory(tempDirectory);
            var dbPath = Path.Combine(tempDirectory, "reporting-smoke.db");
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            var reportingResult = ReportingSmokeTest.Run();
            File.WriteAllText(Path.Combine(tempDirectory, "reporting-smoke-result.txt"),
                (reportingResult.Success ? "PASS" : "FAIL") + Environment.NewLine + reportingResult.Report);
            Shutdown(reportingResult.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_REFUND_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "FeniksBaganRefundSmokeTest");
            Directory.CreateDirectory(tempDirectory);
            var dbPath = Path.Combine(tempDirectory, "refund-smoke.db");
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            var refundResult = RefundAtomicitySmokeTest.Run();
            File.WriteAllText(Path.Combine(tempDirectory, "refund-smoke-result.txt"),
                (refundResult.Success ? "PASS" : "FAIL") + Environment.NewLine + refundResult.Report);
            Shutdown(refundResult.Success ? 0 : -1);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FENIKSBAGAN_PAYMENT_SMOKE_TEST"), "1", StringComparison.Ordinal))
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "FeniksBaganPaymentSmokeTest");
            Directory.CreateDirectory(tempDirectory);
            var dbPath = Path.Combine(tempDirectory, "payment-smoke.db");
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            var result = PaymentAtomicitySmokeTest.Run();
            File.WriteAllText(Path.Combine(tempDirectory, "payment-smoke-result.txt"),
                (result.Success ? "PASS" : "FAIL") + Environment.NewLine + result.Message);
            Shutdown(result.Success ? 0 : -1);
            return;
        }
#endif

        var firstLaunchMarker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "first-launch-completed.flag");
        bool isFirstLaunch = !File.Exists(firstLaunchMarker);

        try
        {
            if (isFirstLaunch)
            {
                _startupSplash = new SplashWindow();
                _startupSplash.Show();
                await Task.Delay(1400);
            }

            Database.Initialize();
            _atolFiscalProvider = AtolNativeFiscalProvider.TryCreateFromSettings();
            FiscalOperationCoordinator.ConfigureProductionProvider(_atolFiscalProvider);
            if (_atolFiscalProvider is not null)
            {
                // Read-only startup probe: query device readiness and fiscal shift state.
                // This does not open/close a shift or create a fiscal document.
                var atolStatus = _atolFiscalProvider.GetShiftStatus();
                SystemDiagnosticsRepository.WriteEvent(
                    atolStatus.IsAvailable && string.IsNullOrWhiteSpace(atolStatus.Error) ? "INFO" : "WARN",
                    "ATOL Native API",
                    AtolNativeFiscalProvider.InitializationDiagnostic + " " +
                    AtolNativeFiscalProvider.ConnectionDiagnostic);
            }
            FiscalOperationCoordinator.RecoverAtStartup();
            SystemDiagnosticsRepository.WriteEvent("INFO", "Startup", "Приложение запускается; миграция БД выполнена.");
            _backupService = new AutomaticBackupService();
            var startupIssues = SystemDiagnosticsRepository.Run().Where(x => !x.Success).ToList();
            if (startupIssues.Count > 0)
                MessageBox.Show(string.Join("\n", startupIssues.Select(x => x.Name + ": " + x.Details)) +
                    "\n\nПроверьте раздел «Общие настройки → Диагностика». Операции, безопасность которых не подтверждена, следует отложить.",
                    "Проверка системы", MessageBoxButton.OK, MessageBoxImage.Warning);
            var printerWarnings = ReceiptPrintingRepository.GetStartupWarnings();
            if (printerWarnings.Count > 0)
                MessageBox.Show(string.Join("\n", printerWarnings) + "\n\nЗаказы и платежи можно продолжать оформлять. Печать можно настроить позже.",
                    "Проверка принтеров", MessageBoxButton.OK, MessageBoxImage.Warning);
            Window w = UserRepository.HasAdministrator() ? new LoginWindow() : new FirstRunWindow();
            MainWindow = w; w.Show();
            if (isFirstLaunch)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(firstLaunchMarker)!);
                File.WriteAllText(firstLaunchMarker, DateTimeOffset.UtcNow.ToString("O"));
            }
            _startupSplash?.Close();
            _startupSplash = null;
        }
        catch (Exception ex)
        {
            _startupSplash?.Close();
            _startupSplash = null;
            SystemDiagnosticsRepository.WriteEvent("FATAL", "Startup", "Не удалось безопасно запустить приложение", ex);
            MessageBox.Show("Не удалось безопасно открыть базу данных. Программа не будет запускаться, чтобы не повредить данные.\n\n" + ex.Message +
                "\n\nПроверьте резервные копии и журнал диагностики.", "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        SystemDiagnosticsRepository.WriteEvent("ERROR", "WPF", "Необработанная ошибка интерфейса", e.Exception);
        MessageBox.Show("Произошла ошибка интерфейса. Подробности записаны в системный журнал.\n" + e.Exception.Message,
            "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _backupService?.Dispose();
        _atolFiscalProvider?.Dispose();
        SystemDiagnosticsRepository.WriteEvent("INFO", "Shutdown", "Приложение завершает работу.");
        base.OnExit(e);
    }
}
