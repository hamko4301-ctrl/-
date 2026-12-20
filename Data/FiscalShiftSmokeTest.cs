using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record FiscalShiftSmokeTestResult(bool Success, string Report);

public static class FiscalShiftSmokeTest
{
    public static FiscalShiftSmokeTestResult Run()
    {
        var lines = new List<string>();
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "FeniksBaganFiscalShiftSmokeTest");
            Directory.CreateDirectory(dir);
            var dbPath = Path.Combine(dir, "fiscal-shift-smoke.db");
            if (File.Exists(dbPath)) File.Delete(dbPath);
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            Database.Initialize();

            using var c = new SqliteConnection(Database.ConnectionString); c.Open();
            var (salt, hash) = PasswordHasher.Hash("1234");
            var now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);

            long adminId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
VALUES('Fiscal Admin','fiscal_admin','Administrator',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt); q.Parameters.AddWithValue("$hash", hash); q.Parameters.AddWithValue("$created", now);
                adminId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            long cashierId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
VALUES('Fiscal Cashier','fiscal_cashier','Cashier',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt); q.Parameters.AddWithValue("$hash", hash); q.Parameters.AddWithValue("$created", now);
                cashierId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            long cookId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
VALUES('Fiscal Cook','fiscal_cook','Cook',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt); q.Parameters.AddWithValue("$hash", hash); q.Parameters.AddWithValue("$created", now);
                cookId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long guestId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Guests(FullName,Phone,BirthDate,Preferences)
VALUES('Fiscal Guest','+79990000001','1990-01-01',NULL); SELECT last_insert_rowid();";
                guestId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var admin = new AppUser(adminId, "Fiscal Admin", "fiscal_admin", "Administrator");
            var cashier = new AppUser(cashierId, "Fiscal Cashier", "fiscal_cashier", "Cashier");
            var provider = new MockFiscalProvider { Scenario = MockFiscalScenario.UnknownWithoutDocument };
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(provider);

            StaffShiftRepository.OpenShift(admin, cookId, 500m, false);
            var openId = StaffShiftRepository.GetOpenShiftId();
            Add(lines, "Открытие общей смены с разменом", openId.HasValue);

            var secondRejected = false;
            try { StaffShiftRepository.OpenShift(admin, cookId, 100m, false); }
            catch (InvalidOperationException) { secondRejected = true; }
            Add(lines, "Запрет второй открытой смены", secondRejected);

            long orderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
