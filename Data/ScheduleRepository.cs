using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record ScheduleOrder(long Id, string Number, string Guest, string PickupDate, string PickupTime,
    string PickupType, string CookingStatus, string HandoverStatus, string PaymentStatus, string Comment)
{
    public string PickupDisplay => PickupType == "Delivery" ? "Доставка" : "Самовывоз";
    public string CookingDisplay => CookingStatus == "Ready" ? "Готов" : "Ожидает приготовления";
    public string StatusDisplay => HandoverStatus == "Issued" ? "Выдан" : CookingStatus == "Ready" ? "Готов" : "Ожидает";
}

public static class ScheduleRepository
{
    public static IReadOnlyList<ScheduleOrder> GetOrders(AppUser actor, DateTime date)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
        var result = new List<ScheduleOrder>();
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT o.Id,o.OrderNumber,COALESCE(o.GuestName,g.FullName,''),
 COALESCE(NULLIF(o.PickupDate,''),date(o.CreatedAt)),o.PickupTime,o.PickupType,
 o.CookingStatus,o.HandoverStatus,CASE WHEN $cook=1 THEN '—' ELSE o.PaymentStatus END,COALESCE(o.Comment,'')
 FROM Orders o LEFT JOIN Guests g ON g.Id=o.GuestId
 WHERE o.HandoverStatus<>'Issued' AND o.IsCancelled=0 AND COALESCE(NULLIF(o.PickupDate,''),date(o.CreatedAt))=date($day)
 ORDER BY o.PickupTime,o.Id";
        q.Parameters.AddWithValue("$day", date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$cook", actor.Role == "Cook" ? 1 : 0);
        using var r = q.ExecuteReader();
        while (r.Read()) result.Add(new ScheduleOrder(r.GetInt64(0), r.GetString(1), r.GetString(2),
            r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9)));
        return result;
    }
}
