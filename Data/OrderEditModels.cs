using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record OrderEditItemSnapshot(
    long Id,
    long DishId,
    string Name,
    string Weight,
    string? PhotoPath,
    int Quantity,
    decimal BasePrice,
    decimal ModifiersTotal,
    decimal LineTotal,
    IReadOnlyList<OrderEditModifierSnapshot> Modifiers);

public sealed record OrderEditModifierSnapshot(long ModifierId, string Name, decimal Price);

public sealed record OrderEditValues(
    long GuestId,
    string PickupType,
    string PickupDate,
    string PickupTime,
    string? DeliveryArea,
    long? DeliveryVillageId,
    string? DeliveryAddress,
    decimal DeliveryFee,
    string? Comment,
    IReadOnlyList<OrderEditItemSnapshot> Items);

public sealed record OrderEditOperationSnapshot(
    long Id,
    string Status,
    string OperationType,
    decimal Amount);

public sealed record OrderEditSnapshot(
    long OrderId,
    string OrderNumber,
    long GuestId,
    string PickupType,
    string PickupDate,
    string PickupTime,
    string CookingStatus,
    string HandoverStatus,
    string PaymentStatus,
    bool IsCancelled,
    string? IssuedAt,
    decimal Subtotal,
    decimal Discount,
    decimal DiscountPercent,
    string DiscountDetails,
    bool WelcomeDiscountApplied,
    decimal LoyaltyDiscountPercent,
    bool BirthdayDiscountApplied,
    decimal Rolling30Spend,
    decimal Total,
    decimal DeliveryFee,
    string? DeliveryArea,
    long? DeliveryVillageId,
    string? DeliveryAddress,
    string? Comment,
    decimal ActivePayments,
    decimal Refunds,
    decimal TotalCommitments,
    int ActivePaymentCount,
    int RefundCount,
    IReadOnlyList<OrderEditItemSnapshot> Items,
    IReadOnlyList<OrderEditOperationSnapshot> FinancialOperations,
    IReadOnlyList<OrderEditOperationSnapshot> FiscalOperations,
    string ExpectedVersion)
{
    public OrderEditValues ToEditableValues() => new(
        GuestId,
        PickupType,
        PickupDate,
        PickupTime,
        DeliveryArea,
        DeliveryVillageId,
        DeliveryAddress,
        DeliveryFee,
        Comment,
        Items);
}

public sealed class OrderEditSession
{
    private bool _closed;

    internal OrderEditSession(long openedByUserId, OrderEditSnapshot snapshot)
    {
        OpenedByUserId = openedByUserId;
        OpenedAt = DateTimeOffset.Now;
        InitialSnapshot = snapshot;
        EditableValues = snapshot.ToEditableValues();
    }

    public long OrderId => InitialSnapshot.OrderId;
    public long OpenedByUserId { get; }
    public DateTimeOffset OpenedAt { get; }
    public OrderEditSnapshot InitialSnapshot { get; }
    public OrderEditValues EditableValues { get; private set; }
    public string ExpectedVersion => InitialSnapshot.ExpectedVersion;
    public bool IsCompleted => _closed;
    public bool IsCancelled { get; private set; }

    public void UpdateEditableValues(OrderEditValues values)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(values);
        if (values.GuestId <= 0) throw new ArgumentOutOfRangeException(nameof(values));
        EditableValues = values;
    }

    public void Complete()
    {
        EnsureOpen();
        _closed = true;
    }

    public void Cancel()
    {
        EnsureOpen();
        IsCancelled = true;
        _closed = true;
    }

    internal void EnsureOpen()
    {
        if (_closed)
            throw new InvalidOperationException("Сессия редактирования уже завершена и не может быть использована повторно.");
    }
}

