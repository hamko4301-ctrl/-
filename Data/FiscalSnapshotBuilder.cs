using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record FiscalModifierSnapshot(long ModifierId, string Name, decimal Price);
public sealed record FiscalOrderLineSnapshot(long OrderItemId, string Name, int Quantity, decimal UnitPrice,
    decimal ModifiersTotalPerUnit, decimal GrossLineTotal, IReadOnlyList<FiscalModifierSnapshot> Modifiers);
public sealed record FiscalReturnLineSnapshot(long OrderItemId, string Name, int SoldQuantity, int RefundedQuantity,
    decimal GrossAmount, decimal DiscountAmount, decimal RefundAmount,
    IReadOnlyList<FiscalModifierSnapshot> Modifiers);
public sealed record FiscalSourcePaymentSnapshot(long PaymentId, string Method, decimal Amount,
    decimal CashReceived, decimal CashApplied, decimal Change, DateTimeOffset CreatedAt, long? ShiftId,
    long? FiscalOperationId, string? FiscalStatus, string? FiscalDocumentNumber, bool? IsTestDocument);
public sealed record FiscalTaxAttributesSnapshot(string Status, string? TaxSystem, string? VatMode,
    string? SubjectType, string? PaymentMethod, string? OperatorName, string? OperatorInn,
    string? DeviceId);
public sealed record FiscalPrepaymentDocumentSnapshot(long FiscalOperationId, long FiscalDocumentId,
    string? FiscalDocumentNumber, decimal Amount, DateTimeOffset RegisteredAt);
public sealed record FiscalDocumentSnapshot(int SchemaVersion, string OperationType, long OrderId,
    string OrderNumber, DateTimeOffset OperationAt, decimal Amount, string PickupType,
    decimal OrderSubtotal, decimal OrderDiscountAmount, decimal OrderDiscountPercent,
    string OrderDiscountDetails, decimal DeliveryAmount, decimal OrderTotal,
    IReadOnlyList<FiscalOrderLineSnapshot> Items, IReadOnlyList<FiscalPaymentPartSnapshot> Payments,
    IReadOnlyList<FiscalRefundPartSnapshot> Refunds, IReadOnlyList<FiscalReturnLineSnapshot> ReturnItems,
    IReadOnlyList<FiscalSourcePaymentSnapshot> SourcePayments, long? ShiftId, long UserId,
    string UserName, IReadOnlyList<long> PaymentIds, long? RefundId,
    long? PrepaymentFiscalDocumentId, string? PrepaymentFiscalDocumentNumber,
    FiscalTaxAttributesSnapshot TaxAttributes,
    IReadOnlyList<FiscalPrepaymentDocumentSnapshot>? PrepaymentDocuments = null);

