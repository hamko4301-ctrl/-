using Microsoft.Data.Sqlite;
using System.Globalization;

namespace FeniksBagan.Data;

public sealed record OrderNotification(long Id, string Number, string Guest, string PickupDate, string PickupTime,
    string CookingStatus, string HandoverStatus, DateTime CreatedAt, DateTime? DueAt);

public static class NotificationRepository
{
    public static long GetLatestOrderId()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT COALESCE(MAX(Id),0) FROM Orders";
        return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public static IReadOnlyList<OrderNotification> GetOrdersAfter(long id)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT Id,OrderNumber,COALESCE(GuestName,''),COALESCE(NULLIF(PickupDate,''),date(CreatedAt)),PickupTime,CookingStatus,HandoverStatus,CreatedAt
                          FROM Orders WHERE Id>$id ORDER BY Id";
        q.Parameters.AddWithValue("$id", id);
        using var r = q.ExecuteReader(); var result = new List<OrderNotification>();
        while (r.Read()) result.Add(Read(r));
        return result;
    }

    public static IReadOnlyList<OrderNotification> GetActiveTimedOrders()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT Id,OrderNumber,COALESCE(GuestName,''),COALESCE(NULLIF(PickupDate,''),date(CreatedAt)),PickupTime,CookingStatus,HandoverStatus,CreatedAt
                          FROM Orders WHERE HandoverStatus<>'Issued' AND CookingStatus<>'Ready' AND IsCancelled=0 ORDER BY Id";
        using var r = q.ExecuteReader(); var result = new List<OrderNotification>();
        while (r.Read()) result.Add(Read(r));
        return result.Where(x => x.DueAt.HasValue).ToList();
    }

    private static OrderNotification Read(SqliteDataReader r)
    {
        var created = ParseDate(r.GetString(7));
        var pickupDate = r.GetString(3);
        var pickup = r.GetString(4);
        DateTime? due = null;
        if (DateTime.TryParseExact(pickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && TimeSpan.TryParse(pickup, CultureInfo.InvariantCulture, out var time)
            && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1))
            due = date.Date.Add(time);
        return new OrderNotification(r.GetInt64(0), r.GetString(1), r.GetString(2), pickupDate, pickup,
            r.GetString(5), r.GetString(6), created, due);
    }

    private static DateTime ParseDate(string value)
    {
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)) return dto.LocalDateTime;
        if (DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var dt)) return dt;
        return DateTime.Now;
    }
}
