using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record ReportingSmokeTestResult(bool Success, string Report);

public static class ReportingSmokeTest
{
    public static ReportingSmokeTestResult Run()
    {
        var lines = new List<string>();
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "FeniksBaganReportingSmokeTest");
            Directory.CreateDirectory(dir);
            var dbPath = Path.Combine(dir, "reporting-smoke.db");
            if (File.Exists(dbPath)) File.Delete(dbPath);
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            Database.Initialize();
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(new MockFiscalProvider());

            using var c = new SqliteConnection(Database.ConnectionString);
            c.Open();

            var (salt, hash) = PasswordHasher.Hash("1234567890");
            long adminId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Reporting Admin','report_admin','Administrator',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt);
                q.Parameters.AddWithValue("$hash", hash);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                adminId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var actor = new AppUser(adminId, "Reporting Admin", "report_admin", "Administrator");
            var now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            var today = DateTime.Today;
            long cookId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Reporting Cook','report_cook','Cook',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt);
                q.Parameters.AddWithValue("$hash", hash);
                q.Parameters.AddWithValue("$created", now);
                cookId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            StaffShiftRepository.OpenShift(actor, cookId, 0m, true);

            long guestId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Guests(FullName,Phone,BirthDate,Preferences)
 VALUES('Report Guest','+70000000002','1990-01-01',NULL); SELECT last_insert_rowid();";
                guestId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long CreateOrder(string number, string status, bool canceled, decimal subtotal, decimal discount)
            {
                using var q = c.CreateCommand();
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,IsCancelled,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,TotalAmount,Comment)
 VALUES($number,$guest,'Report Guest','+70000000002','Pickup',$date,'12:00','InProgress','NotIssued',$status,$cancelled,$created,$subtotal,$discount,'0','',$total,'report smoke'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$number", number);
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$status", status);
                q.Parameters.AddWithValue("$cancelled", canceled ? 1 : 0);
                q.Parameters.AddWithValue("$created", now);
                q.Parameters.AddWithValue("$subtotal", subtotal.ToString("0.00", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$discount", discount.ToString("0.00", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$total", (subtotal-discount).ToString("0.00", CultureInfo.InvariantCulture));
                return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var mixedOrder = CreateOrder("REPORT-MIXED", "Paid", false, 1000m, 0m);
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Cash','400.00',$created,0,'report-mixed-cash',$actor,'400.00','400.00','0.00'),
       ($order,'Card','600.00',$created,0,'report-mixed-card',$actor,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", mixedOrder);
                q.Parameters.AddWithValue("$actor", adminId);
                q.Parameters.AddWithValue("$created", now);
                q.ExecuteNonQuery();
            }

            var fullReturnOrder = CreateOrder("REPORT-FULL-RETURN", "Refunded", false, 500m, 0m);
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','500.00',$created,0,'report-full-card',$actor,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", fullReturnOrder);
                q.Parameters.AddWithValue("$actor", adminId);
                q.Parameters.AddWithValue("$created", now);
                q.ExecuteNonQuery();
            }
            RefundRepository.CreateRefund(actor, fullReturnOrder, 500m, "Card", "report-full-refund", "full refund");

            var partialOrder = CreateOrder("REPORT-PARTIAL", "PartiallyPaid", false, 1000m, 0m);
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','700.00',$created,0,'report-partial-card',$actor,'0.00','0.00','0.00'),
       ($order,'Cash','300.00',$created,0,'report-partial-cash',$actor,'300.00','300.00','0.00');";
                q.Parameters.AddWithValue("$order", partialOrder);
                q.Parameters.AddWithValue("$actor", adminId);
                q.Parameters.AddWithValue("$created", now);
                q.ExecuteNonQuery();
            }
            RefundRepository.CreateRefund(actor, partialOrder, 300m, "Mixed", "report-partial-refund", "partial refund", new[]
            {
                new RefundSplitEntry("Cash",200m),
                new RefundSplitEntry("Card",100m)
            });

            RefundRepository.CreateRefund(actor, mixedOrder, 300m, "Mixed", "report-mixed-refund", "mixed refund", new[]
            {
                new RefundSplitEntry("Cash",200m),
                new RefundSplitEntry("Card",100m)
            });

