using System.IO;
using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FeniksBagan.Data;

public sealed record ReceiptPrinterSetting(string ReceiptType, string PrinterName, int PaperWidthMm,
    int Copies, bool IsEnabled, double FontSize, string TextAlignment, string? LogoPath);
public sealed record ReceiptPrintJob(long Id, long? OrderId, long? PaymentId, string ReceiptType,
    string Status, string PrinterName, string? ErrorMessage, DateTimeOffset CreatedAt, DateTimeOffset? PrintedAt)
{
    public string Display => $"{ReceiptType switch { "Kitchen" => "Кухонный", "Client" => "Клиентский", "Payment" => "Оплата", _ => "Тестовый" }} · {(Status == "Printed" ? "Отправлен" : "Ошибка")} · {CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}" + (string.IsNullOrWhiteSpace(ErrorMessage) ? "" : " · " + ErrorMessage);
}
public sealed record ReceiptPrintResult(bool Success, string Message);
public sealed record KitchenReceiptLayout(double DishNameFontSize, double QuantityFontSize, double DetailsFontSize, bool FrameEnabled, double CardSpacing);
public sealed record ClientReceiptLayout(
    string VenueName, string VenueAddress, string QrPath, string ThankYou, string ElementOrder,
    double TitleFontSize, double ItemFontSize, double LineSpacing, double PagePadding,
    bool ShowLogo, bool ShowVenueName, bool ShowTitle, bool ShowGuest, bool ShowPickup,
    bool ShowItems, bool ShowTotal, bool ShowPrepayment, bool ShowBalance, bool ShowQr, bool ShowAddress, bool ShowThanks);