public sealed record OrderEditEligibilityResult(
    bool IsAllowed,
    string Reason,
    OrderEditSnapshot? Snapshot,
    OrderEditSession? Session = null)
{
    public static OrderEditEligibilityResult Allowed(OrderEditSnapshot snapshot, OrderEditSession? session = null) =>
        new(true, string.Empty, snapshot, session);

    public static OrderEditEligibilityResult Denied(string reason, OrderEditSnapshot? snapshot = null) =>
        new(false, reason, snapshot);
}

public static class OrderEditEligibilityService
{
    private static readonly HashSet<string> FiscalStatuses = new(StringComparer.Ordinal)
    {
        "Created", "Sending", "AwaitingResult", "Unknown", "Confirmed", "Rejected",
        "ManualReview", "ManuallyConfirmed", "VoidedByRollback", "Superseded"
    };

    private static readonly HashSet<string> FinancialStatuses = new(StringComparer.Ordinal)
    {
        "Created", "FiscalPending", "Registered", "Rejected", "Unknown", "ManualReview",
        "ManuallyConfirmed", "CancelledBeforeFiscal", "RollbackRequired", "Superseded"
    };

    public static OrderEditEligibilityResult Open(AppUser actor, long orderId)
    {
        try
        {
            RoleAccess.Require(actor, "Administrator", "Cashier");
            var snapshot = LoadSnapshot(orderId);
            var eligibility = Evaluate(snapshot);
            if (!eligibility.IsAllowed) return eligibility;
            return OrderEditEligibilityResult.Allowed(snapshot, new OrderEditSession(actor.Id, snapshot));
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrderEditEligibilityResult.Denied("Не удалось безопасно проверить заказ. Редактирование запрещено: " + ex.Message);
        }
    }

    public static OrderEditEligibilityResult ValidateCurrent(AppUser actor, OrderEditSession session)
    {
        try
        {
            RoleAccess.Require(actor, "Administrator", "Cashier");
            if (session is null) return OrderEditEligibilityResult.Denied("Сессия редактирования не задана.");
            if (session.OpenedByUserId != actor.Id)
                return OrderEditEligibilityResult.Denied("Сессия редактирования принадлежит другому пользователю.");

            session.EnsureOpen();
            var current = LoadSnapshot(session.OrderId);
            if (!string.Equals(current.ExpectedVersion, session.ExpectedVersion, StringComparison.Ordinal))
                return OrderEditEligibilityResult.Denied("Исходное состояние заказа изменилось. Откройте редактирование заново.", current);

            var eligibility = Evaluate(current);
            return eligibility.IsAllowed
                ? OrderEditEligibilityResult.Allowed(current, session)
                : eligibility;
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("уже завершена", StringComparison.OrdinalIgnoreCase))
        {
            return OrderEditEligibilityResult.Denied(ex.Message);
        }
        catch (Exception ex)
        {
            return OrderEditEligibilityResult.Denied("Не удалось безопасно проверить актуальное состояние заказа. Редактирование запрещено: " + ex.Message);
        }
    }

