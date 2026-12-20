using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record OrderLineDetail(string Name, string Weight, string? PhotoPath, int Quantity,
    decimal BasePrice, decimal ModifiersTotal, decimal LineTotal, string ModifierText)
{
    public string LineTotalDisplay { get; init; } = string.Empty;
}
public sealed record OrderDetails(long Id, string Number, string Guest, string Phone, string PickupType,
    string PickupDate, string PickupTime, string CreatedAt, string? IssuedAt, string CookingStatus, string HandoverStatus,
    string PaymentStatus, string Comment, bool IsCancelled, string? CancelledAt,
    string? CancellationReason, decimal Subtotal, decimal Discount, decimal DeliveryFee,
    decimal Total, string? DeliveryAddress, IReadOnlyList<OrderLineDetail> Items)
{
    public string? DeliveryArea { get; init; }
    public string? DeliveryVillageName { get; init; }
    public string DeliveryAddressDisplay
    {
        get
        {
            if (PickupType != "Delivery") return "Самовывоз";
            var territory = DeliveryArea == "Village"
                ? (string.IsNullOrWhiteSpace(DeliveryVillageName) ? "Деревня" : DeliveryVillageName)
                : "Баган";
            return territory + " " + (string.IsNullOrWhiteSpace(DeliveryAddress) ? "адрес не указан" : DeliveryAddress);
        }
    }
    public string PickupDisplay => PickupType == "Delivery" ? "Доставка" : "Самовывоз";
    public string CookingDisplay => CookingStatus == "Ready" ? "Готов" : "Готовится";
    public string HandoverDisplay => HandoverStatus == "Issued" ? "Выдан" : "Не выдан";
}

public static class OrderManagementRepository
{
    private static decimal Money(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    public static OrderDetails? Get(AppUser actor, long orderId, bool includeGuestPhone = false)
    {
        RequireStaff(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),CASE WHEN $cook=1 AND $contact=0 THEN '' ELSE COALESCE(o.GuestPhone,g.Phone,'') END,
 o.PickupType,COALESCE(o.PickupDate,date(o.CreatedAt)),o.PickupTime,o.CreatedAt,o.IssuedAt,o.CookingStatus,o.HandoverStatus,CASE WHEN $cook=1 THEN '—' ELSE o.PaymentStatus END,COALESCE(o.Comment,''),o.IsCancelled,o.CancelledAt,COALESCE(o.CancellationReason,''),
 CASE WHEN $cook=1 THEN '0' ELSE o.SubtotalAmount END,CASE WHEN $cook=1 THEN '0' ELSE o.DiscountAmount END,CASE WHEN $cook=1 THEN '0' ELSE o.DeliveryFee END,CASE WHEN $cook=1 THEN '0' ELSE o.TotalAmount END,o.DeliveryAddress,o.DeliveryArea,o.DeliveryVillageName
 FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId WHERE o.Id=$id";
        q.Parameters.AddWithValue("$id", orderId);
        q.Parameters.AddWithValue("$cook", actor.Role == "Cook" ? 1 : 0);
        q.Parameters.AddWithValue("$contact", includeGuestPhone ? 1 : 0);
        using var r = q.ExecuteReader();
        if (!r.Read()) return null;
        var details = new OrderDetails(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),
            r.GetString(5),r.GetString(6),r.GetString(7),r.IsDBNull(8)?null:r.GetString(8),r.GetString(9),r.GetString(10),r.GetString(11),r.GetString(12),
            r.GetInt64(13)!=0,r.IsDBNull(14)?null:r.GetString(14),r.IsDBNull(15)?null:r.GetString(15),
            Money(r.GetString(16)),Money(r.GetString(17)),Money(r.GetString(18)),Money(r.GetString(19)),r.IsDBNull(20)?null:r.GetString(20),
            Array.Empty<OrderLineDetail>())
        { DeliveryArea = r.IsDBNull(21) ? null : r.GetString(21), DeliveryVillageName = r.IsDBNull(22) ? null : r.GetString(22) };
        r.Close();
        var items = new List<OrderLineDetail>();
        using var iq = c.CreateCommand();
        iq.CommandText = actor.Role == "Cook"
            ? "SELECT Id,DishName,Weight,PhotoPath,Quantity,'0','0','0' FROM OrderItems WHERE OrderId=$id ORDER BY Id"
            : "SELECT Id,DishName,Weight,PhotoPath,Quantity,BasePrice,ModifiersTotal,LineTotal FROM OrderItems WHERE OrderId=$id ORDER BY Id";
        iq.Parameters.AddWithValue("$id",orderId);
        using var ir = iq.ExecuteReader();
        var raw = new List<(long Id,string Name,string Weight,string? Photo,int Qty,string Base,string Mods,string Total)>();
        while(ir.Read()) raw.Add((ir.GetInt64(0),ir.GetString(1),ir.GetString(2),ir.IsDBNull(3)?null:ir.GetString(3),ir.GetInt32(4),ir.GetString(5),ir.GetString(6),ir.GetString(7)));
        ir.Close();
        foreach(var x in raw)
        {
            var mods = new List<string>();
            using var mq = c.CreateCommand();
            mq.CommandText = actor.Role == "Cook"
                ? "SELECT ModifierName FROM OrderItemModifiers WHERE OrderItemId=$id ORDER BY Id"
                : "SELECT ModifierName,Price FROM OrderItemModifiers WHERE OrderItemId=$id ORDER BY Id";
            mq.Parameters.AddWithValue("$id",x.Id);
            using var mr=mq.ExecuteReader();
            while(mr.Read()) mods.Add(actor.Role == "Cook" ? mr.GetString(0) : $"{mr.GetString(0)} (+{Money(mr.GetString(1)):0.00} ₽)");
            items.Add(new OrderLineDetail(x.Name,x.Weight,x.Photo,x.Qty,Money(x.Base),Money(x.Mods),Money(x.Total),string.Join(", ",mods))
            { LineTotalDisplay = actor.Role == "Cook" ? string.Empty : $"{Money(x.Total):0.00} ₽" });
        }
        return details with { Items = items };
    }