/// <summary>Настройки и журнал печати. Ошибка печати никогда не отменяет заказ или платёж.</summary>
public static class ReceiptPrintingRepository
{
    public const string DefaultClientQrUrl = "https://max.ru/join/n2DB9iTQIkjvRYmXO4qGoaM1vH8NUS6qC0mRLr9heJQ";
    // High-contrast 1-bit Phoenix mark optimized for 203 dpi thermal printing.
    private const string ThermalReceiptLogoBase64 = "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";
    private static void EnsureThermalReceiptDefaults()
    {
        var settings = SettingsRepository.GetAll();
        if (!settings.TryGetValue("ReceiptLayoutProfile", out var profile) || profile != "sam4s-80mm-v4")
        {
            // One-time migration to the only supported order-receipt layouts.
            // This replaces earlier layout values without touching transactions or print history.
            SettingsRepository.Save(new Dictionary<string, string>
            {
            ["ReceiptLayoutProfile"] = "sam4s-80mm-v4",
            ["KitchenDishNameFontSize"] = "26", ["KitchenQuantityFontSize"] = "34",
            ["KitchenDetailsFontSize"] = "11", ["KitchenFrameEnabled"] = "0", ["KitchenCardSpacing"] = "3",
            ["ClientVenueName"] = "ФЕНИКС-БАГАН", ["ClientThankYou"] = "Спасибо за заказ!",
            ["ClientElementOrder"] = "Logo,VenueName,Title,Guest,Pickup,Items,Finance,Qr,Address,Thanks",
            ["ClientTitleFontSize"] = "22", ["ClientItemFontSize"] = "12",
            ["ClientLineSpacing"] = "2", ["ClientPagePadding"] = "4",
            ["ClientShowLogo"] = "1", ["ClientShowVenueName"] = "1", ["ClientShowTitle"] = "1",
            ["ClientShowGuest"] = "1", ["ClientShowPickup"] = "1", ["ClientShowItems"] = "1",
            ["ClientShowTotal"] = "1", ["ClientShowPrepayment"] = "1", ["ClientShowBalance"] = "1",
            ["ClientShowQr"] = "1", ["ClientShowAddress"] = "0", ["ClientShowThanks"] = "1"
            });
        }

        // Normalize the persisted printer settings on every startup, including
        // installations that already have the current layout profile. to the single approved
        // 80 mm, left-aligned roll format. Keep each receipt's enabled/copy
        // settings and preserve the print-job history.
        var preferredPrinter = GetInstalledPrinters().FirstOrDefault(name =>
            name.Contains("SAM4S GIANT-100", StringComparison.OrdinalIgnoreCase));
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE ReceiptPrinterSettings
SET PaperWidthMm=80, TextAlignment='Left',
    PrinterName=CASE WHEN $printer IS NOT NULL AND $printer<>'' THEN $printer ELSE PrinterName END
WHERE ReceiptType IN ('Kitchen','Client');";
        command.Parameters.AddWithValue("$printer", (object?)preferredPrinter ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public static KitchenReceiptLayout GetKitchenLayout()
    {
        EnsureThermalReceiptDefaults();
        var settings = SettingsRepository.GetAll();
        static double ReadDouble(Dictionary<string, string> values, string key, double fallback) =>
            values.TryGetValue(key, out var raw) && double.TryParse(raw, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        return new KitchenReceiptLayout(
            Math.Clamp(ReadDouble(settings, "KitchenDishNameFontSize", 26), 17, 30),
            Math.Clamp(ReadDouble(settings, "KitchenQuantityFontSize", 34), 22, 38),
            Math.Clamp(ReadDouble(settings, "KitchenDetailsFontSize", 11), 8, 16),
            false,
            Math.Clamp(ReadDouble(settings, "KitchenCardSpacing", 3), 0, 12));
    }

    public static ClientReceiptLayout GetClientLayout()
    {
        EnsureThermalReceiptDefaults();
        var s = SettingsRepository.GetAll();
        string Read(string key, string fallback) => s.TryGetValue(key, out var value) ? value : fallback;
        bool Flag(string key, bool fallback = true) => s.TryGetValue(key, out var value) ? value == "1" : fallback;
        return new ClientReceiptLayout(
            Read("ClientVenueName", Read("VenueName", "Феникс-Баган")),
            Read("ClientVenueAddress", ""),
            (string.IsNullOrWhiteSpace(Read("ClientQrPath", "")) ? DefaultClientQrUrl : Read("ClientQrPath", "")),
            Read("ClientThankYou", "Спасибо за ваш заказ!"),
            NormalizeClientElementOrder(Read("ClientElementOrder", "Logo,VenueName,Title,Guest,Pickup,Items,Finance,Qr,Address,Thanks")),
            double.TryParse(Read("ClientTitleFontSize", "22"), CultureInfo.InvariantCulture, out var titleFont) ? Math.Clamp(titleFont, 8, 24) : 22,
            double.TryParse(Read("ClientItemFontSize", "12"), CultureInfo.InvariantCulture, out var itemFont) ? Math.Clamp(itemFont, 7, 18) : 12,
            double.TryParse(Read("ClientLineSpacing", "2"), CultureInfo.InvariantCulture, out var lineSpacing) ? Math.Clamp(lineSpacing, 0, 10) : 2,
            double.TryParse(Read("ClientPagePadding", "4"), CultureInfo.InvariantCulture, out var pagePadding) ? Math.Clamp(pagePadding, 0, 20) : 4,
            Flag("ClientShowLogo"), Flag("ClientShowVenueName"), Flag("ClientShowTitle"), Flag("ClientShowGuest"),
            Flag("ClientShowPickup"), Flag("ClientShowItems"), Flag("ClientShowTotal"), Flag("ClientShowPrepayment"),
            Flag("ClientShowBalance"), Flag("ClientShowQr"), Flag("ClientShowAddress"), Flag("ClientShowThanks"));
    }

    private static string NormalizeClientElementOrder(string order)
    {
        var items = order.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (items.Contains("Finance", StringComparer.Ordinal))
            return string.Join(",", items.Distinct(StringComparer.Ordinal));
        var financeParts = new[] { "Total", "Prepayment", "Balance" };
        var firstFinanceIndex = items.FindIndex(x => financeParts.Contains(x, StringComparer.Ordinal));
        if (firstFinanceIndex < 0) return order;
        items.RemoveAll(x => financeParts.Contains(x, StringComparer.Ordinal));
        items.Insert(Math.Min(firstFinanceIndex, items.Count), "Finance");
        return string.Join(",", items);
    }

    public static void SaveClientLayout(AppUser actor, ClientReceiptLayout layout)
    {
        RequireAdmin(actor);
        if (layout.VenueName.Length > 120 || layout.VenueAddress.Length > 300 || layout.ThankYou.Length > 200)
            throw new ArgumentException("Текстовые поля гостевого чека слишком длинные.");
        if (layout.TitleFontSize is < 8 or > 24 || layout.ItemFontSize is < 7 or > 18 ||
            layout.LineSpacing is < 0 or > 10 || layout.PagePadding is < 0 or > 20)
            throw new ArgumentException("Проверьте размеры текста и отступы гостевого чека.");
        var allowed = new HashSet<string>(new[] { "Logo","VenueName","Title","Guest","Pickup","Items","Finance","Qr","Address","Thanks" }, StringComparer.Ordinal);
        var order = layout.ElementOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (order.Length != allowed.Count || order.Distinct(StringComparer.Ordinal).Count() != allowed.Count || order.Any(x => !allowed.Contains(x)))
            throw new ArgumentException("Проверьте порядок элементов гостевого чека.");
        SettingsRepository.Save(new Dictionary<string, string>
        {
            ["ClientVenueName"] = layout.VenueName.Trim(), ["ClientVenueAddress"] = layout.VenueAddress.Trim(),
            ["ClientQrPath"] = layout.QrPath.Trim(), ["ClientThankYou"] = layout.ThankYou.Trim(),
            ["ClientElementOrder"] = string.Join(",", order),
            ["ClientTitleFontSize"] = layout.TitleFontSize.ToString(CultureInfo.InvariantCulture),
            ["ClientItemFontSize"] = layout.ItemFontSize.ToString(CultureInfo.InvariantCulture),
            ["ClientLineSpacing"] = layout.LineSpacing.ToString(CultureInfo.InvariantCulture),
            ["ClientPagePadding"] = layout.PagePadding.ToString(CultureInfo.InvariantCulture),
            ["ClientShowLogo"] = layout.ShowLogo ? "1" : "0", ["ClientShowVenueName"] = layout.ShowVenueName ? "1" : "0",
            ["ClientShowTitle"] = layout.ShowTitle ? "1" : "0", ["ClientShowGuest"] = layout.ShowGuest ? "1" : "0",
            ["ClientShowPickup"] = layout.ShowPickup ? "1" : "0", ["ClientShowItems"] = layout.ShowItems ? "1" : "0",
            ["ClientShowTotal"] = layout.ShowTotal ? "1" : "0", ["ClientShowPrepayment"] = layout.ShowPrepayment ? "1" : "0",
            ["ClientShowBalance"] = layout.ShowBalance ? "1" : "0", ["ClientShowQr"] = layout.ShowQr ? "1" : "0",
            ["ClientShowAddress"] = layout.ShowAddress ? "1" : "0", ["ClientShowThanks"] = layout.ShowThanks ? "1" : "0"
        });
    }

    public static FlowDocument BuildClientPreview(ReceiptPrinterSetting setting, ClientReceiptLayout layout)
    {
        var sample = new OrderDetails(0, "ТЕСТ-001", "Тестовый гость", "+7 900 000-00-00", "Pickup",
            DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "18:30",
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), null, "Ready", "NotIssued",
            "PartiallyPaid", "", false, null, null, 1250m, 0m, 0m, 1250m, null,
            new[] { new OrderLineDetail("ТЕСТОВОЕ БЛЮДО", "1 порция", null, 2, 625m, 0m, 1250m, "") });
        return BuildClientReceiptDocument(sample, setting, layout, new OrderPaymentSummary(0, "ТЕСТ-001", "Тестовый гость",
            "Pickup", sample.CreatedAt, 1250m, 500m, 750m, "PartiallyPaid"));
    }

    public static void SaveKitchenLayout(AppUser actor, KitchenReceiptLayout layout)
    {
        RequireAdmin(actor);
        if (layout.DishNameFontSize is < 17 or > 30 || layout.QuantityFontSize is < 22 or > 38 ||
            layout.DetailsFontSize is < 8 or > 16 || layout.CardSpacing is < 0 or > 12)
            throw new ArgumentException("Размеры элементов кухонного чека выходят за допустимые пределы.");
        SettingsRepository.Save(new()
        {
            ["KitchenDishNameFontSize"] = layout.DishNameFontSize.ToString(CultureInfo.InvariantCulture),
            ["KitchenQuantityFontSize"] = layout.QuantityFontSize.ToString(CultureInfo.InvariantCulture),
            ["KitchenDetailsFontSize"] = layout.DetailsFontSize.ToString(CultureInfo.InvariantCulture),
            ["KitchenFrameEnabled"] = "0",
            ["KitchenCardSpacing"] = layout.CardSpacing.ToString(CultureInfo.InvariantCulture)
        });
    }

    public static IReadOnlyList<string> GetStartupWarnings()
    {
        try
        {
            var installed = GetInstalledPrinters();
            return GetSettings().Where(s => s.IsEnabled).SelectMany(s =>
            {
                var names = SelectedPrinters(s);
                var label = s.ReceiptType == "Kitchen" ? "Кухонный" : "Клиентский";
                if (names.Length == 0) return new[] { label + " принтер не назначен." };
                return names.Where(p => !installed.Contains(p, StringComparer.OrdinalIgnoreCase)).Select(p => label + " принтер не найден: " + p);
            }).ToArray();
        }
        catch (Exception ex) { return new[] { "Не удалось проверить принтеры: " + ex.Message }; }
    }

    public static IReadOnlyList<string> GetInstalledPrinters()
    {
        // Use the same Windows spooler inventory exposed to ordinary desktop
        // applications first. WPF PrintQueue enumeration can omit USB queues
        // installed per-user or by some vendor drivers (including receipt printers).
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string name in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
        }
        catch { /* Continue with the WPF spooler API below. */ }

        try
        {
            using var server = new LocalPrintServer();
            var queues = server.GetPrintQueues(new[]
            {
                EnumeratedPrintQueueTypes.Local,
                EnumeratedPrintQueueTypes.Connections,
                EnumeratedPrintQueueTypes.Shared
            });
            foreach (var queue in queues)
                if (!string.IsNullOrWhiteSpace(queue.Name)) names.Add(queue.Name.Trim());
        }
        catch { /* The Windows-installed printer inventory remains available. */ }

        return names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static IReadOnlyList<ReceiptPrinterSetting> GetSettings()
    {
        var result = new List<ReceiptPrinterSetting>();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString))
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT ReceiptType,PrinterName,PaperWidthMm,Copies,IsEnabled,FontSize,TextAlignment,LogoPath FROM ReceiptPrinterSettings ORDER BY ReceiptType";
            using var r = q.ExecuteReader();
            while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4) == 1,
                r.GetDouble(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)));
        }
        var preferredPrinter = GetInstalledPrinters().FirstOrDefault(name =>
            name.Contains("SAM4S GIANT-100", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(preferredPrinter))
            result = result.Select(setting => setting with
            {
                PrinterName = preferredPrinter, PaperWidthMm = 80, TextAlignment = "Left"
            }).ToList();
        return result;
    }

    public static void SaveSettings(AppUser actor, ReceiptPrinterSetting setting)
    {
        RequireAdmin(actor);
        if (setting.ReceiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        if (setting.PaperWidthMm != 80 || setting.Copies is < 1 or > 5 || setting.FontSize is < 7 or > 18)
            throw new ArgumentException("Для SAM4S GIANT-100 используется рулон 80 мм. Проверьте количество копий и размер шрифта.");
        if (SelectedPrinters(setting).Length > 1)
            throw new ArgumentException("Для каждого типа чека назначьте только одну очередь Windows SAM4S GIANT-100.");
        if (setting.TextAlignment is not ("Left" or "Center" or "Right")) throw new ArgumentException("Некорректное выравнивание.");
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"INSERT INTO ReceiptPrinterSettings(ReceiptType,PrinterName,PaperWidthMm,Copies,IsEnabled,FontSize,TextAlignment,LogoPath)
VALUES($type,$printer,$width,$copies,$enabled,$font,$align,$logo)
ON CONFLICT(ReceiptType) DO UPDATE SET PrinterName=excluded.PrinterName,PaperWidthMm=excluded.PaperWidthMm,
Copies=excluded.Copies,IsEnabled=excluded.IsEnabled,FontSize=excluded.FontSize,TextAlignment=excluded.TextAlignment,LogoPath=excluded.LogoPath";
        q.Parameters.AddWithValue("$type", setting.ReceiptType); q.Parameters.AddWithValue("$printer", setting.PrinterName);
        q.Parameters.AddWithValue("$width", setting.PaperWidthMm); q.Parameters.AddWithValue("$copies", setting.Copies);
        q.Parameters.AddWithValue("$enabled", setting.IsEnabled ? 1 : 0); q.Parameters.AddWithValue("$font", setting.FontSize);
        q.Parameters.AddWithValue("$align", setting.TextAlignment); q.Parameters.AddWithValue("$logo", (object?)setting.LogoPath ?? DBNull.Value);
        q.ExecuteNonQuery();
    }

    public static IReadOnlyList<ReceiptPrintJob> GetHistory(AppUser actor, long orderId)
    {
        RequireCashier(actor);
        var list = new List<ReceiptPrintJob>();
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT Id,OrderId,PaymentId,ReceiptType,Status,PrinterName,ErrorMessage,CreatedAt,PrintedAt FROM ReceiptPrintJobs WHERE OrderId=$id ORDER BY Id DESC";
        q.Parameters.AddWithValue("$id", orderId); using var r = q.ExecuteReader();
        while (r.Read()) list.Add(new(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3), r.GetString(4),
            r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture),
            r.IsDBNull(8) ? null : DateTimeOffset.Parse(r.GetString(8), CultureInfo.InvariantCulture)));
        return list;
    }

    public static ReceiptPrintResult PrintOrder(AppUser actor, long orderId, string receiptType)
    {
        if (receiptType == "Kitchen") RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
        if (receiptType == "Client") RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
        if (receiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        try
        {
            var order = OrderManagementRepository.Get(actor, orderId, includeGuestPhone: receiptType == "Kitchen") ?? throw new InvalidOperationException("Заказ не найден.");
            return PrintCore(actor, order, receiptType, null, manualClientPrint: receiptType == "Client");
        }
        catch (Exception ex) { return new(false, "Не удалось подготовить чек. Заказ не изменён.\n" + ex.Message); }
    }

    public static ReceiptPrintResult PrintOrderAutomatically(AppUser actor, long orderId, string receiptType)
    {
        if (receiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        try
        {
            var order = OrderManagementRepository.Get(actor, orderId, includeGuestPhone: receiptType == "Kitchen")
                ?? throw new InvalidOperationException("Заказ не найден.");
            var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!string.Equals(order.PickupDate, today, StringComparison.Ordinal))
            {
                TryLog(order.Id, null, receiptType, "Skipped", "", "Автоматическая печать пропущена: дата выдачи заказа не совпадает с сегодняшней датой.");
                return new(false, "Автоматическая печать пропущена: заказ назначен на другую дату. Чек можно распечатать вручную из карточки заказа.");
            }
            return PrintCore(actor, order, receiptType, null);
        }
        catch (Exception ex) { return new(false, "Не удалось подготовить автоматический чек. Заказ не изменён.\n" + ex.Message); }
    }

    public static ReceiptPrintResult PrintPayment(AppUser actor, long orderId, long paymentId)
    {
        RequireCashier(actor);
        try
        {
            var order = OrderManagementRepository.Get(actor, orderId) ?? throw new InvalidOperationException("Заказ не найден.");
            var payment = PaymentRepository.GetPaymentHistory(actor, orderId).FirstOrDefault(p => p.Id == paymentId)
                ?? throw new InvalidOperationException("Платёж не найден.");
            return PrintCore(actor, order, "Payment", payment);
        }
        catch (Exception ex) { return new(false, "Не удалось подготовить чек оплаты. Платёж сохранён.\n" + ex.Message); }
    }

    public static ReceiptPrintResult PrintRefund(AppUser actor, long orderId, long refundId)
    {
        RequireCashier(actor);
        try
        {
            var refund = RefundRepository.GetHistory(actor, orderId).FirstOrDefault(x => x.Id == refundId)
                ?? throw new InvalidOperationException("Возврат не найден.");
            var order = OrderManagementRepository.Get(actor, orderId) ?? throw new InvalidOperationException("Заказ не найден.");
            var setting = GetSettings().First(s => s.ReceiptType == "Client");
            var printers = SelectedPrinters(setting);
            if (!setting.IsEnabled || printers.Length == 0) return new(false, "Клиентский принтер не настроен или отключён. Возврат сохранён.");
            var doc = NewDocument(setting);
            AddLine(doc, "ФЕНИКС-БАГАН", true, setting);
            AddLine(doc, "ЧЕК ВОЗВРАТА", true, setting);
            AddLine(doc, $"Заказ № {order.Number}", true, setting);
            AddLine(doc, $"Дата: {refund.CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}", false, setting);
            AddLine(doc, $"Возвращено: {refund.Amount:0.00} ₽", true, setting);
            AddLine(doc, "Способ: " + refund.Method, false, setting);
            foreach (var split in refund.Splits) AddLine(doc, $"  {split.Method}: {split.Amount:0.00} ₽", false, setting);
            if (!string.IsNullOrWhiteSpace(refund.Reason)) AddLine(doc, "Причина: " + refund.Reason, false, setting);
            AddLine(doc, "Спасибо!", false, setting);
            var errors = new List<string>();
            foreach (var printer in printers)
            {
                try
                {
                    SendToPrinter(setting with { PrinterName = printer }, doc);
                    LogRefundPrint(refundId, "Printed", printer, null);
                }
                catch (Exception ex) { errors.Add(printer + ": " + ex.Message); LogRefundPrint(refundId, "Failed", printer, ex.Message); }
            }
            return errors.Count == 0 ? new(true, "Чек возврата отправлен в очередь печати.")
                : new(false, "Возврат сохранён, но печать не удалась: " + string.Join("; ", errors));
        }
        catch (Exception ex) { return new(false, "Возврат сохранён. Не удалось подготовить чек: " + ex.Message); }
    }

    private static void LogRefundPrint(long refundId, string status, string printer, string? error)
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = @"INSERT INTO RefundPrintJobs(RefundId,Status,PrinterName,ErrorMessage,CreatedAt,PrintedAt)
VALUES($id,$status,$printer,$error,$at,$printed)";
        q.Parameters.AddWithValue("$id", refundId); q.Parameters.AddWithValue("$status", status); q.Parameters.AddWithValue("$printer", printer);
        q.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value); q.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$printed", status == "Printed" ? DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value); q.ExecuteNonQuery();
    }

    public static ReceiptPrintResult PrintTest(AppUser actor, string receiptType, ReceiptPrinterSetting? currentSetting = null, ClientReceiptLayout? currentClientLayout = null, KitchenReceiptLayout? currentKitchenLayout = null)
    {
        RequireAdmin(actor);
        if (receiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        try
        {
            var setting = currentSetting ?? GetSettings().First(s => s.ReceiptType == receiptType);
            if (receiptType == "Kitchen") setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
            else setting = setting with { PaperWidthMm = 80 };
            var printers = SelectedPrinters(setting);
            if (printers.Length == 0) return new(false, "Выберите принтер Windows в списке. Переключатель автоматической печати не влияет на ручную тестовую печать.");
            var errors = new List<string>();
            foreach (var printer in printers)
            {
                try
                {
                    var document = receiptType == "Client"
                        ? BuildClientPreview(setting, currentClientLayout ?? GetClientLayout())
                        : BuildKitchenPreview(setting, currentKitchenLayout ?? GetKitchenLayout());
                    SendToPrinter(setting with { PrinterName = printer }, document);
                    TryLog(null, null, "Test", "Printed", printer, null);
                }
                catch (Exception ex) { errors.Add(printer + ": " + ex.Message); TryLog(null, null, "Test", "Failed", printer, ex.Message); }
            }
            return errors.Count == 0 ? new(true, "Тестовые чеки отправлены на все выбранные принтеры.") : new(false, "Ошибки печати: " + string.Join("; ", errors));
        }
        catch (Exception ex)
        {
            return new(false, "Не удалось напечатать тестовый чек: " + ex.Message);
        }
    }

    private static ReceiptPrintResult PrintCore(AppUser actor, OrderDetails order, string type, PaymentEntry? payment, bool manualClientPrint = false)
    {
        var settingType = type == "Kitchen" ? "Kitchen" : "Client";
        var setting = GetSettings().First(s => s.ReceiptType == settingType);
        if (type == "Kitchen") setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
        else setting = setting with { PaperWidthMm = 80 };
        var printers = SelectedPrinters(setting);
        if (!setting.IsEnabled && !manualClientPrint)
        {
            TryLog(order.Id, payment?.Id, type, "Skipped", setting.PrinterName, "Автоматическая печать отключена в настройках.");
            return new(false, "Автоматическая печать отключена в настройках. Включите её для этого типа чека или используйте ручную печать.");
        }
        if (printers.Length == 0)
        {
            TryLog(order.Id, payment?.Id, type, "Failed", setting.PrinterName, "Не назначен принтер Windows.");
            return new(false, "Для этого типа чека не выбран принтер Windows. Откройте настройки печати и назначьте очередь принтера.");
        }
        if (type == "Payment" && payment is null) return new(false, "Не указан платёж для чека.");
        try
        {
            var paymentSummary = type == "Client" ? PaymentRepository.GetOrder(actor, order.Id) : null;
            var clientLayout = type == "Client" ? GetClientLayout() : null;
            var errors = new List<string>();
            foreach (var printer in printers)
            {
                try
                {
                    var document = type == "Client"
                        ? BuildClientReceiptDocument(order, setting, clientLayout!, paymentSummary)
                        : BuildOrderDocument(order, setting, type, payment);
                    SendToPrinter(setting with { PrinterName = printer }, document);
                    TryLog(order.Id, payment?.Id, type, "Printed", printer, null);
                }
                catch (Exception ex) { errors.Add(printer + ": " + ex.Message); TryLog(order.Id, payment?.Id, type, "Failed", printer, ex.Message); }
            }
            return errors.Count == 0 ? new(true, "Документ отправлен на все выбранные принтеры.") : new(false, "Не все принтеры приняли чек.\n" + string.Join("\n", errors) + "\nЗаказ и оплата сохранены; повторите печать из карточки заказа.");
        }
        catch (Exception ex)
        {
            TryLog(order.Id, payment?.Id, type, "Failed", setting.PrinterName, ex.Message);
            return new(false, "Печать не удалась. Заказ и оплата сохранены. Можно повторить печать из карточки заказа.\n" + ex.Message);
        }
    }

    public static FlowDocument BuildKitchenPreview(ReceiptPrinterSetting setting, KitchenReceiptLayout? layout = null)
    {
        if (setting.ReceiptType != "Kitchen") throw new ArgumentException("Для предпросмотра требуется настройка кухонного чека.", nameof(setting));
        setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
        var sample = new OrderDetails(0, "ТЕСТ-001", "Тестовый гость", "+7 900 000-00-00", "Pickup",
            DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "18:30",
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), null, "Ready", "NotIssued",
            "PartiallyPaid", "Тестовый комментарий: соус отдельно", false, null, null,
            1250m, 0m, 0m, 1250m, null,
            new[] { new OrderLineDetail("ТЕСТОВОЕ БЛЮДО С ДЛИННЫМ НАЗВАНИЕМ", "1 порция", null, 2, 625m, 0m, 1250m, "без лука") });
        return BuildOrderDocument(sample, setting, "Kitchen", null, layout ?? GetKitchenLayout());
    }

    private static FlowDocument BuildClientReceiptDocument(OrderDetails o, ReceiptPrinterSetting setting,
        ClientReceiptLayout layout, OrderPaymentSummary? paymentSummary)
    {
        // SAM4S GIANT-100: 80 mm roll, 72 mm printable area, 4 mm margins.
        setting = setting with { PaperWidthMm = 80, TextAlignment = "Left", FontSize = 12 };
        var doc = NewDocument(setting);
        const double verticalMargin = 4d * 96d / 25.4d;
        const double topMargin = 0.5d * 96d / 25.4d;
        // Use a slightly narrower 70 mm content area and bias it 1 mm left.
        // This leaves extra clearance at the clipped right edge while retaining a safe left margin.
        const double leftMargin = 4d * 96d / 25.4d;
        const double rightMargin = 6d * 96d / 25.4d;
        doc.PagePadding = new Thickness(leftMargin, topMargin, rightMargin, verticalMargin);
        doc.ColumnWidth = 70d * 96d / 25.4d;
        var paid = paymentSummary?.Paid ?? 0m;
        var remaining = paymentSummary?.Remaining ?? Math.Max(0m, o.Total - paid);

        if (layout.ShowLogo) AddReceiptImage(doc, null, setting, 62);
        if (layout.ShowVenueName) AddClientLine(doc, layout.VenueName.ToUpperInvariant(), true, setting, layout, 19);
        if (layout.ShowTitle) AddClientLine(doc, "ВАШ ЗАКАЗ", true, setting, layout, 23);
        if (layout.ShowGuest) AddClientLine(doc, "Клиент: " + o.Guest, true, setting, layout, 13);
        AddClientLine(doc, "Оформлен: " + FormatReceiptDate(o.CreatedAt), false, setting, layout, 11);
        if (layout.ShowPickup)
            AddClientLine(doc, "Получение: " + FormatPickupDate(o.PickupDate) + " " + o.PickupTime, false, setting, layout, 12);
        AddClientLine(doc, "--------------------------------", true, setting, layout, 11);
        if (layout.ShowItems)
        {
            AddClientLine(doc, "СОСТАВ ЗАКАЗА", true, setting, layout, 17);
            foreach (var item in o.Items) AddClientItem(doc, item, setting, layout);
        }
        AddClientLine(doc, "--------------------------------", true, setting, layout, 11);
        AddClientFinanceBlock(doc, setting, layout, o.Total, paid, remaining);
        if (layout.ShowQr) AddReceiptQr(doc, layout.QrPath, setting);
        if (layout.ShowThanks && !string.IsNullOrWhiteSpace(layout.ThankYou))
            AddClientLine(doc, layout.ThankYou, true, setting, layout, 15, centered: true);
        return doc;
    }

    private static void AddClientItem(FlowDocument doc, OrderLineDetail item,
        ReceiptPrinterSetting setting, ClientReceiptLayout layout)
    {
        // Full-width name line prevents the price column from consuming the
        // printable width needed by long dish names on 80 mm thermal paper.
        AddClientLine(doc, item.Name + " × " + item.Quantity, true, setting, layout, layout.ItemFontSize, compact: true);
        doc.Blocks.Add(new Paragraph(new Run(item.LineTotal.ToString("0.00", CultureInfo.InvariantCulture) + " ₽"))
        {
            FontSize = layout.ItemFontSize,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 0, 0, 0.1d),
            KeepTogether = false
        });
        // Weight/grams are intentionally omitted from the customer receipt; modifiers remain visible.
        var details = item.ModifierText;
        if (!string.IsNullOrWhiteSpace(details))
            AddClientLine(doc, details, false, setting, layout, Math.Max(7, layout.ItemFontSize - 1), compact: true);
    }

    private static void AddClientFinanceBlock(FlowDocument doc, ReceiptPrinterSetting setting,
        ClientReceiptLayout layout, decimal total, decimal paid, decimal remaining)
    {
        var rows = new List<(string Label, decimal Amount, bool Emphasize)>();
        if (layout.ShowTotal) rows.Add(("ИТОГО", total, true));
        if (layout.ShowPrepayment && paid > 0m) rows.Add(("ПРЕДОПЛАТА", paid, false));
        if (layout.ShowBalance) rows.Add(("ОСТАТОК", remaining, true));
        if (rows.Count == 0) return;

        foreach (var item in rows)
        {
            var size = item.Emphasize ? setting.FontSize + 1 : setting.FontSize;
            AddClientLine(doc, item.Label, true, setting, layout, size);
            AddClientLine(doc, item.Amount.ToString("0.00", CultureInfo.InvariantCulture) + " ₽",
                item.Emphasize, setting with { TextAlignment = "Right" }, layout, size);
        }
    }

    private static void AddClientLine(FlowDocument doc, string text, bool bold, ReceiptPrinterSetting setting,
        ClientReceiptLayout layout, double? fontSize = null, bool compact = false, bool centered = false)
    {
        doc.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = fontSize ?? setting.FontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = compact
                ? new Thickness(0, 0, setting.TextAlignment == "Right" ? 7d : 0d, 0.1d)
                : new Thickness(0, layout.LineSpacing / 4d,
                    setting.TextAlignment == "Right" ? 7d : 0d, layout.LineSpacing / 2d),
            TextAlignment = centered ? TextAlignment.Center : Align(setting.TextAlignment), KeepTogether = true
        });
    }

    private static void AddReceiptQr(FlowDocument doc, string? value, ReceiptPrinterSetting setting)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            BitmapSource source;
            if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                // Generate locally with a four-module quiet zone for thermal-print scanning.
                using var generator = new QRCoder.QRCodeGenerator();
                using var data = generator.CreateQrCode(value.Trim(), QRCoder.QRCodeGenerator.ECCLevel.Q);
                var bytes = new QRCoder.PngByteQRCode(data).GetGraphic(8, drawQuietZones: true);
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                source = bitmap;
            }
            else
            {
                // Keep compatibility with existing user-selected QR image files.
                if (!File.Exists(value)) return;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(Path.GetFullPath(value));
                bitmap.EndInit();
                bitmap.Freeze();
                source = bitmap;
            }

            var paragraph = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 6),
                KeepTogether = true
            };
            paragraph.Inlines.Add(new InlineUIContainer(new Image
            {
                Source = source,
                Width = 145,
                Height = 145,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true
            }));
            paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run("Вступай в нашу группу")
            {
                FontSize = 12,
                FontWeight = FontWeights.Bold
            });
            doc.Blocks.Add(paragraph);
        }
        catch
        {
            // QR failure must not block printing the rest of the receipt.
        }
    }

    private static void AddReceiptImage(FlowDocument doc, string? path, ReceiptPrinterSetting setting, double maxHeight)
    {
        try
        {
            BitmapSource original;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(Path.GetFullPath(path)); image.EndInit(); image.Freeze();
                original = image;
            }
            else
            {
                // Built-in, pure black-and-white Phoenix logo: crisp on 203 dpi thermal heads.
                using var stream = new MemoryStream(Convert.FromBase64String(ThermalReceiptLogoBase64));
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream; image.EndInit(); image.Freeze();
                original = image;
            }

            // Thermal printers reproduce a clean 1-bit mark more reliably than
            // antialiased colour artwork. Keep aspect ratio and center it.
            var monochrome = new FormatConvertedBitmap(original, PixelFormats.BlackWhite, null, 0);
            monochrome.Freeze();
            var paragraph = new Paragraph { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 2), KeepTogether = true };
            paragraph.Inlines.Add(new InlineUIContainer(new Image
            {
                Source = monochrome, MaxHeight = maxHeight,
                MaxWidth = 230, Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true
            }));
            doc.Blocks.Add(paragraph);
        }
        catch { /* Повреждённое изображение не должно блокировать печать текста. */ }
    }

    private static FlowDocument BuildOrderDocument(OrderDetails o, ReceiptPrinterSetting setting, string type, PaymentEntry? payment, KitchenReceiptLayout? kitchenLayoutOverride = null)
    {
        var isKitchen = type == "Kitchen";
        if (isKitchen) setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
        var doc = NewDocument(setting);
        if (isKitchen)
        {
            AddKitchenLine(doc, "КУХОННЫЙ ЧЕК", true, setting, 16);
            AddKitchenLine(doc, $"ЗАКАЗ № {o.Number}", true, setting, 23);
            AddKitchenLine(doc, "К ВЫДАЧЕ:", true, setting, 16);
            AddKitchenLine(doc, FormatKitchenPickupDate(o.PickupDate) + " " + o.PickupTime, true, setting, 38);
            AddKitchenLine(doc, "Клиент:", true, setting, 14);
            AddKitchenLine(doc, o.Guest, true, setting, 20);
            AddKitchenLine(doc, "БЛЮДА:", true, setting, 17);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(setting.LogoPath) && System.IO.File.Exists(setting.LogoPath))
                AddReceiptImage(doc, setting.LogoPath, setting, 58);
            AddLine(doc, "ФЕНИКС-БАГАН", true, setting);
            AddLine(doc, "ЧЕК ОПЛАТЫ", true, setting);
            AddLine(doc, $"Заказ № {o.Number}", true, setting);
            AddLine(doc, $"Создан: {o.CreatedAt}", false, setting);
            AddLine(doc, $"Выдача: {o.PickupDate} · {o.PickupTime}", false, setting);
            AddLine(doc, o.PickupDisplay, false, setting);
            if (!string.IsNullOrWhiteSpace(o.DeliveryAddress)) AddLine(doc, "Адрес: " + o.DeliveryAddress, false, setting);
            AddLine(doc, "Гость: " + o.Guest, false, setting);
            AddLine(doc, "Телефон: " + o.Phone, false, setting);
            AddLine(doc, "--------------------------------", false, setting);
        }
        if (!isKitchen) AddLine(doc, "--------------------------------", false, setting);
        var kitchenLayout = isKitchen ? kitchenLayoutOverride ?? ReceiptPrintingRepository.GetKitchenLayout() : null;
        foreach (var item in o.Items)
        {
            if (isKitchen)
                AddKitchenItemCard(doc, item.Name, item.Quantity, "", setting, kitchenLayout!);
            else
            {
                AddLine(doc, $"{item.Name}  x{item.Quantity}", true, setting);
                // Customer receipt intentionally omits the separate weight/grams field.
                if (!string.IsNullOrWhiteSpace(item.ModifierText)) AddLine(doc, "+ " + item.ModifierText, false, setting);
                AddLine(doc, $"{item.LineTotal:0.00} ₽", false, setting);
            }
        }
        if (isKitchen)
        {
            if (!string.IsNullOrWhiteSpace(o.Comment))
            {
                AddLine(doc, "КОММЕНТАРИЙ К ЗАКАЗУ:", true, setting, 14);
                AddLine(doc, o.Comment, true, setting, 15);
            }
        }
        else
        {
            AddLine(doc, "--------------------------------", false, setting);
            if (type != "Kitchen")
            {
                AddLine(doc, $"Блюда: {o.Subtotal:0.00} ₽", false, setting);
                AddLine(doc, $"Скидка: -{o.Discount:0.00} ₽", false, setting);
                AddLine(doc, $"Доставка: {o.DeliveryFee:0.00} ₽", false, setting);
                AddLine(doc, $"ИТОГО: {o.Total:0.00} ₽", true, setting);
                if (payment is not null)
                {
                    AddLine(doc, $"Платёж: {payment.Amount:0.00} ₽", true, setting);
                    AddLine(doc, "Способ: " + payment.MethodDisplay, false, setting);
                    AddLine(doc, "Дата: " + payment.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"), false, setting);
                }
            }
            if (!string.IsNullOrWhiteSpace(o.Comment))
            {
                AddLine(doc, "Комментарий:", true, setting);
                AddLine(doc, o.Comment, false, setting);
            }
            AddCenteredLine(doc, "Спасибо за заказ!", true, setting);
        }
        return doc;
    }

    private static void AddKitchenItemCard(FlowDocument document, string name, int quantity, string details, ReceiptPrinterSetting setting, KitchenReceiptLayout layout)
    {
        // Use the full printable width for the dish name. A two-column table can
        // squeeze the star-sized name cell on some receipt-printer paginators.
        document.Blocks.Add(new Paragraph(new Run(name))
        {
            FontSize = layout.DishNameFontSize * 0.70d,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0.7d, 0, 0.7d),
            TextAlignment = TextAlignment.Left,
            KeepTogether = false
        });
        document.Blocks.Add(new Paragraph(new Run("× " + quantity.ToString(CultureInfo.InvariantCulture)))
        {
            FontSize = layout.QuantityFontSize * 0.70d,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 0.7d),
            TextAlignment = TextAlignment.Left,
            KeepTogether = false
        });
        if (!string.IsNullOrWhiteSpace(details))
            document.Blocks.Add(new Paragraph(new Run(details))
            {
                FontSize = layout.DetailsFontSize * 0.70d,
                Margin = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                KeepTogether = false
            });
        document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 0, 0, layout.CardSpacing * 0.70d) });
    }

    private static string FormatReceiptDate(string value)
    {
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
            ? parsed.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : value;
    }

    private static string FormatPickupDate(string value)
    {
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : value;
    }

    private static string FormatKitchenPickupDate(string value)
    {
        return DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.ToString("dd.MM.", CultureInfo.InvariantCulture) : value;
    }

    private static FlowDocument NewDocument(ReceiptPrinterSetting s)
    {
        // GIANT-100 uses an 80 mm roll with up to 72 mm printable width.
        // Keep both receipt types inside that physical limit.
        const double rollWidthMm = 80d;
        const double printableWidthMm = 72d;
        var width = rollWidthMm * 96d / 25.4d;
        var printableWidth = printableWidthMm * 96d / 25.4d;
        var edgeSafety = (width - printableWidth) / 2d;
        return new FlowDocument
        {
            PageWidth = width,
            PageHeight = 1800,
            ColumnWidth = printableWidth,
            PagePadding = new Thickness(edgeSafety, 7, edgeSafety, 7),
            FontFamily = new FontFamily("Arial"),
            FontSize = s.FontSize,
            Foreground = Brushes.Black
        };
    }
    private static void AddKitchenLine(FlowDocument d, string text, bool bold, ReceiptPrinterSetting s, double fontSize)
    {
        const double scale = 0.70d;
        d.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = fontSize * scale,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = new Thickness(0, 0.7d, 0, 1.4d),
            TextAlignment = Align(s.TextAlignment),
            KeepTogether = true
        });
    }

    private static void AddCenteredLine(FlowDocument doc, string text, bool bold, ReceiptPrinterSetting setting, double? size = null)
    {
        doc.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = size ?? setting.FontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0.7d, 0, 0.7d),
            KeepTogether = true
        });
    }

    private static void AddLine(FlowDocument d, string text, bool bold, ReceiptPrinterSetting s, double? fontSize = null)
    {
        d.Blocks.Add(new Paragraph(new Run(text)) { FontSize = fontSize ?? d.FontSize, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = new Thickness(0, 1, 0, 2), TextAlignment = Align(s.TextAlignment), KeepTogether = true });
    }
    private static TextAlignment Align(string a) => a switch { "Center" => TextAlignment.Center, "Right" => TextAlignment.Right, _ => TextAlignment.Left };

    private static string[] SelectedPrinters(ReceiptPrinterSetting setting)
    {
        var printers = setting.PrinterName
            .Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (printers.Length > 1)
            throw new InvalidOperationException("Для SAM4S GIANT-100 разрешена только одна очередь Windows на каждый тип чека.");
        return printers;
    }

    private static void SendToPrinter(ReceiptPrinterSetting setting, FlowDocument document)
    {
        using var server = new LocalPrintServer();
        PrintQueue queue;
        try
        {
            // Resolve the queue by its exact Windows name instead of relying on
            // enumeration flags: some USB receipt-printer drivers register a local
            // queue that is visible in Windows but omitted from GetPrintQueues().
            queue = server.GetPrintQueue(setting.PrinterName.Trim());
            queue.Refresh();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Очередь принтера '" + setting.PrinterName + "' не найдена в диспетчере печати Windows. " +
                "Обновите список принтеров и выберите точное имя очереди. Подробности: " + ex.Message, ex);
        }
        // Do not reject a queue solely because Windows reports IsOffline/IsNotAvailable.
        // USB receipt drivers can leave these status bits stale while accepting jobs.

        var ticket = queue.DefaultPrintTicket;
        var pageWidth = setting.PaperWidthMm * 96d / 25.4d;
        // Receipt printers are roll-fed portrait devices. Some SAM4S Windows
        // drivers retain a landscape orientation in their default ticket,
        // which rotates the FlowDocument and clips almost all of its content.
        ticket.PageOrientation = PageOrientation.Portrait;
        // Lay out the complete receipt on one tall virtual page, then measure
        // the actual rendered content. A fixed page height (or rounding to
        // 300-DIP chunks) leaves a large blank tail on short thermal receipts.
        const double measurementHeight = 10000d;
        document.PageWidth = pageWidth;
        document.PageHeight = measurementHeight;
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(pageWidth, measurementHeight);
        paginator.ComputePageCount();

        var adaptiveHeight = 120d;
        if (paginator.PageCount > 0)
        {
            var measuredPage = paginator.GetPage(0);
            var contentBounds = VisualTreeHelper.GetDescendantBounds(measuredPage.Visual);
            if (!contentBounds.IsEmpty && double.IsFinite(contentBounds.Bottom))
            {
                // Add a small cutter/feed allowance after the last rendered element.
                adaptiveHeight = Math.Clamp(Math.Ceiling(contentBounds.Bottom + 18d), 120d, 10000d);
            }
        }

        document.PageHeight = adaptiveHeight;
        paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(pageWidth, adaptiveHeight);
        paginator.ComputePageCount();
        try
        {
            ticket.PageOrientation = PageOrientation.Portrait;
            ticket.PageMediaSize = new PageMediaSize(pageWidth, adaptiveHeight);
        }
        catch { /* Драйвер может не поддерживать пользовательский формат. */ }
        var dialog = new PrintDialog { PrintQueue = queue, PrintTicket = ticket };
        for (var i = 0; i < setting.Copies; i++) dialog.PrintDocument(paginator, "Феникс-Баган — чек");
    }

    private static void TryLog(long? orderId, long? paymentId, string type, string status, string printer, string? error)
    {
        try { Log(orderId, paymentId, type, status, printer, error); } catch { /* Журнал печати не влияет на заказ и оплату. */ }
    }

    private static void Log(long? orderId, long? paymentId, string type, string status, string printer, string? error)
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"INSERT INTO ReceiptPrintJobs(OrderId,PaymentId,ReceiptType,Status,PrinterName,ErrorMessage,CreatedAt,PrintedAt)
VALUES($order,$payment,$type,$status,$printer,$error,$created,$printed)";
        q.Parameters.AddWithValue("$order", (object?)orderId ?? DBNull.Value); q.Parameters.AddWithValue("$payment", (object?)paymentId ?? DBNull.Value);
        q.Parameters.AddWithValue("$type", type); q.Parameters.AddWithValue("$status", status); q.Parameters.AddWithValue("$printer", printer);
        q.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value); q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$printed", status == "Printed" ? DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        q.ExecuteNonQuery();
    }

    private static void RequireAdmin(AppUser actor) => RoleAccess.Require(actor, "Administrator");
    private static void RequireCashier(AppUser actor) => RoleAccess.Require(actor, "Administrator", "Cashier");
}