internal static class FiscalSnapshotBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static (string Payload, string Hash, FiscalDocumentSnapshot Document) BuildPayment(
        SqliteConnection connection, SqliteTransaction? transaction, AppUser actor, long orderId,
        long? shiftId, string operationType, IReadOnlyList<long> paymentIds, decimal amount)
    {
        var order = ReadOrder(connection, transaction, orderId);
        var items = ReadOrderItems(connection, transaction, orderId);
        var payments = ReadPayments(connection, transaction, paymentIds);
        if (payments.Count != paymentIds.Count || payments.Any(x => x.UserId != actor.Id || x.ShiftId != shiftId))
            throw new InvalidOperationException("Платёжные строки не совпадают с исполнителем или текущей сменой.");
        var existingSourcePayments = ReadSourcePayments(connection, transaction, orderId)
            .Where(x => !paymentIds.Contains(x.PaymentId)).ToArray();
        if (existingSourcePayments.Any(x => x.FiscalOperationId is null ||
            x.FiscalStatus is not ("Confirmed" or "ManuallyConfirmed") ||
            string.IsNullOrWhiteSpace(x.FiscalDocumentNumber)))
            throw new InvalidOperationException("Предыдущая оплата не подтверждена фискально. Новые платежи по заказу временно заблокированы до сверки.");
        decimal priorRefunds;
        using (var refundQuery = connection.CreateCommand())
        {
            refundQuery.Transaction = transaction;
            refundQuery.CommandText = "SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM Refunds WHERE OrderId=$order";
            refundQuery.Parameters.AddWithValue("$order", orderId);
            priorRefunds = Convert.ToDecimal(refundQuery.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        var priorNet = decimal.Round(existingSourcePayments.Sum(x => x.Amount) - priorRefunds, 2, MidpointRounding.AwayFromZero);
        var paymentMethod = decimal.Round(priorNet + amount, 2, MidpointRounding.AwayFromZero) >= order.Total
            ? "FullPrepayment" : "PartialPrepayment";
        var operationAt = payments.Min(x => x.CreatedAt);
        var prepayment = ReadPrepaymentDocument(connection, transaction, orderId);
        var document = new FiscalDocumentSnapshot(1, operationType, orderId, order.OrderNumber,
            operationAt, amount, order.PickupType, order.Subtotal, order.Discount, order.DiscountPercent,
            order.DiscountDetails, order.DeliveryFee, order.Total, items,
            payments.Select(x => new FiscalPaymentPartSnapshot(x.Method, x.Amount, x.CashReceived,
                x.CashApplied, x.Change, x.Id, x.CreatedAt)).ToArray(),
            Array.Empty<FiscalRefundPartSnapshot>(), Array.Empty<FiscalReturnLineSnapshot>(),
            Array.Empty<FiscalSourcePaymentSnapshot>(), shiftId, actor.Id, ReadUserName(connection, transaction, actor.Id),
            paymentIds.ToArray(), null, prepayment.Id, prepayment.Number,
            ReadTaxAttributes(connection, transaction, paymentMethod));
        var payload = JsonSerializer.Serialize(document, JsonOptions);
        return (payload, FiscalRepository.ComputeSnapshotHash(payload), document);
    }

    public static (string Payload, string Hash, FiscalDocumentSnapshot Document) BuildBalance(
        SqliteConnection connection, SqliteTransaction? transaction, AppUser actor, long orderId,
        long? shiftId, IReadOnlyList<long>? finalPaymentIds = null)
    {
        finalPaymentIds ??= Array.Empty<long>();
        var order = ReadOrder(connection, transaction, orderId);
        var items = ReadOrderItems(connection, transaction, orderId);
        var allStoredPayments = ReadSourcePayments(connection, transaction, orderId);
        var finalPaymentIdSet = finalPaymentIds.ToHashSet();
        var previousPayments = allStoredPayments.Where(x => !finalPaymentIdSet.Contains(x.PaymentId)).ToArray();
        var currentPayments = finalPaymentIds.Count == 0
            ? Array.Empty<PaymentData>()
            : ReadPayments(connection, transaction, finalPaymentIds).ToArray();
        if (currentPayments.Length != finalPaymentIds.Count ||
            currentPayments.Any(x => x.UserId != actor.Id || x.ShiftId != shiftId))
            throw new InvalidOperationException("Платежи окончательного расчёта не совпадают с кассиром или текущей сменой.");

        if (previousPayments.Any(x => x.FiscalOperationId is null ||
            x.FiscalStatus is not ("Confirmed" or "ManuallyConfirmed") ||
            string.IsNullOrWhiteSpace(x.FiscalDocumentNumber)))
            throw new InvalidOperationException("Не все предыдущие предоплаты подтверждены фискально. Выдача заблокирована до сверки чеков.");

        var prepaymentDocuments = ReadPrepaymentDocuments(connection, transaction, orderId);
        var expectedPrepaymentOperations = previousPayments.Select(x => x.FiscalOperationId!.Value).Distinct().Count();
        if (prepaymentDocuments.Count != expectedPrepaymentOperations)
            throw new InvalidOperationException("Не удалось сопоставить все подтверждённые чеки предоплаты. Выдача заблокирована.");

        decimal refunds;
        using (var refundQuery = connection.CreateCommand())
        {
            refundQuery.Transaction = transaction;
            refundQuery.CommandText = "SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM Refunds WHERE OrderId=$order";
            refundQuery.Parameters.AddWithValue("$order", orderId);
            refunds = Convert.ToDecimal(refundQuery.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        var previousNet = decimal.Round(previousPayments.Sum(x => x.Amount) - refunds, 2, MidpointRounding.AwayFromZero);
        var currentAmount = decimal.Round(currentPayments.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var settled = decimal.Round(previousNet + currentAmount, 2, MidpointRounding.AwayFromZero);
        if (settled != order.Total)
            throw new InvalidOperationException($"Окончательный расчёт не сходится с суммой заказа. Оплачено с учётом возвратов: {settled:0.00} ₽, итог: {order.Total:0.00} ₽.");

        var currentParts = currentPayments.Select(x => new FiscalPaymentPartSnapshot(
            x.Method, x.Amount, x.CashReceived, x.CashApplied, x.Change, x.Id, x.CreatedAt)).ToArray();
        var paymentParts = new List<FiscalPaymentPartSnapshot>();
        if (previousNet > 0m)
            paymentParts.Add(new FiscalPaymentPartSnapshot("PrepaymentOffset", previousNet, 0m, previousNet, 0m));
        paymentParts.AddRange(currentParts);

        var allSourcePayments = previousPayments.Concat(currentPayments.Select(x =>
            new FiscalSourcePaymentSnapshot(x.Id, x.Method, x.Amount, x.CashReceived, x.CashApplied,
                x.Change, x.CreatedAt, x.ShiftId, null, null, null, null))).ToArray();
        var operationAt = DateTimeOffset.Now;
        var document = new FiscalDocumentSnapshot(2, "PaymentBalance", orderId, order.OrderNumber,
            operationAt, order.Total, order.PickupType, order.Subtotal, order.Discount, order.DiscountPercent,
            order.DiscountDetails, order.DeliveryFee, order.Total, items, paymentParts,
            Array.Empty<FiscalRefundPartSnapshot>(), Array.Empty<FiscalReturnLineSnapshot>(),
            allSourcePayments, shiftId, actor.Id, ReadUserName(connection, transaction, actor.Id),
            finalPaymentIds.ToArray(), null,
            prepaymentDocuments.LastOrDefault()?.FiscalDocumentId,
            prepaymentDocuments.LastOrDefault()?.FiscalDocumentNumber,
            ReadTaxAttributes(connection, transaction, "FullPayment"), prepaymentDocuments);
        var payload = JsonSerializer.Serialize(document, JsonOptions);
        return (payload, FiscalRepository.ComputeSnapshotHash(payload), document);
    }

    public static (string Payload, string Hash, FiscalDocumentSnapshot Document) BuildRefund(
        SqliteConnection connection, SqliteTransaction? transaction, AppUser actor, long orderId,
        long refundId, long? shiftId, decimal amount, string method,
        IReadOnlyList<RefundSplitEntry> splits)
    {
        var order = ReadOrder(connection, transaction, orderId);
        var items = ReadOrderItems(connection, transaction, orderId);
        var refund = ReadRefund(connection, transaction, refundId);
        if (refund.OrderId != orderId || refund.UserId != actor.Id || refund.ShiftId != shiftId ||
            refund.Amount != amount || refund.Method != method)
            throw new InvalidOperationException("Сохранённый возврат не совпадает с параметрами фискальной операции.");

        var actualSplits = ReadRefundSplits(connection, transaction, refundId);
        if (actualSplits.Count == 0) actualSplits = splits.ToList();
        if (!actualSplits.SequenceEqual(splits))
            throw new InvalidOperationException("Разбивка фискального возврата не совпадает с RefundSplits.");

        var sourcePayments = ReadSourcePayments(connection, transaction, orderId);
        var returnItems = ReadRefundItems(connection, transaction, refundId, order, items, amount);
        var prepayment = ReadPrepaymentDocument(connection, transaction, orderId);
        var operationType = method == "Mixed" ? "MixedRefund" : "Refund";
        var document = new FiscalDocumentSnapshot(1, operationType, orderId, order.OrderNumber,
            refund.CreatedAt, amount, order.PickupType, order.Subtotal, order.Discount, order.DiscountPercent,
            order.DiscountDetails, order.DeliveryFee, order.Total, items,
            Array.Empty<FiscalPaymentPartSnapshot>(),
            actualSplits.Select(x => new FiscalRefundPartSnapshot(x.Method, x.Amount)).ToArray(),
            returnItems, sourcePayments, shiftId, actor.Id, ReadUserName(connection, transaction, actor.Id),
            Array.Empty<long>(), refundId, prepayment.Id, prepayment.Number,
            ReadTaxAttributes(connection, transaction));
        var payload = JsonSerializer.Serialize(document, JsonOptions);
        return (payload, FiscalRepository.ComputeSnapshotHash(payload), document);
    }

    public static FiscalTaxAttributesSnapshot ReadTaxAttributesForPreflight(SqliteConnection connection) =>
        ReadTaxAttributes(connection, null);

    private static FiscalTaxAttributesSnapshot ReadTaxAttributes(
        SqliteConnection connection, SqliteTransaction? transaction, string? paymentMethod = null)
    {
        string Read(string key)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT Value FROM AppSettings WHERE Key=$key LIMIT 1";
            command.Parameters.AddWithValue("$key", key);
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
        }

        var taxSystem = Read("FiscalTaxSystem");
        var vatMode = Read("FiscalVatMode");
        var subjectType = Read("FiscalSubjectType");
        var operatorName = Read("AtolOperatorName");
        var operatorInn = Read("AtolOperatorInn");
        var deviceId = Read("AtolDeviceId");
        var configured = !string.IsNullOrWhiteSpace(taxSystem) &&
            !string.IsNullOrWhiteSpace(vatMode) && !string.IsNullOrWhiteSpace(subjectType) &&
            !string.IsNullOrWhiteSpace(deviceId);
        return new FiscalTaxAttributesSnapshot(
            configured ? "Configured" : "NotConfigured",
            string.IsNullOrWhiteSpace(taxSystem) ? null : taxSystem,
            string.IsNullOrWhiteSpace(vatMode) ? null : vatMode,
            string.IsNullOrWhiteSpace(subjectType) ? null : subjectType,
            paymentMethod,
            string.IsNullOrWhiteSpace(operatorName) ? null : operatorName,
            string.IsNullOrWhiteSpace(operatorInn) ? null : operatorInn,
            string.IsNullOrWhiteSpace(deviceId) ? null : deviceId);
    }

    private static OrderData ReadOrder(SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT OrderNumber,PickupType,COALESCE(SubtotalAmount,'0'),COALESCE(DiscountAmount,'0'),
COALESCE(DiscountPercent,'0'),COALESCE(DiscountDetails,''),COALESCE(DeliveryFee,'0'),COALESCE(TotalAmount,'0')
FROM Orders WHERE Id=$id";
        command.Parameters.AddWithValue("$id", orderId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Заказ фискального снимка не найден.");
        return new OrderData(reader.GetString(0), reader.GetString(1), Money(reader.GetString(2)),
            Money(reader.GetString(3)), Money(reader.GetString(4)), reader.GetString(5),
            Money(reader.GetString(6)), Money(reader.GetString(7)));
    }

    private static IReadOnlyList<FiscalOrderLineSnapshot> ReadOrderItems(
        SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        var storedItems = new List<(long Id, string Name, int Quantity, decimal BasePrice, decimal ModifiersTotal, decimal LineTotal)>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT Id,DishName,Quantity,BasePrice,ModifiersTotal,LineTotal
FROM OrderItems WHERE OrderId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", orderId);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                storedItems.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2),
                    Money(reader.GetString(3)), Money(reader.GetString(4)), Money(reader.GetString(5))));
        }
        return storedItems.Select(item => new FiscalOrderLineSnapshot(item.Id, item.Name, item.Quantity,
            item.BasePrice, item.ModifiersTotal, item.LineTotal,
            ReadModifiers(connection, transaction, item.Id))).ToArray();
    }

    private static IReadOnlyList<FiscalModifierSnapshot> ReadModifiers(
        SqliteConnection connection, SqliteTransaction? transaction, long orderItemId)
    {
        var modifiers = new List<FiscalModifierSnapshot>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT ModifierId,ModifierName,Price FROM OrderItemModifiers WHERE OrderItemId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", orderItemId);
        using var reader = command.ExecuteReader();
        while (reader.Read()) modifiers.Add(new FiscalModifierSnapshot(reader.GetInt64(0), reader.GetString(1), Money(reader.GetString(2))));
        return modifiers;
    }

    private static IReadOnlyList<PaymentData> ReadPayments(
        SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<long> paymentIds)
    {
        var rows = new List<PaymentData>();
        for (var index = 0; index < paymentIds.Count; index++)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = @"SELECT Id,Method,Amount,CashReceivedAmount,CashAppliedAmount,ChangeAmount,
CreatedAt,CreatedByUserId,ShiftId FROM Payments WHERE Id=$id AND IsVoided=0";
            command.Parameters.AddWithValue("$id", paymentIds[index]);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Платёж для фискального снимка не найден.");
            rows.Add(new PaymentData(reader.GetInt64(0), reader.GetString(1), Money(reader.GetString(2)),
                Money(reader.GetString(3)), Money(reader.GetString(4)), Money(reader.GetString(5)),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture), reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetInt64(8)));
        }
        return rows;
    }

    private static IReadOnlyList<FiscalSourcePaymentSnapshot> ReadSourcePayments(
        SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        var rows = new List<FiscalSourcePaymentSnapshot>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT p.Id,p.Method,p.Amount,p.CashReceivedAmount,p.CashAppliedAmount,p.ChangeAmount,p.CreatedAt,p.ShiftId,
fp.FiscalOperationId,f.Status,d.FiscalDocumentNumber,d.IsTestDocument
FROM Payments p
LEFT JOIN FiscalOperationPayments fp ON fp.PaymentId=p.Id
LEFT JOIN FiscalOperations f ON f.Id=fp.FiscalOperationId
LEFT JOIN FiscalDocuments d ON d.FiscalOperationId=f.Id
WHERE p.OrderId=$order AND p.IsVoided=0 ORDER BY p.Id";
        command.Parameters.AddWithValue("$order", orderId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new FiscalSourcePaymentSnapshot(reader.GetInt64(0), reader.GetString(1), Money(reader.GetString(2)),
                Money(reader.GetString(3)), Money(reader.GetString(4)), Money(reader.GetString(5)),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.IsDBNull(8) ? null : reader.GetInt64(8),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetInt64(11) == 1));
        return rows;
    }

    private static IReadOnlyList<RefundSplitEntry> ReadRefundSplits(
        SqliteConnection connection, SqliteTransaction? transaction, long refundId)
    {
        var rows = new List<RefundSplitEntry>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Method,Amount FROM RefundSplits WHERE RefundId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", refundId);
        using var reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(new RefundSplitEntry(reader.GetString(0), Money(reader.GetString(1))));
        return rows;
    }

    private static IReadOnlyList<FiscalReturnLineSnapshot> ReadRefundItems(
        SqliteConnection connection, SqliteTransaction? transaction, long refundId, OrderData order,
        IReadOnlyList<FiscalOrderLineSnapshot> orderItems, decimal refundAmount)
    {
        var requested = new List<(long ItemId, int Quantity)>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT OrderItemId,Quantity FROM RefundItems WHERE RefundId=$id ORDER BY OrderItemId";
            command.Parameters.AddWithValue("$id", refundId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) requested.Add((reader.GetInt64(0), reader.GetInt32(1)));
        }
        var returned = new List<(FiscalOrderLineSnapshot Item, int Quantity, int AlreadyRefunded, decimal Gross)>();
        foreach (var request in requested)
        {
            var item = orderItems.SingleOrDefault(x => x.OrderItemId == request.ItemId)
                ?? throw new InvalidOperationException("Позиция возврата отсутствует в исходном заказе.");
            using var previous = connection.CreateCommand();
            previous.Transaction = transaction;
            previous.CommandText = @"SELECT COALESCE(SUM(ri.Quantity),0) FROM RefundItems ri
JOIN Refunds r ON r.Id=ri.RefundId WHERE ri.OrderItemId=$item AND r.Id<>$refund";
            previous.Parameters.AddWithValue("$item", request.ItemId);
            previous.Parameters.AddWithValue("$refund", refundId);
            var already = Convert.ToInt32(previous.ExecuteScalar(), CultureInfo.InvariantCulture);
            var before = decimal.Round(item.GrossLineTotal * already / item.Quantity, 2, MidpointRounding.AwayFromZero);
            var after = decimal.Round(item.GrossLineTotal * (already + request.Quantity) / item.Quantity, 2, MidpointRounding.AwayFromZero);
            returned.Add((item, request.Quantity, already, decimal.Round(after - before, 2, MidpointRounding.AwayFromZero)));
        }
        if (returned.Count == 0) return Array.Empty<FiscalReturnLineSnapshot>();

        var netFactor = order.Subtotal <= 0m ? 1m : Math.Max(0m, (order.Subtotal - order.Discount) / order.Subtotal);
        var lineAmounts = returned.Select(x => decimal.Round(x.Gross * netFactor, 2, MidpointRounding.AwayFromZero)).ToArray();
        var adjustment = decimal.Round(refundAmount - lineAmounts.Sum(), 2, MidpointRounding.AwayFromZero);
        lineAmounts[^1] = decimal.Round(lineAmounts[^1] + adjustment, 2, MidpointRounding.AwayFromZero);

        return returned.Select((entry, index) => new FiscalReturnLineSnapshot(entry.Item.OrderItemId,
            entry.Item.Name, entry.Item.Quantity, entry.Quantity, entry.Gross,
            decimal.Round(entry.Gross - lineAmounts[index], 2, MidpointRounding.AwayFromZero),
            lineAmounts[index], entry.Item.Modifiers)).ToArray();
    }

    private static RefundData ReadRefund(SqliteConnection connection, SqliteTransaction? transaction, long refundId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT OrderId,Amount,Method,CreatedAt,CreatedByUserId,ShiftId FROM Refunds WHERE Id=$id";
        command.Parameters.AddWithValue("$id", refundId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Возврат для фискального снимка не найден.");
        return new RefundData(reader.GetInt64(0), Money(reader.GetString(1)), reader.GetString(2),
            DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture), reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5));
    }

    private static IReadOnlyList<FiscalPrepaymentDocumentSnapshot> ReadPrepaymentDocuments(
        SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        var result = new List<FiscalPrepaymentDocumentSnapshot>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT f.Id,d.Id,d.FiscalDocumentNumber,CAST(f.Amount AS NUMERIC),COALESCE(d.RegisteredAt,f.CreatedAt)
FROM FiscalOperations f
JOIN FiscalDocuments d ON d.FiscalOperationId=f.Id
WHERE f.OrderId=$order AND f.OperationType='PaymentPrepayment'
AND f.Status IN ('Confirmed','ManuallyConfirmed') AND d.Status IN ('Confirmed','ManuallyConfirmed')
ORDER BY f.CreatedAt,f.Id";
        command.Parameters.AddWithValue("$order", orderId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new FiscalPrepaymentDocumentSnapshot(reader.GetInt64(0), reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)));
        return result;
    }

    private static (long? Id, string? Number) ReadPrepaymentDocument(
        SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT d.Id,d.FiscalDocumentNumber FROM FiscalOperations f
JOIN FiscalDocuments d ON d.FiscalOperationId=f.Id
WHERE f.OrderId=$order AND f.OperationType='PaymentPrepayment' AND f.Status IN ('Confirmed','ManuallyConfirmed') AND d.Status IN ('Confirmed','ManuallyConfirmed')
ORDER BY f.CreatedAt DESC,f.Id DESC LIMIT 1";
        command.Parameters.AddWithValue("$order", orderId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : (null, null);
    }

    private static string ReadUserName(SqliteConnection connection, SqliteTransaction? transaction, long userId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT DisplayName FROM Users WHERE Id=$id";
        command.Parameters.AddWithValue("$id", userId);
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static decimal Money(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    private sealed record OrderData(string OrderNumber, string PickupType, decimal Subtotal, decimal Discount,
        decimal DiscountPercent, string DiscountDetails, decimal DeliveryFee, decimal Total);
    private sealed record PaymentData(long Id, string Method, decimal Amount, decimal CashReceived,
        decimal CashApplied, decimal Change, DateTimeOffset CreatedAt, long UserId, long? ShiftId);
    private sealed record RefundData(long OrderId, decimal Amount, string Method, DateTimeOffset CreatedAt,
        long UserId, long? ShiftId);
}
