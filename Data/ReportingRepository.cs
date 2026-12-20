using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record ReportTotals(decimal GrossPayments, decimal Refunds, decimal NetRevenue,
    int Orders, int FullyPaidOrders, decimal Discounts, decimal AverageCheck,
    int UniqueGuests, int NewGuests, int ReturningGuests);
public sealed record ReportRow(string Name, decimal Amount, int Count, string Detail = "");
public sealed record HourlyReportRow(int Hour, int Orders, decimal Revenue);
public sealed record PayrollReportRow(string Cook, int Shifts, decimal Fixed, decimal Percentage, decimal Total);
public sealed record ReportSnapshot(DateTime From, DateTime To, ReportTotals Totals,
    IReadOnlyList<ReportRow> Dishes, IReadOnlyList<ReportRow> DishReturns,
    IReadOnlyList<ReportRow> Cashiers, IReadOnlyList<ReportRow> PaymentMethods,
    IReadOnlyList<ReportRow> RefundMethods,
    IReadOnlyList<HourlyReportRow> Hours, IReadOnlyList<PayrollReportRow> Payroll);

/// <summary>Read-only aggregate reports. Financial values are derived from immutable payment/refund ledgers.</summary>
public static class ReportingRepository
{
    private static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static decimal Dec(object? v) => v is null or DBNull ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
    private static void RequireAdmin(AppUser actor) => RoleAccess.Require(actor, "Administrator");