TotalAmount,Comment) VALUES('FB-FISCAL-1',$guest,'Fiscal Guest','+79990000001','Pickup',$date,'12:00','InProgress','NotIssued','Unpaid',$created,'1000.00','0.00','0.00','','1000.00','Fiscal smoke'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId); q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); q.Parameters.AddWithValue("$created", now);
                orderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var paymentKey = "fiscal-payment-smoke-1";
            var payment = PaymentRepository.RegisterMixedPayment(cashier, orderId, new[]
            {
                new PaymentPart("Cash",400m,400m,400m,0m),
                new PaymentPart("Card",600m,0m,0m,0m)
            }, paymentKey);
            var replay = PaymentRepository.RegisterMixedPayment(cashier, orderId, new[]
            {
                new PaymentPart("Cash",400m,400m,400m,0m),
                new PaymentPart("Card",600m,0m,0m,0m)
            }, paymentKey);

            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT COUNT(*) FROM Payments WHERE OrderId=$order AND ShiftId=$shift";
                q.Parameters.AddWithValue("$order", orderId); q.Parameters.AddWithValue("$shift", openId!.Value);
                Add(lines, "Привязка платежа к смене и сотруднику", replay.WasAlreadyRegistered &&
                    Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 2);
            }
            Add(lines, "Повторное нажатие не создаёт второй платёж", replay.WasAlreadyRegistered && replay.Payments.All(x => x.WasAlreadyRegistered));

            long fiscalId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id FROM FiscalOperations WHERE FiscalOperationKey=$key";
                q.Parameters.AddWithValue("$key", "fiscal:payment:" + paymentKey);
                fiscalId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = "UPDATE FiscalOperations SET Status='Sending' WHERE Id=$id";
                q.Parameters.AddWithValue("$id", fiscalId); q.ExecuteNonQuery();
            }
            FiscalRepository.RecoverAtStartup();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT Status FROM FiscalOperations WHERE Id=$id";
                q.Parameters.AddWithValue("$id", fiscalId);
                Add(lines, "Восстановление незавершённой операции после рестарта", Convert.ToString(q.ExecuteScalar()) == "Unknown");
            }
            FiscalOperationCoordinator.RecoverUnknownOperations();
            var unresolvedCloseBlocked = false;
            try
            {
                var unresolvedPreview = StaffShiftRepository.GetShiftCloseSummary(admin, openId!.Value);
                StaffShiftRepository.CloseShift(admin, unresolvedPreview.ExpectedCash, unresolvedPreview);
            }
            catch (InvalidOperationException) { unresolvedCloseBlocked = true; }
            Add(lines, "Запрет закрытия смены при неизвестном фискальном результате", unresolvedCloseBlocked);

            FiscalRepository.ManuallyConfirm(admin, fiscalId, "Сверка с журналом mock-драйвера",
                "FD-MANUAL-1", "FP-MANUAL-1", "RCPT-1", 1000m, "Cash/Card", openId!.Value.ToString(),
                "Нет повторной отправки; подтверждено вручную", "AtolJournal");
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT Status FROM FiscalOperations WHERE Id=$id";
                q.Parameters.AddWithValue("$id", fiscalId);
                Add(lines, "Отдельное ручное подтверждение", Convert.ToString(q.ExecuteScalar()) == "ManuallyConfirmed");
                q.CommandText = "SELECT COUNT(*) FROM FiscalManualConfirmations WHERE FiscalOperationId=$id";
                Add(lines, "Аудит ручного подтверждения", Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 1);
            }

            provider.Scenario = MockFiscalScenario.Confirmed;
            OrderManagementRepository.MarkIssued(cashier, orderId);
            var balanceStatus = FiscalRepository.GetOperationStatusByKey(
                "fiscal:balance:" + orderId.ToString(CultureInfo.InvariantCulture));
            string handoverStatus;
            using (var handover = c.CreateCommand())
            {
                handover.CommandText = "SELECT HandoverStatus FROM Orders WHERE Id=$id";
                handover.Parameters.AddWithValue("$id", orderId);
                handoverStatus = Convert.ToString(handover.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
            }
            Add(lines, "Ручно подтверждённая предоплата зачтена при выдаче",
                balanceStatus == "Confirmed" && handoverStatus == "Issued");

            var refund = RefundRepository.CreateRefund(cashier, orderId, 300m, "Mixed", "fiscal-refund-smoke-1", "Smoke refund", new[]
            {
                new RefundSplitEntry("Cash",200m), new RefundSplitEntry("Card",100m)
            });
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT COUNT(*) FROM Refunds WHERE OrderId=$order AND ShiftId=$shift";
                q.Parameters.AddWithValue("$order", orderId); q.Parameters.AddWithValue("$shift", openId!.Value);
                Add(lines, "Привязка возврата к общей смене", Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 1);
            }

            var closePreview = StaffShiftRepository.GetShiftCloseSummary(admin, openId!.Value);
            Add(lines, "Расчёт физической наличности", closePreview.OpeningCash == 500m &&
                closePreview.CashReceived == 400m && closePreview.Change == 0m &&
                closePreview.CashRefunds == 200m && closePreview.ExpectedCash == 700m &&
                closePreview.CardPayments == 600m && closePreview.TransferPayments == 0m &&
                closePreview.CardRefunds == 100m && closePreview.TransferRefunds == 0m);

            var mockUnknown = new MockFiscalProvider { NextResult = FiscalProviderResultKind.Unknown }.Send(new FiscalOperationSnapshot(
                "mock:unknown", "Payment", orderId, null, null, openId, cashierId, 100m,
                Array.Empty<FiscalPaymentPartSnapshot>(), Array.Empty<FiscalRefundPartSnapshot>(), "{}", DateTimeOffset.Now));
            Add(lines, "Mock Unknown не подтверждает фискализацию", mockUnknown.Kind == FiscalProviderResultKind.Unknown && mockUnknown.Document == null);

            using (var q = c.CreateCommand())
            {
                q.CommandText = "UPDATE Shifts SET ExpiresAt=$expires WHERE Id=$id";
                q.Parameters.AddWithValue("$expires", DateTimeOffset.Now.AddHours(-1).ToString("O", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$id", openId!.Value); q.ExecuteNonQuery();
            }

            var expiredBlocked = false;
            try
            {
                PaymentRepository.RegisterMixedPayment(cashier, orderId, new[] { new PaymentPart("Card",1m,0m,0m,0m) }, "expired-payment-smoke");
            }
            catch (InvalidOperationException) { expiredBlocked = true; }
            Add(lines, "Запрет платежа после 20 часов", expiredBlocked);

            using (var q = c.CreateCommand())
            {
                q.CommandText = "UPDATE Orders SET HandoverStatus='Issued' WHERE Id=$id";
                q.Parameters.AddWithValue("$id", orderId); q.ExecuteNonQuery();
            }
            var expiredPreview = StaffShiftRepository.GetShiftCloseSummary(admin, openId.Value);
            var closed = StaffShiftRepository.CloseShift(admin, expiredPreview.ExpectedCash, expiredPreview);
            Add(lines, "Закрытие просроченной смены разрешено", closed.Status == "Closed");

            StaffShiftRepository.OpenShift(admin, cookId, 200m, false);

            var failedKey = "rollback-fiscal-smoke";
            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = @"CREATE TRIGGER FiscalSmokeFailPayment BEFORE INSERT ON Payments
WHEN NEW.PaymentKey LIKE 'rollback-fiscal-smoke%' BEGIN SELECT RAISE(ABORT,'forced fiscal smoke rollback'); END;";
                trigger.ExecuteNonQuery();
            }
            var rollbackPassed = false;
            try
            {
                var noShiftOrder = orderId;
                PaymentRepository.RegisterMixedPayment(cashier, noShiftOrder,
                    new[] { new PaymentPart("Card",1m,0m,0m,0m) }, failedKey);
            }
            catch (Exception) { rollbackPassed = true; }
            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = "DROP TRIGGER FiscalSmokeFailPayment";
                trigger.ExecuteNonQuery();
            }

            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT COUNT(*) FROM Payments WHERE PaymentKey LIKE $key";
                failedKey += "%";
                q.Parameters.AddWithValue("$key", failedKey);
                rollbackPassed &= Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
            }
            Add(lines, "Откат SQLite-транзакции и отсутствие частичной записи", rollbackPassed);

            var failed = lines.Any(x => x.StartsWith("FAIL"));
            return new FiscalShiftSmokeTestResult(!failed, string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            return new FiscalShiftSmokeTestResult(false, "Fiscal shift smoke test exception: " + ex.Message);
        }
    }

    private static void Add(List<string> lines, string name, bool passed)
        => lines.Add((passed ? "PASS" : "FAIL") + " — " + name);
}
