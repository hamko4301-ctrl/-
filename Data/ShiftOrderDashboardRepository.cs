using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record ShiftOrderDashboardSummary(int OrderCount, decimal ExpectedAmount)
{
    public string ExpectedAmountDisplay => $"{ExpectedAmount:0.00} ₽";
}

public static class ShiftOrderDashboardRepository
{
    public static ShiftOrderDashboardSummary GetDailySummary(AppUser actor, DateTime selectedDate)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
        var date = selectedDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT COUNT(o.Id),
       COALESCE(SUM(CAST(o.TotalAmount AS NUMERIC)), 0)
       - COALESCE((
           SELECT SUM(CAST(r.Amount AS NUMERIC))
           FROM Refunds r
           INNER JOIN Orders refundedOrder ON refundedOrder.Id=r.OrderId
           WHERE substr(refundedOrder.PickupDate,1,10)=$date
             AND refundedOrder.IsCancelled=0
       ), 0)
FROM Orders o
WHERE o.IsCancelled=0
  AND substr(o.PickupDate,1,10)=$date;";
        command.Parameters.AddWithValue("$date", date);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new ShiftOrderDashboardSummary(0, 0m);
        var count = reader.GetInt32(0);
        var amount = decimal.Round(Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        return new ShiftOrderDashboardSummary(count, amount);
    }
}