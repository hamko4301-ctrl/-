using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record RefundEntry(long Id, decimal Amount, string Method, DateTimeOffset CreatedAt,
    string CashierName, string Reason, IReadOnlyList<RefundSplitEntry> Splits);
public sealed record RefundSplitEntry(string Method, decimal Amount);
public sealed record RefundSummary(long OrderId, string OrderNumber, decimal Total, decimal Paid,
    decimal Refunded, decimal Refundable, IReadOnlyList<RefundEntry> History);
public sealed record RefundItemRequest(long OrderItemId, int Quantity);
public sealed record RefundableOrderItem(long OrderItemId, string Name, int SoldQuantity, int RefundedQuantity, decimal LineTotal)
{
    public int AvailableQuantity => SoldQuantity - RefundedQuantity;
}
public sealed record RefundResult(long RefundId, decimal Amount, decimal RefundedTotal,
    decimal RefundableRemaining, bool WasAlreadyRegistered);

/// <summary>Возвраты хранятся отдельными неизменяемыми операциями; исходные платежи и заказ не удаляются.</summary>
public static class RefundRepository
{
    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "Cash", "Card", "Transfer", "Mixed" };
    private static decimal ReadMoney(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);
    private static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Stamp(DateTimeOffset v) => v.ToString("O", CultureInfo.InvariantCulture);

    public static RefundSummary GetSummary(AppUser actor, long orderId)
    {
        RequireRefundRole(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.OrderNumber,o.TotalAmount,
 (SELECT COALESCE(SUM(CAST(p.Amount AS NUMERIC)),0) FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),
 (SELECT COALESCE(SUM(CAST(r.Amount AS NUMERIC)),0) FROM Refunds r WHERE r.OrderId=o.Id)
 FROM Orders o WHERE o.Id=$id";
        q.Parameters.AddWithValue("$id", orderId);
        using var r = q.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("Заказ не найден.");
        var number = r.GetString(0); var total = ReadMoney(r.GetString(1));
        var paid = decimal.Round(Convert.ToDecimal(r.GetValue(2), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        var refunded = decimal.Round(Convert.ToDecimal(r.GetValue(3), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        r.Close();
        var history = GetHistoryInternal(c, orderId);
        return new RefundSummary(orderId, number, total, paid, refunded, Math.Max(0m, paid - refunded), history);
    }

    public static IReadOnlyList<RefundableOrderItem> GetRefundableItems(AppUser actor, long orderId)
    {
        RequireRefundRole(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open(); using var q = c.CreateCommand();
        q.CommandText = @"SELECT oi.Id,oi.DishName,oi.Quantity,COALESCE((SELECT SUM(ri.Quantity) FROM RefundItems ri WHERE ri.OrderItemId=oi.Id),0),oi.LineTotal
 FROM OrderItems oi WHERE oi.OrderId=$order ORDER BY oi.Id";
        q.Parameters.AddWithValue("$order", orderId); using var r = q.ExecuteReader(); var rows = new List<RefundableOrderItem>();
        while (r.Read()) rows.Add(new RefundableOrderItem(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), ReadMoney(r.GetString(4))));
        return rows;
    }

    public static RefundResult CreateItemRefund(AppUser actor, long orderId, IReadOnlyList<RefundItemRequest> items,
        string method, string refundKey, string? reason, IReadOnlyList<RefundSplitEntry>? splits = null)
    {
        RequireRefundRole(actor);
        var normalizedReason = reason?.Trim() ?? string.Empty;
        if (items.Count == 0) throw new ArgumentException("Выберите хотя бы одну позицию для возврата.");

        using (var c = new SqliteConnection(Database.ConnectionString))
        {
            c.Open();
            using var replay = c.CreateCommand();
            replay.CommandText = @"SELECT OrderId,Amount,Method,CreatedByUserId,COALESCE(Reason,'')
 FROM Refunds WHERE RefundKey=$key";
            replay.Parameters.AddWithValue("$key", refundKey);
            using var r = replay.ExecuteReader();
            if (r.Read())
            {
                if (r.GetInt64(0) != orderId || r.GetString(2) != method ||
                    r.IsDBNull(3) || r.GetInt64(3) != actor.Id || r.GetString(4) != normalizedReason)
                    throw new InvalidOperationException("Ключ возврата уже использован для другой операции.");

                var replayAmount = ReadMoney(r.GetString(1));
                r.Close();
                return CreateRefund(actor, orderId, replayAmount, method, refundKey, normalizedReason, splits, items);
            }
        }

        var amount = CalculateItemRefundAmount(actor, orderId, items);
        if (amount <= 0m) throw new InvalidOperationException("Стоимость выбранных позиций после скидки равна нулю.");
        return CreateRefund(actor, orderId, amount, method, refundKey, normalizedReason, splits, items);
    }

    public static decimal CalculateItemRefundAmount(AppUser actor, long orderId,
        IReadOnlyList<RefundItemRequest> items)
    {
        RequireRefundRole(actor);
        if (items is null || items.Count == 0)
            throw new ArgumentException("Выберите хотя бы одну позицию для возврата.");

        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        decimal subtotal;
        decimal discount;
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT SubtotalAmount,DiscountAmount FROM Orders WHERE Id=$id";
            q.Parameters.AddWithValue("$id", orderId);
            using var r = q.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Заказ не найден.");
            subtotal = ReadMoney(r.GetString(0));
            discount = ReadMoney(r.GetString(1));
        }

        var all = GetRefundableItems(actor, orderId).ToDictionary(x => x.OrderItemId);
        decimal grossBefore = 0m;
        decimal grossAfter = 0m;
        foreach (var item in items)
        {
            if (!all.TryGetValue(item.OrderItemId, out var line) || item.Quantity <= 0 || item.Quantity > line.AvailableQuantity)
                throw new InvalidOperationException("Выбрано недопустимое количество для возврата.");

            var alreadyRefunded = line.RefundedQuantity;
            var afterRefunded = alreadyRefunded + item.Quantity;
            grossBefore = decimal.Round(grossBefore + decimal.Round(line.LineTotal * alreadyRefunded / line.SoldQuantity,
                2, MidpointRounding.AwayFromZero), 2, MidpointRounding.AwayFromZero);
            grossAfter = decimal.Round(grossAfter + decimal.Round(line.LineTotal * afterRefunded / line.SoldQuantity,
                2, MidpointRounding.AwayFromZero), 2, MidpointRounding.AwayFromZero);
        }

        var netFactor = subtotal <= 0m ? 1m : Math.Max(0m, (subtotal - discount) / subtotal);
        var netBefore = decimal.Round(grossBefore * netFactor, 2, MidpointRounding.AwayFromZero);
        var netAfter = decimal.Round(grossAfter * netFactor, 2, MidpointRounding.AwayFromZero);
        var amount = decimal.Round(netAfter - netBefore, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m) throw new InvalidOperationException("Стоимость выбранных позиций после скидки равна нулю.");
        return amount;
    }

    public static IReadOnlyList<RefundEntry> GetHistory(AppUser actor, long orderId)
    {
        RequireRefundRole(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        return GetHistoryInternal(c, orderId);
    }

    /// <summary>
    /// Регистрирует возврат. Для Mixed суммы в splits обязаны в точности равняться сумме возврата.
    /// itemRequests необязательны; если переданы, проверяется невыданное ранее количество каждой позиции.
    /// </summary>
    public static RefundResult CreateRefund(AppUser actor, long orderId, decimal amount, string method,
        string refundKey, string reason, IReadOnlyList<RefundSplitEntry>? splits = null,
        IReadOnlyList<RefundItemRequest>? itemRequests = null)
    {
        RequireRefundRole(actor);
        amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m) throw new ArgumentOutOfRangeException(nameof(amount), "Сумма возврата должна быть больше нуля.");
        if (!Methods.Contains(method)) throw new ArgumentException("Неизвестный способ возврата.");
        if (string.IsNullOrWhiteSpace(refundKey) || refundKey.Length > 80) throw new ArgumentException("Некорректный ключ операции возврата.");
        reason = (reason ?? string.Empty).Trim();
        if (reason.Length > 300) throw new ArgumentException("Причина возврата не должна превышать 300 символов.");
        var normalizedSplits = (splits ?? Array.Empty<RefundSplitEntry>())
            .Select(x => new RefundSplitEntry(x.Method, decimal.Round(x.Amount, 2, MidpointRounding.AwayFromZero))).ToArray();
        if (method == "Mixed")
        {
            if (normalizedSplits.Length < 2 || normalizedSplits.Any(x => !Methods.Contains(x.Method) || x.Method == "Mixed" || x.Amount <= 0m))
                throw new ArgumentException("Для смешанного возврата укажите не менее двух положительных сумм по способам возврата.");
            if (normalizedSplits.Sum(x => x.Amount) != amount) throw new ArgumentException("Суммы частей смешанного возврата должны совпадать с общей суммой.");
        }
        else if (normalizedSplits.Length > 0) throw new ArgumentException("Разбивка допустима только для смешанного возврата.");
        var requested = (itemRequests ?? Array.Empty<RefundItemRequest>()).ToArray();
        if (requested.Any(x => x.Quantity <= 0) || requested.GroupBy(x => x.OrderItemId).Any(g => g.Count() > 1))
            throw new ArgumentException("Количество должно быть положительным, позиции не должны повторяться.");

        if (!HasExistingRefundKey(refundKey))
            FiscalOperationCoordinator.EnsureReadyForFinancialOperation();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using (var begin = c.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }
        try
        {
        using (var cancelled = c.CreateCommand())
        {
            cancelled.CommandText="SELECT IsCancelled FROM Orders WHERE Id=$id";
            cancelled.Parameters.AddWithValue("$id",orderId);
            var value=cancelled.ExecuteScalar();
            if(value is not null && Convert.ToInt64(value,CultureInfo.InvariantCulture)!=0)
                throw new InvalidOperationException("Отменённый заказ нельзя вернуть повторно. Сначала проверьте существующую историю возвратов.");
        }
        using (var duplicate = c.CreateCommand())
        {
            duplicate.CommandText = "SELECT Id,OrderId,Amount,Method,CreatedByUserId,COALESCE(Reason,'') FROM Refunds WHERE RefundKey=$key";
            duplicate.Parameters.AddWithValue("$key", refundKey);
            using var dr = duplicate.ExecuteReader();
            if (dr.Read())
            {
                if (dr.GetInt64(1) != orderId || ReadMoney(dr.GetString(2)) != amount || dr.GetString(3) != method ||
                    dr.IsDBNull(4) || dr.GetInt64(4) != actor.Id || dr.GetString(5) != reason)
                    throw new InvalidOperationException("Ключ возврата уже использован для другой операции.");
                var id = dr.GetInt64(0); dr.Close();
                var existingSplits = new List<RefundSplitEntry>();
                using (var sq = c.CreateCommand())
                {
                    sq.CommandText = "SELECT Method,Amount FROM RefundSplits WHERE RefundId=$id ORDER BY Method,Amount";
                    sq.Parameters.AddWithValue("$id", id); using var sr = sq.ExecuteReader();
                    while (sr.Read()) existingSplits.Add(new RefundSplitEntry(sr.GetString(0), ReadMoney(sr.GetString(1))));
                }
                existingSplits = existingSplits.OrderBy(x => x.Method, StringComparer.Ordinal).ThenBy(x => x.Amount).ToList();
                var expectedSplits = normalizedSplits.OrderBy(x => x.Method, StringComparer.Ordinal).ThenBy(x => x.Amount).ToArray();
                if (!existingSplits.SequenceEqual(expectedSplits))
                    throw new InvalidOperationException("Ключ возврата уже использован с другой разбивкой суммы.");
                var existingItems = new List<RefundItemRequest>();
                using (var iq = c.CreateCommand())
                {
                    iq.CommandText = "SELECT OrderItemId,Quantity FROM RefundItems WHERE RefundId=$id ORDER BY OrderItemId";
                    iq.Parameters.AddWithValue("$id", id); using var ir = iq.ExecuteReader();
                    while (ir.Read()) existingItems.Add(new RefundItemRequest(ir.GetInt64(0), ir.GetInt32(1)));
                }
                var expectedItems = requested.OrderBy(x => x.OrderItemId).ToArray();
                if (!existingItems.SequenceEqual(expectedItems))
                    throw new InvalidOperationException("Ключ возврата уже использован с другим набором позиций.");
                var sums = ReadTotals(c, orderId);
                using (var commit = c.CreateCommand()) { commit.CommandText = "COMMIT"; commit.ExecuteNonQuery(); }
                return new RefundResult(id, amount, sums.Refunded, Math.Max(0m, sums.Paid - sums.Refunded), true);
            }
        }

        var totals = ReadTotals(c, orderId);
        if (amount > totals.Paid - totals.Refunded)
            throw new InvalidOperationException($"Возврат превышает доступную сумму ({Math.Max(0m, totals.Paid - totals.Refunded):0.00} ₽).");

        var methodRefunds = method == "Mixed"
            ? normalizedSplits
            : new[] { new RefundSplitEntry(method, amount) };

        var methodAvailability = GetMethodRefundAvailability(c, orderId);
        foreach (var methodRefund in methodRefunds)
        {
            if (!methodAvailability.TryGetValue(methodRefund.Method, out var available) || methodRefund.Amount > available)
                throw new InvalidOperationException($"Возврат способом \"{MethodName(methodRefund.Method)}\" превышает доступный остаток ({Math.Max(0m, available):0.00} ₽).");
        }

        foreach (var item in requested)
        {
            using var check = c.CreateCommand();
            check.CommandText = @"SELECT oi.Quantity-COALESCE((SELECT SUM(ri.Quantity) FROM RefundItems ri WHERE ri.OrderItemId=oi.Id),0)
 FROM OrderItems oi WHERE oi.Id=$item AND oi.OrderId=$order";
            check.Parameters.AddWithValue("$item", item.OrderItemId); check.Parameters.AddWithValue("$order", orderId);
            var available = check.ExecuteScalar();
            if (available is null || available is DBNull || Convert.ToInt32(available, CultureInfo.InvariantCulture) < item.Quantity)
                throw new InvalidOperationException("Нельзя вернуть больше блюд, чем было продано и ещё не возвращено.");
        }

        var shiftId = StaffShiftRepository.GetFinancialShiftId(c, null);
        var now = Stamp(DateTimeOffset.Now); long refundId;
        using (var insert = c.CreateCommand())
        {
            insert.CommandText = @"INSERT INTO Refunds(OrderId,Amount,Method,CreatedAt,CreatedByUserId,RefundKey,Reason,ShiftId)
 VALUES($order,$amount,$method,$at,$user,$key,$reason,$shift); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$order", orderId); insert.Parameters.AddWithValue("$amount", Money(amount));
            insert.Parameters.AddWithValue("$method", method); insert.Parameters.AddWithValue("$at", now);
            insert.Parameters.AddWithValue("$user", actor.Id); insert.Parameters.AddWithValue("$key", refundKey);
            insert.Parameters.AddWithValue("$reason", reason);
            insert.Parameters.AddWithValue("$shift", shiftId); refundId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        foreach (var split in normalizedSplits)
        {
            using var part = c.CreateCommand();
            part.CommandText = "INSERT INTO RefundSplits(RefundId,Method,Amount) VALUES($id,$method,$amount)";
            part.Parameters.AddWithValue("$id", refundId); part.Parameters.AddWithValue("$method", split.Method);
            part.Parameters.AddWithValue("$amount", Money(split.Amount)); part.ExecuteNonQuery();
        }
        foreach (var item in requested)
        {
            using var part = c.CreateCommand();
            part.CommandText = "INSERT INTO RefundItems(RefundId,OrderItemId,Quantity) VALUES($refund,$item,$qty)";
            part.Parameters.AddWithValue("$refund", refundId); part.Parameters.AddWithValue("$item", item.OrderItemId);
            part.Parameters.AddWithValue("$qty", item.Quantity); part.ExecuteNonQuery();
        }
        var newRefunded = totals.Refunded + amount;
        var netPaid = Math.Max(0m, totals.Paid - newRefunded);
        var paymentStatus = newRefunded >= totals.Paid ? "Refunded"
            : netPaid >= totals.Total ? "Paid"
            : netPaid > 0m ? "PartiallyPaid" : "Unpaid";
        using (var update = c.CreateCommand())
        {
            update.CommandText = "UPDATE Orders SET PaymentStatus=$status WHERE Id=$id";
            update.Parameters.AddWithValue("$status", paymentStatus);
            update.Parameters.AddWithValue("$id", orderId);
            update.ExecuteNonQuery();
        }
        var fiscalOperationId = FiscalRepository.CreateRefundOperation(c, null, actor, orderId, refundId, shiftId, refundKey,
            amount, method, normalizedSplits.Length > 0 ? normalizedSplits : new[] { new RefundSplitEntry(method, amount) });

        try
        {
            using (var commit = c.CreateCommand())
            {
                commit.CommandText = "COMMIT";
                commit.ExecuteNonQuery();
            }
        }
        catch
        {
            using var rollbackCommit = c.CreateCommand(); rollbackCommit.CommandText = "ROLLBACK"; rollbackCommit.ExecuteNonQuery();
            throw;
        }
        FiscalOperationCoordinator.ProcessCreatedOperation(fiscalOperationId);
        return new RefundResult(refundId, amount, newRefunded, Math.Max(0m, totals.Paid - newRefunded), false);
        }
        catch
        {
            using var rollback = c.CreateCommand(); rollback.CommandText = "ROLLBACK"; rollback.ExecuteNonQuery();
            throw;
        }
    }

    public static IReadOnlyDictionary<string, decimal> GetRefundableMethodBalances(AppUser actor, long orderId)
    {
        RequireRefundRole(actor);
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        return GetMethodRefundAvailability(c, orderId);
    }

    private static Dictionary<string, decimal> GetMethodRefundAvailability(SqliteConnection c, long orderId)
    {
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["Cash"] = 0m,
            ["Card"] = 0m,
            ["Transfer"] = 0m
        };

        foreach (var method in new[] { "Cash", "Card", "Transfer" })
        {
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT
 COALESCE((SELECT SUM(CAST(p.Amount AS NUMERIC)) FROM Payments p
           WHERE p.OrderId=$id AND p.IsVoided=0 AND p.Method=$method),0)
 - COALESCE((SELECT SUM(CAST(rs.Amount AS NUMERIC)) FROM RefundSplits rs
             JOIN Refunds r ON r.Id=rs.RefundId
             WHERE r.OrderId=$id AND rs.Method=$method),0)
 - COALESCE((SELECT SUM(CAST(r.Amount AS NUMERIC)) FROM Refunds r
             WHERE r.OrderId=$id AND r.Method=$method
             AND NOT EXISTS(SELECT 1 FROM RefundSplits rs WHERE rs.RefundId=r.Id)),0)";
            q.Parameters.AddWithValue("$id", orderId);
            q.Parameters.AddWithValue("$method", method);
            result[method] = decimal.Round(Math.Max(0m,
                Convert.ToDecimal(q.ExecuteScalar(), CultureInfo.InvariantCulture)),
                2, MidpointRounding.AwayFromZero);
        }
        return result;
    }

    private static string MethodName(string method) => method switch
    {
        "Cash" => "Наличные",
        "Card" => "Карта",
        "Transfer" => "Перевод",
        _ => method
    };

    private static (decimal Total, decimal Paid, decimal Refunded) ReadTotals(SqliteConnection c, long orderId)
    {
        using (var exists = c.CreateCommand())
        {
            exists.CommandText = "SELECT EXISTS(SELECT 1 FROM Orders WHERE Id=$id)";
            exists.Parameters.AddWithValue("$id", orderId);
            if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Заказ не найден.");
        }
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT
 (SELECT TotalAmount FROM Orders WHERE Id=$id),
 (SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM Payments WHERE OrderId=$id AND IsVoided=0),
 (SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM Refunds WHERE OrderId=$id)";
        q.Parameters.AddWithValue("$id", orderId); using var r = q.ExecuteReader(); r.Read();
        return (ReadMoney(r.GetString(0)), Convert.ToDecimal(r.GetValue(1), CultureInfo.InvariantCulture),
            Convert.ToDecimal(r.GetValue(2), CultureInfo.InvariantCulture));
    }

    private static bool HasExistingRefundKey(string refundKey)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM Refunds WHERE RefundKey=$key)";
        command.Parameters.AddWithValue("$key", refundKey);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    private static IReadOnlyList<RefundEntry> GetHistoryInternal(SqliteConnection c, long orderId)
    {
        var list = new List<RefundEntry>();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT r.Id,r.Amount,r.Method,r.CreatedAt,COALESCE(u.DisplayName,''),COALESCE(r.Reason,'')
 FROM Refunds r LEFT JOIN Users u ON u.Id=r.CreatedByUserId WHERE r.OrderId=$id ORDER BY r.Id DESC";
        q.Parameters.AddWithValue("$id", orderId);
        using var r = q.ExecuteReader();
        var raw = new List<(long Id, decimal Amount, string Method, DateTimeOffset At, string User, string Reason)>();
        while (r.Read()) raw.Add((r.GetInt64(0), ReadMoney(r.GetString(1)), r.GetString(2),
            DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture), r.GetString(4), r.GetString(5)));
        r.Close();
        foreach (var x in raw)
        {
            var splits = new List<RefundSplitEntry>();
            using var sq = c.CreateCommand(); sq.CommandText = "SELECT Method,Amount FROM RefundSplits WHERE RefundId=$id";
            sq.Parameters.AddWithValue("$id", x.Id); using var sr = sq.ExecuteReader();
            while (sr.Read()) splits.Add(new RefundSplitEntry(sr.GetString(0), ReadMoney(sr.GetString(1))));
            list.Add(new RefundEntry(x.Id, x.Amount, x.Method, x.At, x.User, x.Reason, splits));
        }
        return list;
    }

    private static void RequireRefundRole(AppUser actor) => RoleAccess.Require(actor, "Administrator", "Cashier");
}