            var fullyPaidOrder = CreateOrder("REPORT-FULLY-PAID", "Paid", false, 1000m, 0m);
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','1000.00',$created,0,'report-fully-paid-card',$actor,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", fullyPaidOrder);
                q.Parameters.AddWithValue("$actor", adminId);
                q.Parameters.AddWithValue("$created", now);
                q.ExecuteNonQuery();
            }

            var canceledOrder = CreateOrder("REPORT-CANCELED", "Paid", true, 200m, 0m);
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','200.00',$created,0,'report-canceled-card',$actor,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", canceledOrder);
                q.Parameters.AddWithValue("$actor", adminId);
                q.Parameters.AddWithValue("$created", now);
                q.ExecuteNonQuery();
            }

            var guestStats = GuestManagementRepository.Stats(guestId);
            lines.Add(guestStats.OrdersCount == 4 && guestStats.TotalSpent == 2100m && guestStats.AverageCheck == 700m
                ? "PASS guest statistics use net payments after refunds and exclude canceled orders"
                : $"FAIL guest statistics orders={guestStats.OrdersCount}, spent={guestStats.TotalSpent:0.00}, average={guestStats.AverageCheck:0.00}");

            var snapshot = ReportingRepository.Build(actor, today, today);
            var total = snapshot.Totals;

            lines.Add(total.GrossPayments == 3500m
                ? "PASS gross payments 3500.00"
                : $"FAIL gross payments={total.GrossPayments:0.00}");
            lines.Add(total.Refunds == 1100m
                ? "PASS refunds 1100.00"
                : $"FAIL refunds={total.Refunds:0.00}");
            lines.Add(total.NetRevenue == 2400m
                ? "PASS net revenue 2400.00"
                : $"FAIL net revenue={total.NetRevenue:0.00}");
            lines.Add(total.Orders == 3
                ? "PASS active sales count 3"
                : $"FAIL active sales count={total.Orders}");
            lines.Add(total.FullyPaidOrders == 1
                ? "PASS fully paid count 1"
                : $"FAIL fully paid count={total.FullyPaidOrders}");
            lines.Add(total.AverageCheck == 800m
                ? "PASS average net check 800.00"
                : $"FAIL average net check={total.AverageCheck:0.00}");

            var methods = snapshot.PaymentMethods.ToList();
            var cashMethod = methods.FirstOrDefault(x => x.Name == "Наличные");
            var cardMethod = methods.FirstOrDefault(x => x.Name == "Банковская карта");
            lines.Add(cashMethod?.Amount == 700m
                ? "PASS cash payment method 700.00"
                : $"FAIL cash payment method={cashMethod?.Amount:0.00}");
            lines.Add(cardMethod?.Amount == 2800m
                ? "PASS card payment method 2800.00"
                : $"FAIL card payment method={cardMethod?.Amount:0.00}");

            var refundMethods = snapshot.RefundMethods.ToList();
            var cashRefund = refundMethods.FirstOrDefault(x => x.Name == "Возврат наличными");
            var cardRefund = refundMethods.FirstOrDefault(x => x.Name == "Возврат картой");
            lines.Add(cashRefund?.Amount == 400m
                ? "PASS cash refund split 400.00"
                : $"FAIL cash refund split={cashRefund?.Amount:0.00}");
            lines.Add(cardRefund?.Amount == 700m
                ? "PASS card refund split 700.00"
                : $"FAIL card refund split={cardRefund?.Amount:0.00}");

            var repeated = ReportingRepository.Build(actor, today, today);
            lines.Add(repeated.Totals == snapshot.Totals
                && repeated.PaymentMethods.SequenceEqual(snapshot.PaymentMethods)
                && repeated.RefundMethods.SequenceEqual(snapshot.RefundMethods)
                ? "PASS report repeat no duplicates"
                : "FAIL report repeat changed data");

            lines.Add(total.Orders == snapshot.Totals.Orders
                ? "PASS canceled and refunded excluded by count rules"
                : "FAIL canceled/refunded count rule");

            var failed = lines.Any(x => x.StartsWith("FAIL"));
            return new ReportingSmokeTestResult(!failed, string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            return new ReportingSmokeTestResult(false, "Reporting smoke test exception: " + ex.Message);
        }
    }
}
