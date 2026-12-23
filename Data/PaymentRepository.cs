using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record OrderPaymentSummary(long OrderId, string OrderNumber, string GuestName,
    string PickupType, string CreatedAt, decimal Total, decimal Paid, decimal Remaining, string PaymentStatus)
{
    public string PaymentStatusDisplay => PaymentStatus switch
    {
        "Paid" => "Оплачен",
        "PartiallyPaid" => "Частично оплачен",
        "Refunded" => "Возвращён",
        _ => "Не оплачен"
    };
}
public sealed record PaymentCommitmentSummary(decimal TotalCommitted, decimal Outstanding);
public sealed record PaymentCommitmentEntry(long Id, decimal Amount, DateTimeOffset CreatedAt, string CashierName);
public sealed record PaymentEntry(long Id, string Method, decimal Amount, DateTimeOffset CreatedAt, string CashierName,
    decimal CashReceivedAmount = 0m, decimal CashAppliedAmount = 0m, decimal ChangeAmount = 0m)
{
    public string MethodDisplay => Method switch
    {
        "Cash" => "Наличные",
        "Card" => "Банковская карта",
        "Transfer" => "Перевод",
        _ => Method
    };
}
public sealed record PaymentResult(long PaymentId, decimal Paid, decimal Remaining, string PaymentStatus, bool WasAlreadyRegistered);
public sealed record PaymentPart(string Method, decimal Amount, decimal CashReceivedAmount = 0m,
    decimal CashAppliedAmount = 0m, decimal ChangeAmount = 0m);
public sealed record PaymentBatchResult(IReadOnlyList<PaymentResult> Payments, decimal Paid, decimal Remaining,
    string PaymentStatus, bool WasAlreadyRegistered);

/// <summary>Регистрация платежей. Каждый платёж неизменяем и хранится отдельной строкой.</summary>
public static class PaymentRepository
{
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static decimal ReadMoney(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal)
        { "Cash", "Card" };