    public static void CancelOrder(AppUser actor, long orderId, string reason)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier");
        reason = (reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ArgumentException("Укажите причину отмены заказа.");
        if (reason.Length > 300) throw new ArgumentException("Причина отмены не должна превышать 300 символов.");

        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using var tx = c.BeginTransaction();

        using (var state = c.CreateCommand())
        {
            state.Transaction = tx;
            state.CommandText = @"SELECT IsCancelled,HandoverStatus,PaymentStatus,TotalAmount,
 COALESCE((SELECT SUM(CAST(Amount AS NUMERIC)) FROM Payments WHERE OrderId=$id AND IsVoided=0),0),
 COALESCE((SELECT SUM(CAST(Amount AS NUMERIC)) FROM Refunds WHERE OrderId=$id),0)
 FROM Orders WHERE Id=$id";
            state.Parameters.AddWithValue("$id", orderId);
            using var r = state.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Заказ не найден.");
            if (r.GetInt64(0) != 0) throw new InvalidOperationException("Заказ уже отменён.");
            if (r.GetString(1) == "Issued") throw new InvalidOperationException("Выданный заказ отменить нельзя.");

            var paid = decimal.Round(Convert.ToDecimal(r.GetValue(4), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
            var refunded = decimal.Round(Convert.ToDecimal(r.GetValue(5), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
            if (paid - refunded > 0m)
                throw new InvalidOperationException("По этому заказу есть не возвращённая оплата. Сначала оформите возврат в карточке заказа.");
            if (r.GetString(2) == "Refunded" && paid > 0m && refunded < paid)
                throw new InvalidOperationException("Возврат по заказу оформлен не полностью.");
        }

        using (var update = c.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = @"UPDATE Orders
 SET IsCancelled=1,CancelledAt=$now,CancelledByUserId=$user,CancellationReason=$reason,
     CookingStatus='InProgress'
 WHERE Id=$id AND IsCancelled=0 AND HandoverStatus<>'Issued'";
            update.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$user", actor.Id);
            update.Parameters.AddWithValue("$reason", reason);
            update.Parameters.AddWithValue("$id", orderId);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Заказ уже отменён, выдан или изменён другим сотрудником.");
        }

        tx.Commit();
    }

    public static void MarkReady(AppUser actor,long orderId)
    {
        RoleAccess.Require(actor, "Administrator", "Cook");
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var tx=c.BeginTransaction();
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText="UPDATE Orders SET CookingStatus='Ready' WHERE Id=$id AND HandoverStatus<>'Issued' AND IsCancelled=0";
q.Parameters.AddWithValue("$id",orderId);
        if(q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Заказ не найден или уже выдан."); tx.Commit();
    }

    public static void MarkIssued(AppUser actor,long orderId)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier");

        // В рабочем режиме выдача разрешена только после подтверждения финального фискального расчёта.
        if (!actor.IsTestMode)
        {
            var fiscalOperationId = FiscalRepository.CreateBalanceOperation(actor, orderId);
            FiscalOperationCoordinator.ProcessCreatedOperation(fiscalOperationId);
            var fiscalStatus = FiscalRepository.GetOperationStatus(fiscalOperationId);
            if (!string.Equals(fiscalStatus, "Confirmed", StringComparison.Ordinal))
                throw new InvalidOperationException("Выдача запрещена: окончательный фискальный чек не подтверждён. " +
                    FiscalRepository.GetUserStatusText("fiscal:balance:" + orderId.ToString(CultureInfo.InvariantCulture)));
        }

        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var tx=c.BeginTransaction();
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText=@"UPDATE Orders SET HandoverStatus='Issued',IssuedAt=$now
 WHERE Id=$id AND HandoverStatus<>'Issued' AND IsCancelled=0
 AND PaymentStatus='Paid'
 AND ROUND(CAST(TotalAmount AS NUMERIC),2) <= ROUND(
   COALESCE((SELECT SUM(CAST(Amount AS NUMERIC)) FROM Payments WHERE OrderId=$id AND IsVoided=0),0)
   - COALESCE((SELECT SUM(CAST(Amount AS NUMERIC)) FROM Refunds WHERE OrderId=$id),0),2)";
        q.Parameters.AddWithValue("$id",orderId); q.Parameters.AddWithValue("$now",DateTimeOffset.Now.ToString("O",CultureInfo.InvariantCulture));
        if(q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Выдача запрещена: заказ должен быть полностью оплачен, фискально закрыт и ещё не выдан.");
        tx.Commit();
    }

    public static void RestoreFromArchive(AppUser actor,long orderId)
    {
        RoleAccess.Require(actor, "Administrator");
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var tx=c.BeginTransaction();
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText="UPDATE Orders SET HandoverStatus='NotIssued',CookingStatus='InProgress',IssuedAt=NULL WHERE Id=$id AND HandoverStatus='Issued' AND IsCancelled=0";
        q.Parameters.AddWithValue("$id",orderId);
        if(q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Архивный заказ не найден."); tx.Commit();
    }

    private static void RequireStaff(AppUser actor) => RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
}
