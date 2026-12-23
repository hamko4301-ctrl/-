using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record ShiftOrderDashboardSummary(int OrderCount, decimal ExpectedAmount)
{
    public string ExpectedAmountDisplay => $"{ExpectedAmount:0.00} ₽";
}

public static class ShiftOrderDashboardRepository
{
    public static ShiftOrderDashboardSummary GetCurrentShiftSummary(AppUser actor)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier", "Cook");
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT COUNT(o.Id),
       COALESCE(SUM(CAST(o.TotalAmount AS NUMERIC)), 0)
       - COALESCE((
           SELECT SUM(CAST(r.Amount AS NUMERIC))
           FROM Refunds r
           WHERE r.ShiftId=s.Id
             AND substr(r.CreatedAt,1,10)=substr(s.OpenedAt,1,10)
             AND NOT EXISTS (
                 SELECT 1 FROM Orders refundedOrder
                 WHERE refundedOrder.Id=r.OrderId
                   AND refundedOrder.ShiftId=s.Id
                   AND refundedOrder.IsCancelled=1
             )
       ), 0)
FROM Shifts s
LEFT JOIN Orders o ON o.ShiftId=s.Id
    AND o.IsCancelled=0
    AND substr(o.CreatedAt,1,10)=substr(s.OpenedAt,1,10)
WHERE s.Status='Open'
GROUP BY s.Id
LIMIT 1;";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new ShiftOrderDashboardSummary(0, 0m);
        var count = reader.GetInt32(0);
        var amount = decimal.Round(Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        return new ShiftOrderDashboardSummary(count, amount);
    }
}