    public static IReadOnlyList<OrderPaymentSummary> GetOrders(AppUser actor, bool unpaidOnly = false, bool archivedOnly = false)
    {
        RequireOrderViewer(actor);
        if (actor.Role == "Cook") return GetKitchenOrders(archivedOnly);
        var result = new List<OrderPaymentSummary>();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),o.PickupType,o.CreatedAt,o.TotalAmount,o.PaymentStatus,
            COALESCE((SELECT SUM(CAST(p.Amount AS NUMERIC)) FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),0)
            - COALESCE((SELECT SUM(CAST(f.Amount AS NUMERIC)) FROM Refunds f WHERE f.OrderId=o.Id),0)
            FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId
            WHERE o.IsCancelled=0
              AND ($unpaid=0 OR o.PaymentStatus NOT IN ('Paid','Refunded'))
              AND (($archived=1 AND (o.HandoverStatus='Issued' OR o.IsCancelled=1)) OR ($archived=0 AND o.IsCancelled=0 AND o.HandoverStatus<>'Issued'))
            ORDER BY CASE WHEN o.PaymentStatus='Paid' THEN 1 ELSE 0 END,o.CreatedAt DESC,o.Id DESC";
        q.Parameters.AddWithValue("$unpaid", unpaidOnly ? 1 : 0);
        q.Parameters.AddWithValue("$archived", archivedOnly ? 1 : 0);
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            var total = ReadMoney(r.GetString(5));
            var paid = decimal.Round(Convert.ToDecimal(r.GetValue(7), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
            if (total < 0m || paid < 0m || paid > total) throw new InvalidOperationException("В заказе обнаружено несоответствие платежей и возвратов. Проверьте журнал диагностики.");
            var remaining = Math.Max(0m, decimal.Round(total - paid, 2, MidpointRounding.AwayFromZero));
            result.Add(new OrderPaymentSummary(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),total,paid,remaining,r.GetString(6)));
        }
        return result;
    }

    private static IReadOnlyList<OrderPaymentSummary> GetKitchenOrders(bool archivedOnly)
    {
        var result = new List<OrderPaymentSummary>();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),o.PickupType,o.CreatedAt
            FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId
            WHERE (($archived=1 AND (o.HandoverStatus='Issued' OR o.IsCancelled=1)) OR ($archived=0 AND o.IsCancelled=0 AND o.HandoverStatus<>'Issued'))
            ORDER BY o.CreatedAt DESC,o.Id DESC";
        q.Parameters.AddWithValue("$archived", archivedOnly ? 1 : 0);
        using var r = q.ExecuteReader();
        while (r.Read()) result.Add(new OrderPaymentSummary(r.GetInt64(0), r.GetString(1), r.GetString(2),
            r.GetString(3), r.GetString(4), 0m, 0m, 0m, "—"));
        return result;
    }

    public static OrderPaymentSummary? GetOrder(AppUser actor, long orderId)
    {
        RequireCashier(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),o.PickupType,o.CreatedAt,o.TotalAmount,o.PaymentStatus,
            COALESCE((SELECT SUM(CAST(p.Amount AS NUMERIC)) FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),0)
            - COALESCE((SELECT SUM(CAST(f.Amount AS NUMERIC)) FROM Refunds f WHERE f.OrderId=o.Id),0)
            FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId WHERE o.Id=$id";
        q.Parameters.AddWithValue("$id", orderId);
        using var r = q.ExecuteReader();
        if (!r.Read()) return null;
        var total = ReadMoney(r.GetString(5));
        var paid = decimal.Round(Convert.ToDecimal(r.GetValue(7), CultureInfo.InvariantCulture),2,MidpointRounding.AwayFromZero);
        if (total < 0m || paid < 0m || paid > total) throw new InvalidOperationException("В заказе обнаружено несоответствие итоговой суммы и платежей. Проверьте журнал диагностики.");
        return new OrderPaymentSummary(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),total,paid,
            Math.Max(0m,decimal.Round(total-paid,2,MidpointRounding.AwayFromZero)),r.GetString(6));
    }

    public static IReadOnlyList<PaymentEntry> GetPaymentHistory(AppUser actor, long orderId)
    {
        RequireCashier(actor);
        var result = new List<PaymentEntry>();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT p.Id,p.Method,p.Amount,p.CreatedAt,COALESCE(u.DisplayName,''),
 COALESCE(p.CashReceivedAmount,'0'),COALESCE(p.CashAppliedAmount,'0'),COALESCE(p.ChangeAmount,'0')
            FROM Payments p LEFT JOIN Users u ON u.Id=p.CreatedByUserId
            WHERE p.OrderId=$order AND p.IsVoided=0 ORDER BY p.Id";
        q.Parameters.AddWithValue("$order",orderId);
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            DateTimeOffset at;
            if (!DateTimeOffset.TryParse(r.GetString(3),CultureInfo.InvariantCulture,DateTimeStyles.None,out at)) at=DateTimeOffset.MinValue;
            result.Add(new PaymentEntry(r.GetInt64(0),r.GetString(1),ReadMoney(r.GetString(2)),at,r.GetString(4),
                ReadMoney(r.GetString(5)),ReadMoney(r.GetString(6)),ReadMoney(r.GetString(7))));
        }
        return result;
    }

    public static PaymentCommitmentSummary GetCommitmentSummary(AppUser actor, long orderId)
    {
        RequireCashier(actor);
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM PaymentCommitments WHERE OrderId=$order";
        q.Parameters.AddWithValue("$order", orderId);
        var total = decimal.Round(Convert.ToDecimal(q.ExecuteScalar(), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        var order = GetOrder(actor, orderId) ?? throw new InvalidOperationException("Заказ не найден.");
        // Обещанная сумма остаётся отдельной от фактических платежей и уменьшается
        // по мере поступления реальной оплаты.
        var outstanding = Math.Max(0m, decimal.Round(total - order.Paid, 2, MidpointRounding.AwayFromZero));
        return new PaymentCommitmentSummary(total, outstanding);
    }

    public static IReadOnlyList<PaymentCommitmentEntry> GetCommitmentHistory(AppUser actor, long orderId)
    {
        RequireCashier(actor);
        var result = new List<PaymentCommitmentEntry>();
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT pc.Id,pc.Amount,pc.CreatedAt,COALESCE(u.DisplayName,'')
FROM PaymentCommitments pc LEFT JOIN Users u ON u.Id=pc.CreatedByUserId
WHERE pc.OrderId=$order ORDER BY pc.Id DESC";
        q.Parameters.AddWithValue("$order", orderId);
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            DateTimeOffset at;
            if (!DateTimeOffset.TryParse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
                at = DateTimeOffset.MinValue;
            result.Add(new PaymentCommitmentEntry(r.GetInt64(0), ReadMoney(r.GetString(1)), at, r.GetString(3)));
        }
        return result;
    }

    /// <summary>
    /// Фиксирует только обещанную сумму. Не создаёт Payment, финансовую или фискальную операцию
    /// и не влияет на выручку, остаток фактической оплаты или кассовую смену.
    /// </summary>
    public static PaymentCommitmentSummary RegisterCommitment(AppUser actor, long orderId, decimal amount, string commitmentKey)
    {
        RequireCashier(actor);
        amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m) throw new ArgumentOutOfRangeException(nameof(amount), "Обещанная сумма должна быть больше нуля.");
        commitmentKey = commitmentKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(commitmentKey) || commitmentKey.Length > 80)
            throw new ArgumentException("Некорректный ключ фиксации суммы.");

        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using (var begin = c.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }
        try
        {
            using (var duplicate = c.CreateCommand())
            {
                duplicate.CommandText = "SELECT OrderId,Amount,CreatedByUserId FROM PaymentCommitments WHERE CommitmentKey=$key";
                duplicate.Parameters.AddWithValue("$key", commitmentKey);
                using var r = duplicate.ExecuteReader();
                if (r.Read())
                {
                    if (r.GetInt64(0) != orderId || ReadMoney(r.GetString(1)) != amount ||
                        r.GetInt64(2) != actor.Id)
                        throw new InvalidOperationException("Ключ фиксации уже использован для другой суммы.");
                    r.Close();
                    using var commitDuplicate = c.CreateCommand();
                    commitDuplicate.CommandText = "COMMIT";
                    commitDuplicate.ExecuteNonQuery();
                    return GetCommitmentSummary(actor, orderId);
                }
            }

            var order = ReadSummary(c, null, orderId) ?? throw new InvalidOperationException("Заказ не найден.");
            using (var state = c.CreateCommand())
            {
                state.CommandText = "SELECT IsCancelled,HandoverStatus FROM Orders WHERE Id=$id";
                state.Parameters.AddWithValue("$id", orderId);
                using var r = state.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("Заказ не найден.");
                if (r.GetInt64(0) != 0) throw new InvalidOperationException("Нельзя фиксировать сумму для отменённого заказа.");
                if (string.Equals(r.GetString(1), "Issued", StringComparison.Ordinal))
                    throw new InvalidOperationException("Нельзя фиксировать обещанную сумму для уже выданного заказа.");
            }
            if (order.PaymentStatus == "Refunded" || order.Remaining <= 0m)
                throw new InvalidOperationException("Заказ уже закрыт для оплаты.");

            decimal committed;
            using (var total = c.CreateCommand())
            {
                total.CommandText = "SELECT COALESCE(SUM(CAST(Amount AS NUMERIC)),0) FROM PaymentCommitments WHERE OrderId=$order";
                total.Parameters.AddWithValue("$order", orderId);
                committed = Convert.ToDecimal(total.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            var outstanding = Math.Max(0m, committed - order.Paid);
            var available = Math.Max(0m, order.Remaining - outstanding);
            if (amount > available)
                throw new InvalidOperationException($"Сумма превышает ещё не зафиксированный остаток ({available:0.00} ₽).");

            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO PaymentCommitments(OrderId,Amount,CreatedAt,CreatedByUserId,CommitmentKey)
VALUES($order,$amount,$created,$user,$key)";
                insert.Parameters.AddWithValue("$order", orderId);
                insert.Parameters.AddWithValue("$amount", Money(amount));
                insert.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                insert.Parameters.AddWithValue("$user", actor.Id);
                insert.Parameters.AddWithValue("$key", commitmentKey);
                insert.ExecuteNonQuery();
            }
            using (var commit = c.CreateCommand())
            {
                commit.CommandText = "COMMIT";
                commit.ExecuteNonQuery();
            }
            return GetCommitmentSummary(actor, orderId);
        }
        catch
        {
            using var rollback = c.CreateCommand();
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
            throw;
        }
    }

    public static PaymentResult RegisterPayment(AppUser actor, long orderId, string method, decimal amount, string paymentKey)
    {
        var batch = RegisterMixedPayment(actor, orderId,
            new[] { new PaymentPart(method, amount) }, paymentKey);
        return batch.Payments.Count == 1
            ? batch.Payments[0]
            : new PaymentResult(0, batch.Paid, batch.Remaining, batch.PaymentStatus, batch.WasAlreadyRegistered);
    }

    public static PaymentBatchResult RegisterMixedPayment(AppUser actor, long orderId,
        IReadOnlyList<PaymentPart> parts, string batchKey, bool isFinalSettlement = false)
    {
        RequireCashier(actor);
        if (parts is null || parts.Count == 0)
            throw new ArgumentException("Укажите хотя бы один способ оплаты.");
        if (parts.Count != parts.Select(x => x.Method).Distinct(StringComparer.Ordinal).Count())
            throw new ArgumentException("Каждый способ оплаты может быть указан только один раз.");

        var normalized = parts.Select(x =>
        {
            if (!Methods.Contains(x.Method)) throw new ArgumentException("Доступны только наличные и банковская карта. Приём переводов отключён.");
            var amount = decimal.Round(x.Amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0m) throw new ArgumentOutOfRangeException(nameof(x.Amount), "Сумма способа оплаты должна быть больше нуля.");
            if (x.Method == "Cash")
            {
                var received = decimal.Round(x.CashReceivedAmount > 0m ? x.CashReceivedAmount : amount, 2, MidpointRounding.AwayFromZero);
                var applied = decimal.Round(x.CashAppliedAmount > 0m ? x.CashAppliedAmount : amount, 2, MidpointRounding.AwayFromZero);
                var change = decimal.Round(x.ChangeAmount, 2, MidpointRounding.AwayFromZero);
                if (received < applied) throw new InvalidOperationException("Принятая наличная сумма меньше суммы оплаты заказа.");
                if (received - applied != change) throw new InvalidOperationException("Сумма сдачи не соответствует наличной оплате.");
                return new PaymentPart(x.Method, applied, received, applied, change);
            }
            return new PaymentPart(x.Method, amount, 0m, 0m, 0m);
        }).ToList();

        batchKey = batchKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(batchKey) || batchKey.Length > 60)
            throw new ArgumentException("Некорректный ключ смешанной оплаты.");

        decimal batchTotal = normalized.Sum(x => x.Amount);
        batchTotal = decimal.Round(batchTotal, 2, MidpointRounding.AwayFromZero);

        if (!actor.IsTestMode && !HasExistingPaymentKey(batchKey))
            FiscalOperationCoordinator.EnsureReadyForFinancialOperation();
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using (var begin = c.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }

        try
        {
            if (normalized.Count == 1)
            {
                using var exact = c.CreateCommand();
                exact.CommandText="SELECT Id,OrderId,Method,Amount,CreatedByUserId,CashReceivedAmount,CashAppliedAmount,ChangeAmount FROM Payments WHERE PaymentKey=$key";
                exact.Parameters.AddWithValue("$key",batchKey);
                using var er=exact.ExecuteReader();
                if(er.Read())
                {
                    if(er.GetInt64(1)!=orderId || er.GetString(2)!=normalized[0].Method ||
                        ReadMoney(er.GetString(3))!=normalized[0].Amount || er.IsDBNull(4) || er.GetInt64(4)!=actor.Id ||
                        ReadMoney(er.GetString(5))!=normalized[0].CashReceivedAmount ||
                        ReadMoney(er.GetString(6))!=normalized[0].CashAppliedAmount ||
                        ReadMoney(er.GetString(7))!=normalized[0].ChangeAmount)
                        throw new InvalidOperationException("Ключ оплаты уже использован для другого платежа.");
                    var existingId=er.GetInt64(0); er.Close();
                    var exactSummary=ReadSummary(c,null,orderId) ?? throw new InvalidOperationException("Заказ не найден.");
                    using (var commit=c.CreateCommand()){commit.CommandText="COMMIT";commit.ExecuteNonQuery();}
                    var replay=new PaymentResult(existingId,exactSummary.Paid,exactSummary.Remaining,exactSummary.PaymentStatus,true);
                    return new PaymentBatchResult(new[]{replay},exactSummary.Paid,exactSummary.Remaining,exactSummary.PaymentStatus,true);
                }
            }

            var prefix = batchKey + ":";
            var existingRows = new List<(long Id, long OrderId, string Method, decimal Amount, long UserId)>();
            using (var existing = c.CreateCommand())
            {
                existing.CommandText = @"SELECT Id,OrderId,Method,Amount,CreatedByUserId,CashReceivedAmount,CashAppliedAmount,ChangeAmount
 FROM Payments WHERE PaymentKey LIKE $prefix || '%'";
                existing.Parameters.AddWithValue("$prefix", prefix);
                using var r = existing.ExecuteReader();
                while (r.Read()) existingRows.Add((r.GetInt64(0), r.GetInt64(1), r.GetString(2),
                    ReadMoney(r.GetString(3)), r.IsDBNull(4) ? 0 : r.GetInt64(4)));
            }

            if (existingRows.Count > 0)
            {
                if (existingRows.Count != normalized.Count)
                    throw new InvalidOperationException("Ключ оплаты уже использован для другого набора способов.");

                var results = new List<PaymentResult>();
                foreach (var part in normalized)
                {
                    var key = prefix + normalized.Count + ":" + normalized.IndexOf(part);
                    using var rowQuery = c.CreateCommand();
                    rowQuery.CommandText = "SELECT Id,OrderId,Method,Amount,CreatedByUserId,CashReceivedAmount,CashAppliedAmount,ChangeAmount FROM Payments WHERE PaymentKey=$key";
                    rowQuery.Parameters.AddWithValue("$key", key);
                    using var rr = rowQuery.ExecuteReader();
                    if (!rr.Read()) throw new InvalidOperationException("Смешанная операция сохранена неполностью.");
                    if (rr.GetInt64(1) != orderId || rr.GetString(2) != part.Method ||
                        ReadMoney(rr.GetString(3)) != part.Amount || rr.IsDBNull(4) || rr.GetInt64(4) != actor.Id ||
                        ReadMoney(rr.GetString(5)) != part.CashReceivedAmount ||
                        ReadMoney(rr.GetString(6)) != part.CashAppliedAmount ||
                        ReadMoney(rr.GetString(7)) != part.ChangeAmount)
                        throw new InvalidOperationException("Ключ оплаты уже использован для другого платежа.");
                    results.Add(new PaymentResult(rr.GetInt64(0), 0m, 0m, string.Empty, true));
                }

                var existingSummary = ReadSummary(c, null, orderId) ?? throw new InvalidOperationException("Заказ не найден.");
                var replay = results.Select(x => x with
                {
                    Paid = existingSummary.Paid,
                    Remaining = existingSummary.Remaining,
                    PaymentStatus = existingSummary.PaymentStatus
                }).ToList();

                using (var commit = c.CreateCommand()) { commit.CommandText = "COMMIT"; commit.ExecuteNonQuery(); }
                return new PaymentBatchResult(replay, existingSummary.Paid, existingSummary.Remaining,
                    existingSummary.PaymentStatus, true);
            }

            var current = ReadSummary(c, null, orderId);
            if (current is null) throw new InvalidOperationException("Заказ не найден.");
            using (var cancelled = c.CreateCommand())
            {
                cancelled.CommandText="SELECT IsCancelled FROM Orders WHERE Id=$id";
                cancelled.Parameters.AddWithValue("$id",orderId);
                var cancelledValue=cancelled.ExecuteScalar();
                if(cancelledValue is not null && Convert.ToInt64(cancelledValue,CultureInfo.InvariantCulture)!=0)
                    throw new InvalidOperationException("Отменённый заказ оплатить нельзя.");
            }
            if (current.PaymentStatus == "Refunded") throw new InvalidOperationException("Заказ полностью возвращён. Для нового расчёта создайте отдельный заказ.");
            using (var issued = c.CreateCommand())
            {
                issued.CommandText = "SELECT HandoverStatus FROM Orders WHERE Id=$id";
                issued.Parameters.AddWithValue("$id", orderId);
                if (string.Equals(Convert.ToString(issued.ExecuteScalar(), CultureInfo.InvariantCulture), "Issued", StringComparison.Ordinal))
                    throw new InvalidOperationException("Выданный заказ нельзя доплачивать. Возвраты оформляются отдельно.");
            }
            if (current.Remaining <= 0m) throw new InvalidOperationException("Заказ уже оплачен полностью.");
            if (batchTotal > current.Remaining)
                throw new InvalidOperationException($"Сумма оплаты превышает остаток к оплате ({current.Remaining:0.00} ₽).");
            if (isFinalSettlement && batchTotal != current.Remaining)
                throw new InvalidOperationException($"Для окончательного расчёта при выдаче необходимо внести весь остаток: {current.Remaining:0.00} ₽.");

            var shiftId = StaffShiftRepository.GetFinancialShiftId(c, null);
            var now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            var paymentResults = new List<PaymentResult>();
            var finalPaymentIds = new List<long>();
            foreach (var part in normalized)
            {
                var key = prefix + normalized.Count + ":" + normalized.IndexOf(part);
                using var insert = c.CreateCommand();
                insert.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount,ShiftId)
 VALUES($order,$method,$amount,$created,0,$key,$user,$cashReceived,$cashApplied,$change,$shift); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$order", orderId);
                insert.Parameters.AddWithValue("$method", part.Method);
                insert.Parameters.AddWithValue("$amount", Money(part.Amount));
                insert.Parameters.AddWithValue("$created", now);
                insert.Parameters.AddWithValue("$key", key);
                insert.Parameters.AddWithValue("$user", actor.Id);
                insert.Parameters.AddWithValue("$cashReceived", Money(part.CashReceivedAmount));
                insert.Parameters.AddWithValue("$cashApplied", Money(part.CashAppliedAmount));
                insert.Parameters.AddWithValue("$change", Money(part.ChangeAmount));
                insert.Parameters.AddWithValue("$shift", shiftId);
                var paymentId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
                finalPaymentIds.Add(paymentId);
                paymentResults.Add(new PaymentResult(paymentId, 0m, 0m, string.Empty, false));
            }

            var paid = decimal.Round(current.Paid + batchTotal, 2, MidpointRounding.AwayFromZero);
            var remaining = decimal.Round(Math.Max(0m, current.Total - paid), 2, MidpointRounding.AwayFromZero);
            var status = remaining == 0m ? "Paid" : "PartiallyPaid";
            using (var update = c.CreateCommand())
            {
                update.CommandText = @"UPDATE Orders SET PaymentStatus=$status
 WHERE Id=$id AND IsCancelled=0 AND PaymentStatus<>'Paid'";
                update.Parameters.AddWithValue("$status", status);
                update.Parameters.AddWithValue("$id", orderId);
                if (update.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Статус заказа изменился. Повторите операцию после обновления.");
            }

            var finalResults = paymentResults.Select(x => x with
            {
                Paid = paid,
                Remaining = remaining,
                PaymentStatus = status
            }).ToList();

            long? fiscalOperationId = actor.IsTestMode
                ? null
                : isFinalSettlement
                    ? FiscalRepository.CreateBalanceOperation(c, null, actor, orderId, shiftId, finalPaymentIds, batchKey)
                    : FiscalRepository.CreatePaymentOperation(c, null, actor, orderId, shiftId, batchKey, normalized,
                        finalPaymentIds, batchTotal);

            using (var commit = c.CreateCommand()) { commit.CommandText = "COMMIT"; commit.ExecuteNonQuery(); }
            if (fiscalOperationId is long operationId)
                FiscalOperationCoordinator.ProcessCreatedOperation(operationId);
            return new PaymentBatchResult(finalResults, paid, remaining, status, false);
        }
        catch
        {
            using var rollback = c.CreateCommand(); rollback.CommandText = "ROLLBACK"; rollback.ExecuteNonQuery();
            throw;
        }
    }

    /* legacy-single-payment-method-start */
    public static PaymentResult RegisterPaymentLegacy(AppUser actor, long orderId, string method, decimal amount, string paymentKey)
    {
        RequireCashier(actor);
        if (!Methods.Contains(method)) throw new ArgumentException("Выберите наличные или банковскую карту.");
        amount = decimal.Round(amount,2,MidpointRounding.AwayFromZero);
        if (amount <= 0m) throw new ArgumentOutOfRangeException(nameof(amount),"Сумма платежа должна быть больше нуля.");
        if (string.IsNullOrWhiteSpace(paymentKey) || paymentKey.Length > 80) throw new ArgumentException("Некорректный ключ платежа.");

        if (!actor.IsTestMode && !HasExistingPaymentKey(paymentKey))
            FiscalOperationCoordinator.EnsureReadyForFinancialOperation();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using (var cancelled = c.CreateCommand())
        {
            cancelled.Transaction=tx;
            cancelled.CommandText="SELECT IsCancelled FROM Orders WHERE Id=$id";
            cancelled.Parameters.AddWithValue("$id",orderId);
            var cancelledValue=cancelled.ExecuteScalar();
            if(cancelledValue is not null && Convert.ToInt64(cancelledValue,CultureInfo.InvariantCulture)!=0)
                throw new InvalidOperationException("Отменённый заказ оплатить нельзя.");
        }
        // Повтор запроса с тем же ключом возвращает исходный результат, не создавая второй платёж.
        using (var duplicate = c.CreateCommand())
        {
            duplicate.Transaction=tx;
            duplicate.CommandText="SELECT Id,OrderId,Method,Amount,CreatedByUserId FROM Payments WHERE PaymentKey=$key";
            duplicate.Parameters.AddWithValue("$key",paymentKey);
            using var r=duplicate.ExecuteReader();
            if(r.Read())
            {
                if(r.GetInt64(1)!=orderId || r.GetString(2)!=method || ReadMoney(r.GetString(3))!=amount ||
                    r.IsDBNull(4) || r.GetInt64(4)!=actor.Id)
                    throw new InvalidOperationException("Ключ уже использован для другого платежа.");
                var existingId=r.GetInt64(0); r.Close();
                var summary=ReadSummary(c,tx,orderId) ?? throw new InvalidOperationException("Заказ не найден.");
                tx.Commit();
                return new PaymentResult(existingId,summary.Paid,summary.Remaining,summary.PaymentStatus,true);
            }
        }

        var current=ReadSummary(c,tx,orderId);
        if(current is null) throw new InvalidOperationException("Заказ не найден.");
        if(current.PaymentStatus == "Refunded") throw new InvalidOperationException("Заказ полностью возвращён. Для нового расчёта создайте отдельный заказ.");
        using (var issued = c.CreateCommand())
        {
            issued.Transaction = tx;
            issued.CommandText = "SELECT HandoverStatus FROM Orders WHERE Id=$id";
            issued.Parameters.AddWithValue("$id", orderId);
            if (string.Equals(Convert.ToString(issued.ExecuteScalar(), CultureInfo.InvariantCulture), "Issued", StringComparison.Ordinal))
                throw new InvalidOperationException("Выданный заказ нельзя доплачивать. Возвраты оформляются отдельно.");
        }
        using (var cancelled = c.CreateCommand())
        {
            cancelled.Transaction=tx;
            cancelled.CommandText="SELECT IsCancelled FROM Orders WHERE Id=$id";
            cancelled.Parameters.AddWithValue("$id",orderId);
            var value=cancelled.ExecuteScalar();
            if(value is not null && Convert.ToInt64(value,CultureInfo.InvariantCulture)!=0)
                throw new InvalidOperationException("Отменённый заказ оплатить нельзя.");
        }
        if(current.Remaining<=0m) throw new InvalidOperationException("Заказ уже оплачен полностью.");
        if(amount>current.Remaining) throw new InvalidOperationException($"Сумма превышает остаток к оплате ({current.Remaining:0.00} ₽).");

        var shiftId = StaffShiftRepository.GetFinancialShiftId(c, tx);
        var now=DateTimeOffset.Now.ToString("O",CultureInfo.InvariantCulture);
        long paymentId;
        using(var insert=c.CreateCommand())
        {
            insert.Transaction=tx;
            insert.CommandText=@"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
CashReceivedAmount,CashAppliedAmount,ChangeAmount,ShiftId)
                VALUES($order,$method,$amount,$created,0,$key,$user,$cashReceived,$cashApplied,$change,$shift); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$order",orderId); insert.Parameters.AddWithValue("$method",method);
            insert.Parameters.AddWithValue("$amount",Money(amount)); insert.Parameters.AddWithValue("$created",now);
            insert.Parameters.AddWithValue("$key",paymentKey); insert.Parameters.AddWithValue("$user",actor.Id);
            insert.Parameters.AddWithValue("$cashReceived",Money(method=="Cash"?amount:0m));
            insert.Parameters.AddWithValue("$cashApplied",Money(method=="Cash"?amount:0m));
            insert.Parameters.AddWithValue("$change","0.00");
            insert.Parameters.AddWithValue("$shift",shiftId);
            paymentId=Convert.ToInt64(insert.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        var paid=decimal.Round(current.Paid+amount,2,MidpointRounding.AwayFromZero);
        var remaining=decimal.Round(current.Total-paid,2,MidpointRounding.AwayFromZero);
        var status=remaining==0m?"Paid":"PartiallyPaid";
        using(var update=c.CreateCommand())
        {
            update.Transaction=tx;
            update.CommandText="UPDATE Orders SET PaymentStatus=$status WHERE Id=$id AND PaymentStatus<>'Paid'";
            update.Parameters.AddWithValue("$status",status); update.Parameters.AddWithValue("$id",orderId);
            if(update.ExecuteNonQuery()!=1) throw new InvalidOperationException("Статус заказа изменился. Обновите список и повторите операцию.");
        }
        long? fiscalOperationId = actor.IsTestMode
            ? null
            : FiscalRepository.CreatePaymentOperation(c, tx, actor, orderId, shiftId, paymentKey,
                new[] { new PaymentPart(method, amount,
                    method=="Cash"?amount:0m, method=="Cash"?amount:0m, 0m) },
                new[] { paymentId }, amount);
        tx.Commit();
        if (fiscalOperationId is long operationId)
            FiscalOperationCoordinator.ProcessCreatedOperation(operationId);
        return new PaymentResult(paymentId,paid,remaining,status,false);
    }

    private static OrderPaymentSummary? ReadSummary(SqliteConnection c, SqliteTransaction? tx, long orderId)
    {
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText=@"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),o.PickupType,o.CreatedAt,o.TotalAmount,o.PaymentStatus,
            COALESCE((SELECT SUM(CAST(p.Amount AS NUMERIC)) FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),0)
            - COALESCE((SELECT SUM(CAST(f.Amount AS NUMERIC)) FROM Refunds f WHERE f.OrderId=o.Id),0)
            FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId WHERE o.Id=$id";
        q.Parameters.AddWithValue("$id",orderId);
        using var r=q.ExecuteReader(); if(!r.Read()) return null;
        var total=ReadMoney(r.GetString(5));
        var paid=decimal.Round(Convert.ToDecimal(r.GetValue(7),CultureInfo.InvariantCulture),2,MidpointRounding.AwayFromZero);
        if (total < 0m || paid < 0m || paid > total) throw new InvalidOperationException("В заказе обнаружено несоответствие итоговой суммы и платежей. Проверьте журнал диагностики.");
        return new OrderPaymentSummary(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),total,paid,
            Math.Max(0m,decimal.Round(total-paid,2,MidpointRounding.AwayFromZero)),r.GetString(6));
    }

    private static bool HasExistingPaymentKey(string batchKey)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"SELECT EXISTS(SELECT 1 FROM Payments
WHERE PaymentKey=$key OR substr(PaymentKey,1,length($prefix))=$prefix)";
        command.Parameters.AddWithValue("$key", batchKey);
        command.Parameters.AddWithValue("$prefix", batchKey + ":");
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    private static void RequireOrderViewer(AppUser actor) => RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");

    private static void RequireCashier(AppUser actor) => RoleAccess.Require(actor, "Administrator", "Cashier");
}
