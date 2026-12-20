using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record PaymentSmokeTestResult(bool Success, string Message);

public static class PaymentAtomicitySmokeTest
{
    public static PaymentSmokeTestResult Run()
    {
        try
        {
            var dbPath = Environment.GetEnvironmentVariable("FENIKSBAGAN_DB_PATH");
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                var directory = Path.Combine(Path.GetTempPath(), "FeniksBaganPaymentSmokeTest");
                Directory.CreateDirectory(directory);
                dbPath = Path.Combine(directory, "payment-smoke.db");
                Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            }

            dbPath = Path.GetFullPath(dbPath);
            var tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!dbPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Payment smoke test requires a database under the system temporary directory.");

            if (File.Exists(dbPath)) File.Delete(dbPath);
            Database.Initialize();
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(new MockFiscalProvider());

            using var c = new SqliteConnection(Database.ConnectionString);
            c.Open();

            var (salt, hash) = PasswordHasher.Hash("1234");
            long cashierId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES($name,$login,'Cashier',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$name", "Smoke Cashier");
                insert.Parameters.AddWithValue("$login", "smoke_cashier");
                insert.Parameters.AddWithValue("$salt", salt);
                insert.Parameters.AddWithValue("$hash", hash);
                insert.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                cashierId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long adminId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Payment Smoke Admin','payment_smoke_admin','Administrator',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$salt", salt); insert.Parameters.AddWithValue("$hash", hash);
                insert.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                adminId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            long cookId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Payment Smoke Cook','payment_smoke_cook','Cook',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$salt", salt); insert.Parameters.AddWithValue("$hash", hash);
                insert.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                cookId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            StaffShiftRepository.OpenShift(new AppUser(adminId,"Payment Smoke Admin","payment_smoke_admin","Administrator"), cookId, 1000m, false);

            var now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            long guestId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Guests(FullName,Phone,BirthDate,Preferences)
 VALUES($name,$phone,$birth,NULL); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$name", "Smoke Guest");
                insert.Parameters.AddWithValue("$phone", "+70000000000");
                insert.Parameters.AddWithValue("$birth", "1990-01-01");
                guestId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long mixedOrderId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES($number,$guest,$guestName,$guestPhone,'Pickup',$pickupDate,'12:00','InProgress','NotIssued','Unpaid',
 $created,'300.00','0.00','0.00','', '300.00','Smoke mixed payment test'); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$number", "SMOKE-MIXED");
                insert.Parameters.AddWithValue("$guest", guestId);
                insert.Parameters.AddWithValue("$guestName", "Smoke Guest");
                insert.Parameters.AddWithValue("$guestPhone", "+70000000000");
                insert.Parameters.AddWithValue("$pickupDate", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insert.Parameters.AddWithValue("$created", now);
                mixedOrderId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var actor = new AppUser(cashierId, "Smoke Cashier", "smoke_cashier", "Cashier");

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = @"CREATE TRIGGER SmokeFailCardPayment
 BEFORE INSERT ON Payments
 WHEN NEW.Method='Card'
 BEGIN
 SELECT RAISE(ABORT,'forced card insert failure');
 END;";
                trigger.ExecuteNonQuery();
            }

            var failedKey = "smoke-rollback-key";
            bool rollbackPassed;
            try
            {
                PaymentRepository.RegisterMixedPayment(actor, mixedOrderId, new[]
                {
                    new PaymentPart("Cash",200m,200m,200m,0m),
                    new PaymentPart("Card",100m,0m,0m,0m)
                }, failedKey);
                rollbackPassed = false;
            }
            catch (InvalidOperationException)
            {
                rollbackPassed = true;
            }
            catch (SqliteException)
            {
                rollbackPassed = true;
            }

            using (var count = c.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM Payments WHERE OrderId=$id";
                count.Parameters.AddWithValue("$id", mixedOrderId);
                rollbackPassed &= Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
            }

            using (var status = c.CreateCommand())
            {
                status.CommandText = "SELECT PaymentStatus FROM Orders WHERE Id=$id";
                status.Parameters.AddWithValue("$id", mixedOrderId);
                rollbackPassed &= Convert.ToString(status.ExecuteScalar()) == "Unpaid";
            }

            var afterRollback = PaymentRepository.GetOrder(actor, mixedOrderId);
            rollbackPassed &= afterRollback is { Paid: 0m, Remaining: 300m };

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = "DROP TRIGGER SmokeFailCardPayment";
                trigger.ExecuteNonQuery();
            }

            var successKey = "smoke-success-key";
            var success = PaymentRepository.RegisterMixedPayment(actor, mixedOrderId, new[]
            {
                new PaymentPart("Cash",200m,200m,200m,0m),
                new PaymentPart("Card",100m,0m,0m,0m)
            }, successKey);

            var successPassed = success.Remaining == 0m && success.PaymentStatus == "Paid";
            using (var count = c.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM Payments WHERE OrderId=$id";
                count.Parameters.AddWithValue("$id", mixedOrderId);
                successPassed &= Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) == 2;
            }