    public static ReportSnapshot Build(AppUser actor, DateTime from, DateTime to)
    {
        RequireAdmin(actor);
        from = from.Date; to = to.Date;
        if (to < from) throw new ArgumentException("Конечная дата не может быть раньше начальной.");
        if ((to - from).TotalDays > 3660) throw new ArgumentException("Период отчёта не может превышать 10 лет.");
        var start = new DateTimeOffset(from, TimeZoneInfo.Local.GetUtcOffset(from)).ToString("O", CultureInfo.InvariantCulture);
        var end = new DateTimeOffset(to.AddDays(1), TimeZoneInfo.Local.GetUtcOffset(to.AddDays(1))).ToString("O", CultureInfo.InvariantCulture);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        var totals = ReadTotals(c, start, end);
        var dishes = ReadRows(c, @"
SELECT oi.DishName, COALESCE(SUM(oi.Quantity),0), COALESCE(SUM(CAST(oi.LineTotal AS NUMERIC)),0), 'Продано'
FROM OrderItems oi JOIN Orders o ON o.Id=oi.OrderId
WHERE o.IsCancelled=0 AND o.PaymentStatus IN ('Paid','PartiallyPaid') AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
GROUP BY oi.DishName ORDER BY 3 DESC,1", start, end);
        var returns = ReadRows(c, @"
SELECT oi.DishName, COALESCE(SUM(ri.Quantity),0),
 COALESCE(SUM(CAST(r.Amount AS NUMERIC) * ((CAST(oi.LineTotal AS NUMERIC) * ri.Quantity / NULLIF(oi.Quantity,0)) / NULLIF((SELECT SUM(CAST(oi2.LineTotal AS NUMERIC) * ri2.Quantity / NULLIF(oi2.Quantity,0)) FROM RefundItems ri2 JOIN OrderItems oi2 ON oi2.Id=ri2.OrderItemId WHERE ri2.RefundId=ri.RefundId),0))),0), 'Возвращено'
FROM RefundItems ri JOIN Refunds r ON r.Id=ri.RefundId JOIN OrderItems oi ON oi.Id=ri.OrderItemId
WHERE datetime(r.CreatedAt)>=datetime($from) AND datetime(r.CreatedAt)<datetime($to)
GROUP BY oi.DishName ORDER BY 3 DESC,1", start, end);
        var cashiers = ReadRows(c, @"
SELECT COALESCE(u.DisplayName,'Неизвестно'), COUNT(p.Id),
 SUM(CASE WHEN p.Method='Cash' THEN CAST(COALESCE(NULLIF(p.CashAppliedAmount,'0'),p.Amount) AS NUMERIC) ELSE CAST(p.Amount AS NUMERIC) END), 'Платежи'
FROM Payments p
LEFT JOIN Users u ON u.Id=p.CreatedByUserId
JOIN Orders o ON o.Id=p.OrderId
WHERE p.IsVoided=0 AND o.IsCancelled=0 AND datetime(p.CreatedAt)>=datetime($from) AND datetime(p.CreatedAt)<datetime($to)
GROUP BY u.DisplayName ORDER BY 3 DESC", start, end);
        var methods = ReadRows(c, @"
SELECT CASE p.Method WHEN 'Cash' THEN 'Наличные' WHEN 'Card' THEN 'Банковская карта' WHEN 'Transfer' THEN 'Перевод' ELSE p.Method END,
 COUNT(p.Id),
 SUM(CASE WHEN p.Method='Cash' THEN CAST(COALESCE(NULLIF(p.CashAppliedAmount,'0'),p.Amount) AS NUMERIC) ELSE CAST(p.Amount AS NUMERIC) END), 'Платежи'
FROM Payments p JOIN Orders o ON o.Id=p.OrderId
WHERE p.IsVoided=0 AND o.IsCancelled=0 AND datetime(p.CreatedAt)>=datetime($from) AND datetime(p.CreatedAt)<datetime($to)
GROUP BY p.Method ORDER BY 3 DESC", start, end);
        var refundMethods = ReadRefundMethods(c, start, end);
        var hours = ReadHours(c, start, end);
        var payroll = ReadPayroll(c, start, end);
        return new ReportSnapshot(from, to, totals, dishes, returns, cashiers, methods, refundMethods, hours, payroll);
    }

    private static ReportTotals ReadTotals(SqliteConnection c, string from, string to)
    {
        using var q = c.CreateCommand();
        q.CommandText = @"
SELECT
 (SELECT COALESCE(SUM(CASE WHEN p.Method='Cash'
      THEN CAST(COALESCE(NULLIF(p.CashAppliedAmount,'0'),p.Amount) AS NUMERIC)
      ELSE CAST(p.Amount AS NUMERIC) END),0)
  FROM Payments p JOIN Orders o ON o.Id=p.OrderId
  WHERE p.IsVoided=0 AND o.IsCancelled=0 AND datetime(p.CreatedAt)>=datetime($from) AND datetime(p.CreatedAt)<datetime($to)),
 (SELECT COALESCE(SUM(CAST(r.Amount AS NUMERIC)),0) FROM Refunds r
  JOIN Orders o ON o.Id=r.OrderId
  WHERE o.IsCancelled=0 AND datetime(r.CreatedAt)>=datetime($from) AND datetime(r.CreatedAt)<datetime($to)),
 (SELECT COUNT(*) FROM Orders WHERE IsCancelled=0 AND PaymentStatus IN ('Paid','PartiallyPaid') AND datetime(CreatedAt)>=datetime($from) AND datetime(CreatedAt)<datetime($to)),
 (SELECT COUNT(*) FROM Orders WHERE IsCancelled=0 AND PaymentStatus='Paid' AND datetime(CreatedAt)>=datetime($from) AND datetime(CreatedAt)<datetime($to)),
 (SELECT COALESCE(SUM(CAST(DiscountAmount AS NUMERIC)),0) FROM Orders WHERE IsCancelled=0 AND PaymentStatus IN ('Paid','PartiallyPaid') AND datetime(CreatedAt)>=datetime($from) AND datetime(CreatedAt)<datetime($to)),
 (SELECT CASE WHEN COUNT(*)=0 THEN 0 ELSE COALESCE(SUM(net),0)/COUNT(*) END
  FROM (
   SELECT o.Id,
    COALESCE((SELECT SUM(CASE WHEN p.Method='Cash' THEN CAST(COALESCE(NULLIF(p.CashAppliedAmount,'0'),p.Amount) AS NUMERIC) ELSE CAST(p.Amount AS NUMERIC) END)
              FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),0)
    -    COALESCE((SELECT SUM(CAST(r.Amount AS NUMERIC)) FROM Refunds r WHERE r.OrderId=o.Id),0) AS net

   FROM Orders o
   WHERE o.IsCancelled=0 AND o.PaymentStatus IN ('Paid','PartiallyPaid')
     AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
  )),
 (SELECT COUNT(DISTINCT GuestId) FROM Orders WHERE IsCancelled=0 AND PaymentStatus IN ('Paid','PartiallyPaid') AND datetime(CreatedAt)>=datetime($from) AND datetime(CreatedAt)<datetime($to)),
 (SELECT COUNT(DISTINCT o.GuestId) FROM Orders o WHERE o.IsCancelled=0 AND o.PaymentStatus IN ('Paid','PartiallyPaid') AND o.GuestId IS NOT NULL AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
   AND NOT EXISTS(SELECT 1 FROM Orders p WHERE p.GuestId=o.GuestId AND datetime(p.CreatedAt)<datetime($from))),
 (SELECT COUNT(DISTINCT o.GuestId) FROM Orders o WHERE o.IsCancelled=0 AND o.PaymentStatus IN ('Paid','PartiallyPaid') AND o.GuestId IS NOT NULL AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
   AND EXISTS(SELECT 1 FROM Orders p WHERE p.GuestId=o.GuestId AND datetime(p.CreatedAt)<datetime($from)))";
        q.Parameters.AddWithValue("$from", from); q.Parameters.AddWithValue("$to", to);
        using var r = q.ExecuteReader(); r.Read();
        var gross=Dec(r.GetValue(0)); var refunds=Dec(r.GetValue(1)); var orders=r.GetInt32(2); var discounts=Dec(r.GetValue(4));
        var average=Dec(r.GetValue(5)); var unique=r.GetInt32(6); var newGuests=r.GetInt32(7); var returning=r.GetInt32(8);
        var net = decimal.Round(Math.Max(0m, gross-refunds), 2, MidpointRounding.AwayFromZero);
        return new ReportTotals(gross, refunds, net, orders, r.GetInt32(3), discounts,
            decimal.Round(average,2,MidpointRounding.AwayFromZero), unique,newGuests,returning);
    }

    private static IReadOnlyList<ReportRow> ReadRows(SqliteConnection c,string sql,string from,string to)
    {
        var rows=new List<ReportRow>(); using var q=c.CreateCommand(); q.CommandText=sql;
        q.Parameters.AddWithValue("$from",from); q.Parameters.AddWithValue("$to",to);
        using var r=q.ExecuteReader(); while(r.Read()) rows.Add(new ReportRow(r.GetString(0),Dec(r.GetValue(2)),r.GetInt32(1),r.GetString(3)));
        return rows;
    }
    private static IReadOnlyList<HourlyReportRow> ReadHours(SqliteConnection c,string from,string to)
    {
        var data=Enumerable.Range(0,24).Select(h=>new HourlyReportRow(h,0,0m)).ToDictionary(x=>x.Hour);
        using var q=c.CreateCommand(); q.CommandText=@"SELECT CAST(strftime('%H',o.CreatedAt) AS INTEGER),COUNT(*),
COALESCE(SUM(
 COALESCE((SELECT SUM(CASE WHEN p.Method='Cash'
  THEN CAST(COALESCE(NULLIF(p.CashAppliedAmount,'0'),p.Amount) AS NUMERIC)
  ELSE CAST(p.Amount AS NUMERIC) END)
  FROM Payments p WHERE p.OrderId=o.Id AND p.IsVoided=0),0)
 -COALESCE((SELECT SUM(CAST(r.Amount AS NUMERIC)) FROM Refunds r WHERE r.OrderId=o.Id AND datetime(r.CreatedAt)>=datetime($from) AND datetime(r.CreatedAt)<datetime($to)),0)),0)
FROM Orders o
WHERE o.IsCancelled=0 AND o.PaymentStatus IN ('Paid','PartiallyPaid')
 AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
GROUP BY 1";
        q.Parameters.AddWithValue("$from",from); q.Parameters.AddWithValue("$to",to); using var r=q.ExecuteReader();
        while(r.Read()){int h=r.GetInt32(0);if(h>=0&&h<24)data[h]=new HourlyReportRow(h,r.GetInt32(1),Dec(r.GetValue(2)));}
        return data.Values.OrderBy(x=>x.Hour).ToList();
    }
    private static IReadOnlyList<ReportRow> ReadRefundMethods(SqliteConnection c,string from,string to)
    {
        var rows=new List<ReportRow>();
        using var q=c.CreateCommand(); q.CommandText=@"
WITH refund_methods AS (
 SELECT CASE rs.Method WHEN 'Cash' THEN 'Возврат наличными' WHEN 'Card' THEN 'Возврат картой' WHEN 'Transfer' THEN 'Возврат переводом' ELSE 'Возврат '||rs.Method END AS Name,
        rs.RefundId AS RefundId, CAST(rs.Amount AS NUMERIC) AS Amount
 FROM RefundSplits rs JOIN Refunds r ON r.Id=rs.RefundId JOIN Orders o ON o.Id=r.OrderId
 WHERE o.IsCancelled=0 AND datetime(r.CreatedAt)>=datetime($from) AND datetime(r.CreatedAt)<datetime($to)
 UNION ALL
 SELECT CASE r.Method WHEN 'Cash' THEN 'Возврат наличными' WHEN 'Card' THEN 'Возврат картой' WHEN 'Transfer' THEN 'Возврат переводом' ELSE 'Возврат '||r.Method END AS Name,
        r.Id AS RefundId, CAST(r.Amount AS NUMERIC) AS Amount
 FROM Refunds r JOIN Orders o ON o.Id=r.OrderId
 WHERE o.IsCancelled=0 AND NOT EXISTS(SELECT 1 FROM RefundSplits rs WHERE rs.RefundId=r.Id)
  AND datetime(r.CreatedAt)>=datetime($from) AND datetime(r.CreatedAt)<datetime($to)
)
SELECT Name,COUNT(DISTINCT RefundId),SUM(Amount),'Возвраты'
FROM refund_methods GROUP BY Name ORDER BY 3 DESC";
        q.Parameters.AddWithValue("$from",from);q.Parameters.AddWithValue("$to",to);
        using var r=q.ExecuteReader();while(r.Read())rows.Add(new ReportRow(r.GetString(0),Dec(r.GetValue(2)),r.GetInt32(1),r.GetString(3)));
        return rows;
    }

    private static IReadOnlyList<PayrollReportRow> ReadPayroll(SqliteConnection c,string from,string to)
    {
        var rows=new List<PayrollReportRow>(); using var q=c.CreateCommand();
        q.CommandText=@"SELECT u.DisplayName,COUNT(DISTINCT p.ShiftId),SUM(CAST(p.FixedAmount AS NUMERIC)),SUM(CAST(p.PercentageAmount AS NUMERIC)),SUM(CAST(p.TotalAmount AS NUMERIC))
FROM ShiftCookPayroll p JOIN Shifts s ON s.Id=p.ShiftId JOIN Users u ON u.Id=p.CookUserId
WHERE s.Status='Closed' AND datetime(s.ClosedAt)>=datetime($from) AND datetime(s.ClosedAt)<datetime($to)
GROUP BY p.CookUserId,u.DisplayName ORDER BY 5 DESC";
        q.Parameters.AddWithValue("$from",from);q.Parameters.AddWithValue("$to",to);using var r=q.ExecuteReader();
        while(r.Read())rows.Add(new PayrollReportRow(r.GetString(0),r.GetInt32(1),Dec(r.GetValue(2)),Dec(r.GetValue(3)),Dec(r.GetValue(4))));
        return rows;
    }
}
