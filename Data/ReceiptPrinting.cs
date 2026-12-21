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
    private static void EnsureThermalReceiptDefaults()
    {
        var settings = SettingsRepository.GetAll();
        if (settings.TryGetValue("ReceiptLayoutProfile", out var profile) && profile == "sam4s-80mm-v1") return;
        SettingsRepository.Save(new Dictionary<string, string>
        {
            ["ReceiptLayoutProfile"] = "sam4s-80mm-v1",
            ["KitchenDishNameFontSize"] = "26", ["KitchenQuantityFontSize"] = "34",
            ["KitchenDetailsFontSize"] = "11", ["KitchenFrameEnabled"] = "0", ["KitchenCardSpacing"] = "3",
            ["ClientVenueName"] = "ФЕНИКС-БАГАН", ["ClientThankYou"] = "Спасибо за заказ!",
            ["ClientElementOrder"] = "Logo,VenueName,Title,Guest,Pickup,Items,Total,Prepayment,Balance,Qr,Thanks",
            ["ClientTitleFontSize"] = "22", ["ClientItemFontSize"] = "12",
            ["ClientLineSpacing"] = "2", ["ClientPagePadding"] = "4",
            ["ClientShowLogo"] = "1", ["ClientShowVenueName"] = "1", ["ClientShowTitle"] = "1",
            ["ClientShowGuest"] = "1", ["ClientShowPickup"] = "1", ["ClientShowItems"] = "1",
            ["ClientShowTotal"] = "1", ["ClientShowPrepayment"] = "1", ["ClientShowBalance"] = "1",
            ["ClientShowQr"] = "1", ["ClientShowAddress"] = "0", ["ClientShowThanks"] = "1"
        });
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
            settings.TryGetValue("KitchenFrameEnabled", out var frame) && frame == "1",
            Math.Clamp(ReadDouble(settings, "KitchenCardSpacing", 3), 0, 12));
    }

    public static ClientReceiptLayout GetClientLayout()
    {
        EnsureThermalReceiptDefaults();
        var s = SettingsRepository.GetAll();
        string Read(string key, string fallback) => s.TryGetValue(key, out var value) ? value : fallback;
        bool Flag(string key, bool fallback = true) => s.TryGetValue(key, out var value) ? value == "1" : fallback;
        return new ClientReceiptLayout(
            Read("ClientVenueName", Read("VenueName", "ФЕНИКС-БАГАН")),
            Read("ClientVenueAddress", ""),
            Read("ClientQrPath", ""),
            Read("ClientThankYou", "Спасибо за ваш заказ!"),
            Read("ClientElementOrder", "Logo,VenueName,Title,Guest,Pickup,Items,Total,Prepayment,Balance,Qr,Thanks"),
            double.TryParse(Read("ClientTitleFontSize", "22"), CultureInfo.InvariantCulture, out var titleFont) ? Math.Clamp(titleFont, 8, 24) : 22,
            double.TryParse(Read("ClientItemFontSize", "12"), CultureInfo.InvariantCulture, out var itemFont) ? Math.Clamp(itemFont, 7, 18) : 12,
            double.TryParse(Read("ClientLineSpacing", "2"), CultureInfo.InvariantCulture, out var lineSpacing) ? Math.Clamp(lineSpacing, 0, 10) : 2,
            double.TryParse(Read("ClientPagePadding", "4"), CultureInfo.InvariantCulture, out var pagePadding) ? Math.Clamp(pagePadding, 0, 20) : 4,
            Flag("ClientShowLogo"), Flag("ClientShowVenueName"), Flag("ClientShowTitle"), Flag("ClientShowGuest"),
            Flag("ClientShowPickup"), Flag("ClientShowItems"), Flag("ClientShowTotal"), Flag("ClientShowPrepayment"),
            Flag("ClientShowBalance"), Flag("ClientShowQr"), Flag("ClientShowAddress"), Flag("ClientShowThanks"));
    }

    public static void SaveClientLayout(AppUser actor, ClientReceiptLayout layout)
    {
        RequireAdmin(actor);
        if (layout.VenueName.Length > 120 || layout.VenueAddress.Length > 300 || layout.ThankYou.Length > 200)
            throw new ArgumentException("Текстовые поля гостевого чека слишком длинные.");
        if (layout.TitleFontSize is < 8 or > 24 || layout.ItemFontSize is < 7 or > 18 ||
            layout.LineSpacing is < 0 or > 10 || layout.PagePadding is < 0 or > 20)
            throw new ArgumentException("Проверьте размеры текста и отступы гостевого чека.");
        var allowed = new HashSet<string>(new[] { "Logo","VenueName","Title","Guest","Pickup","Items","Total","Prepayment","Balance","Qr","Address","Thanks" }, StringComparer.Ordinal);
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
            ["KitchenFrameEnabled"] = layout.FrameEnabled ? "1" : "0",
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
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT ReceiptType,PrinterName,PaperWidthMm,Copies,IsEnabled,FontSize,TextAlignment,LogoPath FROM ReceiptPrinterSettings ORDER BY ReceiptType";
        using var r = q.ExecuteReader();
        while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4) == 1,
            r.GetDouble(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)));
        var preferredPrinter = GetInstalledPrinters().FirstOrDefault(name =>
            name.Contains("SAM4S GIANT-100", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(preferredPrinter))
            result = result.Select(setting => setting with { PrinterName = preferredPrinter, PaperWidthMm = 80, TextAlignment = "Left" }).ToList();
        return result;
    }

    public static void SaveSettings(AppUser actor, ReceiptPrinterSetting setting)
    {
        RequireAdmin(actor);
        if (setting.ReceiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        if (setting.PaperWidthMm is not (58 or 80) || setting.Copies is < 1 or > 5 || setting.FontSize is < 7 or > 18)
            throw new ArgumentException("Проверьте ширину бумаги, количество копий и размер шрифта.");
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
        if (receiptType == "Client") RequireCashier(actor);
        if (receiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        try
        {
            var order = OrderManagementRepository.Get(actor, orderId, includeGuestPhone: receiptType == "Kitchen") ?? throw new InvalidOperationException("Заказ не найден.");
            return PrintCore(actor, order, receiptType, null);
        }
        catch (Exception ex) { return new(false, "Не удалось подготовить чек. Заказ не изменён.\n" + ex.Message); }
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

    public static ReceiptPrintResult PrintTest(AppUser actor, string receiptType, ReceiptPrinterSetting? currentSetting = null, ClientReceiptLayout? currentClientLayout = null)
    {
        RequireAdmin(actor);
        if (receiptType is not ("Kitchen" or "Client")) throw new ArgumentException("Неизвестный тип чека.");
        try
        {
            var setting = currentSetting ?? GetSettings().First(s => s.ReceiptType == receiptType);
            if (receiptType == "Kitchen") setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
            var printers = SelectedPrinters(setting);
            if (printers.Length == 0) return new(false, "Выберите принтер Windows в списке. Переключатель автоматической печати не влияет на ручную тестовую печать.");
            var errors = new List<string>();
            foreach (var printer in printers)
            {
                try { SendToPrinter(setting with { PrinterName = printer }, receiptType == "Client" ? BuildClientPreview(setting, currentClientLayout ?? GetClientLayout()) : BuildTestDocument(setting)); TryLog(null, null, "Test", "Printed", printer, null); }
                catch (Exception ex) { errors.Add(printer + ": " + ex.Message); TryLog(null, null, "Test", "Failed", printer, ex.Message); }
            }
            return errors.Count == 0 ? new(true, "Тестовые чеки отправлены на все выбранные принтеры.") : new(false, "Ошибки печати: " + string.Join("; ", errors));
        }
        catch (Exception ex)
        {
            return new(false, "Не удалось напечатать тестовый чек: " + ex.Message);
        }
    }

    private static ReceiptPrintResult PrintCore(AppUser actor, OrderDetails order, string type, PaymentEntry? payment)
    {
        var settingType = type == "Kitchen" ? "Kitchen" : "Client";
        var setting = GetSettings().First(s => s.ReceiptType == settingType);
        if (type == "Kitchen") setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
        var printers = SelectedPrinters(setting);
        if (!setting.IsEnabled || printers.Length == 0)
        {
            TryLog(order.Id, payment?.Id, type, "Failed", setting.PrinterName, "Принтер не настроен или автоматическая печать отключена.");
            return new(false, "Печать не настроена: проверьте назначение принтеров в настройках.");
        }
        if (type == "Payment" && payment is null) return new(false, "Не указан платёж для чека.");
        try
        {
            var paymentSummary = type == "Client" ? PaymentRepository.GetOrder(actor, order.Id) : null;
            if (type == "Client" && (paymentSummary is null || paymentSummary.Paid <= 0m))
                return new(false, "Гостевой чек доступен после внесения предоплаты или полной оплаты.");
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

    private static FlowDocument BuildTestDocument(ReceiptPrinterSetting setting)
    {
        var doc = NewDocument(setting);
        if (setting.ReceiptType == "Kitchen")
        {
            var logo = GetSettings().FirstOrDefault(x => x.ReceiptType == "Client")?.LogoPath;
            AddBrandLogo(doc, logo, setting, 48);
            AddLine(doc, "КУХОННЫЙ ЧЕК", true, setting, 16);
            AddLine(doc, "ЗАКАЗ № ТЕСТ-001", true, setting, 23);
            AddLine(doc, "К ВЫДАЧЕ:", true, setting, 16);
            AddLine(doc, "20:45", true, setting, 38);
            AddLine(doc, "Клиент:", true, setting, 14);
            AddLine(doc, "Тестовый гость", true, setting, 20);
            AddLine(doc, "БЛЮДА:", true, setting, 17);
            AddKitchenItemCard(doc, "ТЕСТОВОЕ БЛЮДО", 2, "", setting, GetKitchenLayout());
            AddLine(doc, "КОММЕНТАРИЙ К ЗАКАЗУ:", true, setting, 14);
            AddLine(doc, "Соус отдельно", true, setting, 15);
            return doc;
        }
        AddLine(doc, "ФЕНИКС-БАГАН", true, setting);
        AddLine(doc, "ТЕСТ ПРИНТЕРА", true, setting);
        AddLine(doc, DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"), false, setting);
        AddLine(doc, "Печать работает", false, setting);
        AddLine(doc, "------------------------------", false, setting);
        return doc;
    }

    private static FlowDocument BuildClientReceiptDocument(OrderDetails o, ReceiptPrinterSetting setting,
        ClientReceiptLayout layout, OrderPaymentSummary? paymentSummary)
    {
        // Fixed reference layout: 80 mm roll, 72 mm printable area, 4 mm margins.
        setting = setting with { PaperWidthMm = 80, TextAlignment = "Left", FontSize = 12 };
        var doc = NewDocument(setting);
        var paid = paymentSummary?.Paid ?? 0m;
        var remaining = paymentSummary?.Remaining ?? Math.Max(0m, o.Total - paid);
        AddBrandLogo(doc, setting.LogoPath, setting, 58);
        AddClientLine(doc, layout.VenueName, true, setting, layout, 19);
        AddClientLine(doc, "ВАШ ЗАКАЗ", true, setting, layout, 23);
        AddClientLine(doc, "ЗАКАЗ № " + o.Number, true, setting, layout, 19);
        AddClientLine(doc, "Клиент: " + o.Guest, true, setting, layout, 13);
        AddClientLine(doc, "Оформлен: " + FormatReceiptDate(o.CreatedAt), false, setting, layout, 12);
        AddClientLine(doc, "Получение: " + FormatPickupDate(o.PickupDate) + " " + o.PickupTime, false, setting, layout, 12);
        AddClientLine(doc, "━━━━━━━━━━━━━━━━━━━━", true, setting, layout, 11);
        AddClientLine(doc, "СОСТАВ ЗАКАЗА", true, setting, layout, 17);
        foreach (var item in o.Items)
        {
            AddClientLine(doc, item.Name + " × " + item.Quantity, true, setting, layout, 13);
            AddClientLine(doc, item.LineTotal.ToString("0.00", CultureInfo.InvariantCulture) + " ₽", true, setting, layout, 13);
        }
        AddClientLine(doc, "━━━━━━━━━━━━━━━━━━━━", true, setting, layout, 11);
        AddClientLine(doc, "ИТОГО: " + o.Total.ToString("0.00", CultureInfo.InvariantCulture) + " ₽", true, setting, layout, 20);
        if (paid > 0m && remaining > 0m)
            AddClientLine(doc, "Предоплата: " + paid.ToString("0.00", CultureInfo.InvariantCulture) + " ₽", false, setting, layout, 13);
        AddClientLine(doc, "ОСТАТОК: " + remaining.ToString("0.00", CultureInfo.InvariantCulture) + " ₽", true, setting, layout, 16);
        AddReceiptImage(doc, layout.QrPath, setting, 100);
        AddClientLine(doc, layout.ThankYou, true, setting, layout, 15);
        return doc;
    }

    private static void AddClientLine(FlowDocument doc, string text, bool bold, ReceiptPrinterSetting setting,
        ClientReceiptLayout layout, double? fontSize = null)
    {
        doc.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = fontSize ?? setting.FontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = new Thickness(0, layout.LineSpacing / 2d, 0, layout.LineSpacing),
            TextAlignment = Align(setting.TextAlignment), KeepTogether = true
        });
    }

    private static void AddBrandLogo(FlowDocument doc, string? configuredPath, ReceiptPrinterSetting setting, double maxHeight)
    {
        try
        {
            BitmapSource source;
            if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 600;
                bitmap.UriSource = new Uri(Path.GetFullPath(configuredPath)); bitmap.EndInit(); bitmap.Freeze();
                source = bitmap;
            }
            else
            {
                var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/phoenix.png", UriKind.Absolute));
                if (resource is null) return;
                using (resource.Stream)
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 600;
                    bitmap.StreamSource = resource.Stream; bitmap.EndInit(); bitmap.Freeze();
                    source = bitmap;
                }
            }
            var mono = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0); mono.Freeze();
            var paragraph = new Paragraph { TextAlignment = Align(setting.TextAlignment), Margin = new Thickness(0, 2, 0, 5) };
            paragraph.Inlines.Add(new InlineUIContainer(new Image
            {
                Source = mono, MaxHeight = maxHeight, MaxWidth = 190, Stretch = Stretch.Uniform
            }));
            doc.Blocks.Add(paragraph);
        }
        catch { /* Missing/invalid brand artwork must never block receipt printing. */ }
    }

    private static void AddReceiptImage(FlowDocument doc, string? path, ReceiptPrinterSetting setting, double maxHeight)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var source = new BitmapImage();
            source.BeginInit(); source.CacheOption = BitmapCacheOption.OnLoad;
            source.UriSource = new Uri(Path.GetFullPath(path)); source.EndInit(); source.Freeze();
            var image = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0); image.Freeze();
            var paragraph = new Paragraph { TextAlignment = Align(setting.TextAlignment), Margin = new Thickness(0, 2, 0, 5) };
            paragraph.Inlines.Add(new InlineUIContainer(new Image
            {
                Source = image, MaxHeight = maxHeight,
                MaxWidth = setting.PaperWidthMm == 58 ? 130 : 190, Stretch = Stretch.Uniform
            }));
            doc.Blocks.Add(paragraph);
        }
        catch { /* Повреждённое изображение не должно блокировать печать текста. */ }
    }

    private static FlowDocument BuildOrderDocument(OrderDetails o, ReceiptPrinterSetting setting, string type, PaymentEntry? payment)
    {
        var isKitchen = type == "Kitchen";
        if (isKitchen) setting = setting with { PaperWidthMm = 80, FontSize = Math.Max(setting.FontSize, 12), TextAlignment = "Left", LogoPath = null };
        var doc = NewDocument(setting);
        if (!isKitchen && !string.IsNullOrWhiteSpace(setting.LogoPath) && System.IO.File.Exists(setting.LogoPath))
        {
            try
            {
                var image = new BitmapImage(new Uri(System.IO.Path.GetFullPath(setting.LogoPath)));
                var paragraph = new Paragraph { TextAlignment = Align(setting.TextAlignment), Margin = new Thickness(0, 0, 0, 5) };
                paragraph.Inlines.Add(new InlineUIContainer(new Image { Source = image, MaxHeight = 65, MaxWidth = setting.PaperWidthMm == 58 ? 130 : 190, Stretch = Stretch.Uniform }));
                doc.Blocks.Add(paragraph);
            }
            catch { /* Ошибка логотипа не должна блокировать печать текста. */ }
        }
        if (isKitchen)
        {
            var clientPrinter = GetSettings().FirstOrDefault(x => x.ReceiptType == "Client");
            if (clientPrinter is not null && !string.IsNullOrWhiteSpace(clientPrinter.LogoPath))
                AddReceiptImage(doc, clientPrinter.LogoPath, setting, 48);
            AddLine(doc, "КУХОННЫЙ ЧЕК", true, setting, 16);
            AddLine(doc, $"ЗАКАЗ № {o.Number}", true, setting, 23);
            AddLine(doc, "К ВЫДАЧЕ:", true, setting, 16);
            AddLine(doc, o.PickupTime, true, setting, 38);
            AddLine(doc, "Клиент:", true, setting, 14);
            AddLine(doc, o.Guest, true, setting, 20);
        }
        else
        {
            AddLine(doc, "ФЕНИКС-БАГАН", true, setting);
            AddLine(doc, type == "Payment" ? "ЧЕК ОПЛАТЫ" : "КЛИЕНТСКИЙ ЧЕК", true, setting);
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
        var kitchenLayout = isKitchen ? ReceiptPrintingRepository.GetKitchenLayout() : null;
        foreach (var item in o.Items)
        {
            if (isKitchen)
            {
                AddKitchenItemCard(doc, item.Name, item.Quantity, "", setting, kitchenLayout!);
            }
            else
            {
                AddLine(doc, $"{item.Name}  x{item.Quantity}", true, setting);
                if (!string.IsNullOrWhiteSpace(item.Weight)) AddLine(doc, item.Weight, false, setting);
                if (!string.IsNullOrWhiteSpace(item.ModifierText)) AddLine(doc, "+ " + item.ModifierText, false, setting);
                AddLine(doc, $"{item.LineTotal:0.00} ₽", false, setting);
            }
        }
        if (!isKitchen) AddLine(doc, "--------------------------------", false, setting);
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
        if (!string.IsNullOrWhiteSpace(o.Comment)) { AddLine(doc, "КОММЕНТАРИЙ К ЗАКАЗУ:", true, setting, 14); AddLine(doc, o.Comment, true, setting, 15); }
        if (!isKitchen) AddLine(doc, "Спасибо за заказ!", true, setting);
        return doc;
    }

    private static void AddKitchenItemCard(FlowDocument document, string name, int quantity, string details, ReceiptPrinterSetting setting, KitchenReceiptLayout layout)
    {
        var titleSize = layout.DishNameFontSize;
        var quantitySize = layout.QuantityFontSize;
        var detailSize = layout.DetailsFontSize;
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = Brushes.Black,
            BorderThickness = layout.FrameEnabled ? new Thickness(1.8) : new Thickness(0),
            TextAlignment = TextAlignment.Left
        };
        table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = GridLength.Auto });
        var group = new TableRowGroup();
        var row = new TableRow();
        var content = new TableCell { BorderThickness = new Thickness(0), Padding = new Thickness(2, 1, 4, 1) };
        content.Blocks.Add(new Paragraph(new Run(name))
        {
            FontSize = titleSize, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 1), KeepTogether = true
        });
        if (!string.IsNullOrWhiteSpace(details))
            content.Blocks.Add(new Paragraph(new Run(details))
            {
                FontSize = detailSize, Margin = new Thickness(0), KeepTogether = true
            });
        var count = new TableCell(new Paragraph(new Run("× " + quantity.ToString(CultureInfo.InvariantCulture)))
        {
            FontSize = quantitySize, FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Right, Margin = new Thickness(0), KeepTogether = true
        }) { BorderThickness = new Thickness(0), Padding = new Thickness(2), TextAlignment = TextAlignment.Right };
        row.Cells.Add(content);
        row.Cells.Add(count);
        group.Rows.Add(row);
        table.RowGroups.Add(group);
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 0, 0, layout.CardSpacing) });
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

    private static FlowDocument NewDocument(ReceiptPrinterSetting s)
    {
        var width = s.PaperWidthMm * 96d / 25.4d;
        var margin = 4d * 96d / 25.4d;
        return new FlowDocument { PageWidth = width, PageHeight = 1800, ColumnWidth = width - (margin * 2),
            PagePadding = new Thickness(margin), FontFamily = new FontFamily("Arial"), FontSize = s.FontSize,
            Foreground = Brushes.Black };
    }
    private static void AddLine(FlowDocument d, string text, bool bold, ReceiptPrinterSetting s, double? fontSize = null)
    {
        d.Blocks.Add(new Paragraph(new Run(text)) { FontSize = fontSize ?? d.FontSize, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = new Thickness(0, 1, 0, 2), TextAlignment = Align(s.TextAlignment), KeepTogether = true });
    }
    private static TextAlignment Align(string a) => a switch { "Center" => TextAlignment.Center, "Right" => TextAlignment.Right, _ => TextAlignment.Left };

    private static string[] SelectedPrinters(ReceiptPrinterSetting setting)
    {
        var selected = setting.PrinterName.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length > 0) return selected;
        return GetInstalledPrinters().Where(x => x.Contains("SAM4S GIANT-100", StringComparison.OrdinalIgnoreCase)).Take(1).ToArray();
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
        try { ticket.PageMediaSize = new PageMediaSize(setting.PaperWidthMm * 96d / 25.4d, 1800); } catch { /* Драйвер может не поддерживать пользовательский формат. */ }
        var dialog = new PrintDialog { PrintQueue = queue, PrintTicket = ticket };
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(setting.PaperWidthMm * 96d / 25.4d, 1800);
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