            var replay = PaymentRepository.RegisterMixedPayment(actor, mixedOrderId, new[]
            {
                new PaymentPart("Cash",200m,200m,200m,0m),
                new PaymentPart("Card",100m,0m,0m,0m)
            }, successKey);
            var replayPassed = replay.WasAlreadyRegistered && replay.Remaining == 0m;

            bool changedKeyRejected;
            try
            {
                PaymentRepository.RegisterMixedPayment(actor, mixedOrderId, new[]
                {
                    new PaymentPart("Cash",250m,250m,250m,0m),
                    new PaymentPart("Card",50m,0m,0m,0m)
                }, successKey);
                changedKeyRejected = false;
            }
            catch (InvalidOperationException)
            {
                changedKeyRejected = true;
            }

            long cashOrderId;
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES($number,$guest,$guestName,$guestPhone,'Pickup',$pickupDate,'13:00','InProgress','NotIssued','Unpaid',
 $created,'150.00','0.00','0.00','','150.00','Smoke change test'); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$number", "SMOKE-CASH-CHANGE");
                insert.Parameters.AddWithValue("$guest", guestId);
                insert.Parameters.AddWithValue("$guestName", "Smoke Guest");
                insert.Parameters.AddWithValue("$guestPhone", "+70000000000");
                insert.Parameters.AddWithValue("$pickupDate", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insert.Parameters.AddWithValue("$created", now);
                cashOrderId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var changeResult = PaymentRepository.RegisterMixedPayment(actor, cashOrderId, new[]
            {
                new PaymentPart("Cash",150m,350m,150m,200m)
            }, "smoke-cash-change-key");

            using (var cashRow = c.CreateCommand())
            {
                cashRow.CommandText = @"SELECT CashReceivedAmount,CashAppliedAmount,ChangeAmount FROM Payments
 WHERE OrderId=$id AND Method='Cash'";
                cashRow.Parameters.AddWithValue("$id", cashOrderId);
                using var r = cashRow.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("Cash payment row was not created.");
                var changePassed = r.GetString(0) == "350.00" && r.GetString(1) == "150.00" && r.GetString(2) == "200.00"
                    && changeResult.Remaining == 0m;
                if (!rollbackPassed || !successPassed || !replayPassed || !changedKeyRejected || !changePassed)
                    return new PaymentSmokeTestResult(false,
                        $"failed: rollback={rollbackPassed}, success={successPassed}, replay={replayPassed}, changedKey={changedKeyRejected}, change={changePassed}");
            }

            return new PaymentSmokeTestResult(true, "Payment smoke test passed: rollback, success, replay, changed key and cash/change fields.");
        }
        catch (Exception ex)
        {
            return new PaymentSmokeTestResult(false, "Payment smoke test exception: " + ex.Message);
        }
    }
}