    internal static OrderEditEligibilityResult Evaluate(OrderEditSnapshot snapshot)
    {
        if (snapshot.IsCancelled)
            return OrderEditEligibilityResult.Denied("Отменённый заказ редактировать нельзя.", snapshot);
        if (string.Equals(snapshot.HandoverStatus, "Issued", StringComparison.Ordinal))
            return OrderEditEligibilityResult.Denied("Выданный или архивный заказ редактировать нельзя.", snapshot);
        if (!string.Equals(snapshot.PaymentStatus, "Unpaid", StringComparison.Ordinal))
            return OrderEditEligibilityResult.Denied("Редактировать можно только неоплаченный заказ.", snapshot);
        if (snapshot.ActivePayments > 0m || snapshot.ActivePaymentCount > 0)
            return OrderEditEligibilityResult.Denied("У заказа обнаружена оплата. Редактирование запрещено.", snapshot);
        if (snapshot.Refunds > 0m || snapshot.RefundCount > 0)
            return OrderEditEligibilityResult.Denied("У заказа обнаружен возврат. Редактирование запрещено.", snapshot);
        if (snapshot.FiscalOperations.Any(x => x.Status is "Unknown" or "ManualReview"))
            return OrderEditEligibilityResult.Denied("У заказа есть фискальная операция Unknown или ManualReview. Редактирование запрещено.", snapshot);
        if (snapshot.FinancialOperations.Any(x => x.Status is "Unknown" or "ManualReview"))
            return OrderEditEligibilityResult.Denied("У заказа есть финансовая операция Unknown или ManualReview. Редактирование запрещено.", snapshot);
        if (snapshot.FiscalOperations.Any(x => !FiscalStatuses.Contains(x.Status)))
            return OrderEditEligibilityResult.Denied("Обнаружен неизвестный статус фискальной операции. Редактирование запрещено.", snapshot);
        if (snapshot.FinancialOperations.Any(x => !FinancialStatuses.Contains(x.Status)))
            return OrderEditEligibilityResult.Denied("Обнаружен неизвестный статус финансовой операции. Редактирование запрещено.", snapshot);
        if (snapshot.FiscalOperations.Any(x => x.Status is not ("Rejected" or "VoidedByRollback" or "Superseded")))
            return OrderEditEligibilityResult.Denied("У заказа есть фискальная операция, результат которой нельзя безопасно игнорировать. Сначала завершите сверку.", snapshot);
        if (snapshot.FinancialOperations.Any(x => x.Status is not ("Rejected" or "CancelledBeforeFiscal" or "Superseded")))
            return OrderEditEligibilityResult.Denied("У заказа есть незавершённая или зарегистрированная финансовая операция. Сначала завершите сверку.", snapshot);

        return OrderEditEligibilityResult.Allowed(snapshot);
    }

    private static OrderEditSnapshot LoadSnapshot(long orderId)
    {
        if (orderId <= 0) throw new ArgumentOutOfRangeException(nameof(orderId));
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        return LoadSnapshot(connection, null, orderId);
    }

    internal static OrderEditSnapshot LoadSnapshot(SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        if (orderId <= 0) throw new ArgumentOutOfRangeException(nameof(orderId));
        using var order = connection.CreateCommand();
        if (transaction is not null) order.Transaction = transaction;
        order.CommandText = @"SELECT Id,OrderNumber,GuestId,PickupType,COALESCE(PickupDate,date(CreatedAt)),PickupTime,
CookingStatus,HandoverStatus,PaymentStatus,IsCancelled,IssuedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
WelcomeDiscountApplied,LoyaltyDiscountPercent,BirthdayDiscountApplied,Rolling30Spend,TotalAmount,
DeliveryFee,DeliveryArea,DeliveryVillageId,DeliveryAddress,Comment
FROM Orders WHERE Id=$id";
        order.Parameters.AddWithValue("$id", orderId);
        using var reader = order.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Заказ не найден.");

        var snapshot = new OrderEditSnapshot(
            reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetInt64(9) != 0,
            reader.IsDBNull(10) ? null : reader.GetString(10), ReadMoney(reader.GetString(11)), ReadMoney(reader.GetString(12)),
            ReadMoney(reader.GetString(13)), reader.GetString(14), reader.GetInt64(15) != 0,
            ReadMoney(reader.GetString(16)), reader.GetInt64(17) != 0, ReadMoney(reader.GetString(18)),
            ReadMoney(reader.GetString(19)), ReadMoney(reader.GetString(20)), reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetInt64(22), reader.IsDBNull(23) ? null : reader.GetString(23),
            reader.IsDBNull(24) ? null : reader.GetString(24), 0m, 0m, 0m, 0, 0,
            Array.Empty<OrderEditItemSnapshot>(), Array.Empty<OrderEditOperationSnapshot>(), Array.Empty<OrderEditOperationSnapshot>(), string.Empty);
        reader.Close();

        var items = LoadItems(connection, transaction, orderId);
        var payments = ReadAmountAndCount(connection, transaction, @"SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0),COUNT(*) FROM Payments WHERE OrderId=$id AND IsVoided=0", orderId);
        var refunds = ReadAmountAndCount(connection, transaction, @"SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0),COUNT(*) FROM Refunds WHERE OrderId=$id", orderId);
        var commitments = ReadSingleAmount(connection, transaction, "SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM PaymentCommitments WHERE OrderId=$id", orderId);
        var financial = LoadOperations(connection, transaction, "FinancialOperations", orderId);
        var fiscal = LoadOperations(connection, transaction, "FiscalOperations", orderId);
        snapshot = snapshot with
        {
            Items = items,
            ActivePayments = payments.Amount,
            ActivePaymentCount = payments.Count,
            Refunds = refunds.Amount,
            TotalCommitments = commitments,
            RefundCount = refunds.Count,
            FinancialOperations = financial,
            FiscalOperations = fiscal
        };
        return snapshot with { ExpectedVersion = ComputeVersion(snapshot) };
    }

    private static IReadOnlyList<OrderEditItemSnapshot> LoadItems(SqliteConnection connection, SqliteTransaction? transaction, long orderId)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = @"SELECT Id,DishId,DishName,Weight,PhotoPath,Quantity,BasePrice,ModifiersTotal,LineTotal
FROM OrderItems WHERE OrderId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", orderId);
        using var reader = command.ExecuteReader();
        var raw = new List<(long Id, long DishId, string Name, string Weight, string? PhotoPath, int Quantity,
            decimal BasePrice, decimal ModifiersTotal, decimal LineTotal)>();
        while (reader.Read()) raw.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5), ReadMoney(reader.GetString(6)),
            ReadMoney(reader.GetString(7)), ReadMoney(reader.GetString(8))));

        return raw.Select(item => new OrderEditItemSnapshot(item.Id, item.DishId, item.Name, item.Weight, item.PhotoPath,
            item.Quantity, item.BasePrice, item.ModifiersTotal, item.LineTotal, LoadModifiers(connection, transaction, item.Id))).ToList();
    }

    private static IReadOnlyList<OrderEditModifierSnapshot> LoadModifiers(SqliteConnection connection, SqliteTransaction? transaction, long itemId)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = "SELECT ModifierId,ModifierName,Price FROM OrderItemModifiers WHERE OrderItemId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", itemId);
        using var reader = command.ExecuteReader();
        var result = new List<OrderEditModifierSnapshot>();
        while (reader.Read()) result.Add(new(reader.GetInt64(0), reader.GetString(1), ReadMoney(reader.GetString(2))));
        return result;
    }

    private static IReadOnlyList<OrderEditOperationSnapshot> LoadOperations(SqliteConnection connection, SqliteTransaction? transaction, string table, long orderId)
    {
        if (table is not ("FinancialOperations" or "FiscalOperations")) throw new ArgumentException("Недопустимая таблица операций.", nameof(table));
        using var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = $"SELECT Id,Status,OperationType,Amount FROM {table} WHERE OrderId=$id ORDER BY Id";
        command.Parameters.AddWithValue("$id", orderId);
        using var reader = command.ExecuteReader();
        var result = new List<OrderEditOperationSnapshot>();
        while (reader.Read()) result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), ReadMoney(reader.GetString(3))));
        return result;
    }

    private static decimal ReadSingleAmount(SqliteConnection connection, SqliteTransaction? transaction, string sql, long orderId)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", orderId);
        return decimal.Round(Convert.ToDecimal(command.ExecuteScalar(), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
    }

    private static (decimal Amount, int Count) ReadAmountAndCount(SqliteConnection connection, SqliteTransaction? transaction, string sql, long orderId)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", orderId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Не удалось прочитать финансовые данные заказа.");
        return (decimal.Round(Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero), reader.GetInt32(1));
    }

    internal static string ComputeVersion(OrderEditSnapshot snapshot)
    {
        var payload = JsonSerializer.Serialize(snapshot with { ExpectedVersion = string.Empty });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static decimal ReadMoney(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}
