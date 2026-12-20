using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record ShiftCashSmokeTestResult(bool Success, string Report);

public static class ShiftCashSmokeTest
{
    public static ShiftCashSmokeTestResult Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"FeniksBaganShiftCashSmokeTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var dbPath = Path.Combine(directory, "shift-cash.db");
        var previousDbPath = Environment.GetEnvironmentVariable("FENIKSBAGAN_DB_PATH");
        Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
        var lines = new List<string>();
        try
        {
            Database.Initialize();
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(new MockFiscalProvider());
            using var connection = new SqliteConnection(Database.ConnectionString);
            connection.Open();
            var now = DateTimeOffset.Now;
            var stamp = now.ToString("O", CultureInfo.InvariantCulture);
            var (salt, hash) = PasswordHasher.Hash("1234");
            var admin = CreateUser(connection, "Shift Admin", "shift_admin", "Administrator", salt, hash, stamp);
            var cashier = CreateUser(connection, "Shift Cashier", "shift_cashier", "Cashier", salt, hash, stamp);
            var cook = CreateUser(connection, "Shift Cook", "shift_cook", "Cook", salt, hash, stamp);
            var actor = new AppUser(admin, "Shift Admin", "shift_admin", "Administrator");
            var operatorUser = new AppUser(cashier, "Shift Cashier", "shift_cashier", "Cashier");
            var guestId = CreateGuest(connection);

            var openMethod = typeof(StaffShiftRepository).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(x => x.Name == nameof(StaffShiftRepository.OpenShift));
            Add(lines, "Единственный OpenShift требует размен и подтверждение нуля",
                typeof(StaffShiftRepository).GetMethods(BindingFlags.Public | BindingFlags.Static).Count(x => x.Name == nameof(StaffShiftRepository.OpenShift)) == 1 &&
                openMethod.GetParameters().Length == 4 && openMethod.GetParameters()[2].ParameterType == typeof(decimal) &&
                openMethod.GetParameters()[3].ParameterType == typeof(bool));

            var positiveShift = Open(actor, cook, 100m, false);
            Add(lines, "Открытие с положительным разменом", positiveShift > 0);
            RejectOpen(lines, actor, cook, -1m, false, "Запрет отрицательного размена");
            RejectOpen(lines, actor, cook, 0m, false, "Запрет неподтверждённого нулевого размена");
            RejectOpen(lines, actor, cook, 50m, false, "Запрет второй открытой смены");

            var partialOrder = CreateOrder(connection, guestId, "SHIFT-PARTIAL", 600m, stamp);
            PaymentRepository.RegisterMixedPayment(operatorUser, partialOrder, new[]
            {
                new PaymentPart("Cash", 200m, 250m, 200m, 50m),
                new PaymentPart("Card", 100m, 0m, 0m, 0m)
            }, "shift-cash-mixed");

            // Seed a legacy Transfer row directly. New transfers are blocked; historical ones
            // remain visible and refundable without rewriting their original payment method.
            using (var legacyTransfer = connection.CreateCommand())
            {
                legacyTransfer.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,ShiftId,
CashReceivedAmount,CashAppliedAmount,ChangeAmount)
VALUES($order,'Transfer','50.00',$created,0,'legacy-shift-transfer',$user,$shift,'0','0','0')";
                legacyTransfer.Parameters.AddWithValue("$order", partialOrder);
                legacyTransfer.Parameters.AddWithValue("$created", stamp);
                legacyTransfer.Parameters.AddWithValue("$user", cashier);
                legacyTransfer.Parameters.AddWithValue("$shift", positiveShift);
                legacyTransfer.ExecuteNonQuery();
            }
            var cashRefund = RefundRepository.CreateRefund(operatorUser, partialOrder, 50m, "Mixed", "shift-cash-refund", "Smoke", new[]
            {
                new RefundSplitEntry("Cash", 30m), new RefundSplitEntry("Card", 20m)
            });
            RefundRepository.CreateRefund(operatorUser, partialOrder, 25m, "Mixed", "shift-transfer-refund", "Smoke", new[]
            {
                new RefundSplitEntry("Transfer", 10m), new RefundSplitEntry("Card", 15m)
            });

            var fullyReturnedOrder = CreateOrder(connection, guestId, "SHIFT-RETURNED", 100m, stamp);
            PaymentRepository.RegisterPayment(operatorUser, fullyReturnedOrder, "Card", 100m, "shift-card-full");
            RefundRepository.CreateRefund(operatorUser, fullyReturnedOrder, 100m, "Card", "shift-card-full-refund", "Smoke");
            var unpaidOrder = CreateOrder(connection, guestId, "SHIFT-UNPAID", 80m, stamp);

            var summary = StaffShiftRepository.GetShiftCloseSummary(actor, positiveShift);
            Add(lines, "Размен + фактическое получение - сдача - наличный возврат",
                summary.OpeningCash == 100m && summary.CashReceived == 250m && summary.Change == 50m &&
                summary.CashRefunds == 30m && summary.ExpectedCash == 270m);
            Add(lines, "Card/Transfer не включаются в наличность; возвраты считаются по способам",
                summary.CardPayments == 200m && summary.TransferPayments == 50m &&
                summary.CardRefunds == 135m && summary.TransferRefunds == 10m && summary.ExpectedCash == 270m &&
                summary.PaymentCount == 4 && summary.RefundCount == 3);
            Add(lines, "Платёж и возврат сохраняют исполнителя",
                ReadLong(connection, "SELECT COUNT(*) FROM Payments WHERE CreatedByUserId=$id AND ShiftId=$shift", cashier, positiveShift) == 4 &&
                ReadLong(connection, "SELECT COUNT(*) FROM Refunds WHERE CreatedByUserId=$id AND ShiftId=$shift", cashier, positiveShift) == 3 && cashRefund.RefundId > 0);

            using (var updateExpiry = connection.CreateCommand())
            {
                updateExpiry.CommandText = "UPDATE Shifts SET ExpiresAt=$expires WHERE Id=$id";
                updateExpiry.Parameters.AddWithValue("$expires", now.AddMinutes(30).ToString("O", CultureInfo.InvariantCulture));
                updateExpiry.Parameters.AddWithValue("$id", positiveShift);
                updateExpiry.ExecuteNonQuery();
            }
            var warning = StaffShiftRepository.TryMarkShiftExpiryWarning(now);
            Add(lines, "Предупреждение выдаётся в пределах часа до окончания", warning is not null && !warning.IsExpired);
            Add(lines, "Предупреждение показывается только один раз", StaffShiftRepository.TryMarkShiftExpiryWarning(now) is null);

            var oldOrder = CreateOrder(connection, guestId, "SHIFT-OLD-ORDER", 100m, stamp);
            PaymentRepository.RegisterPayment(operatorUser, oldOrder, "Card", 100m, "shift-old-order-payment");
            var expiredAt = now.AddHours(-1).ToString("O", CultureInfo.InvariantCulture);
            using (var expire = connection.CreateCommand())
            {
                expire.CommandText = "UPDATE Shifts SET ExpiresAt=$expires WHERE Id=$id";
                expire.Parameters.AddWithValue("$expires", expiredAt);
                expire.Parameters.AddWithValue("$id", positiveShift);
                expire.ExecuteNonQuery();
            }
            var blockedPaymentOrder = CreateOrder(connection, guestId, "SHIFT-BLOCK-PAYMENT", 100m, stamp);
            var paymentBlocked = false;
            try { PaymentRepository.RegisterPayment(operatorUser, blockedPaymentOrder, "Card", 100m, "shift-expired-payment"); }
            catch (InvalidOperationException) { paymentBlocked = true; }
            Add(lines, "Платёж блокируется после 20 часов", paymentBlocked);
            var refundBlocked = false;
            try { RefundRepository.CreateRefund(operatorUser, oldOrder, 10m, "Card", "shift-expired-refund", "Smoke"); }
            catch (InvalidOperationException) { refundBlocked = true; }
            Add(lines, "Возврат блокируется после 20 часов", refundBlocked);

            var firstPreview = StaffShiftRepository.GetShiftCloseSummary(actor, positiveShift);
            var countedCash = firstPreview.ExpectedCash + 25m;
            var close = StaffShiftRepository.CloseShift(actor, countedCash, firstPreview);
            Add(lines, "Просроченную смену можно закрыть", close.Status == "Closed");
            Add(lines, "Сотрудник закрытия сохранён отдельно от исполнителей платежей/возвратов",
                ReadLong(connection, "SELECT ClosedByUserId FROM Shifts WHERE Id=$id", positiveShift) == admin &&
                ReadLong(connection, "SELECT OpenedByUserId FROM Shifts WHERE Id=$id", positiveShift) == admin);
            Add(lines, "Закрытие сохраняет долг и частичную оплату заказов",
                ReadString(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", partialOrder) == "PartiallyPaid" &&
                ReadString(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", unpaidOrder) == "Unpaid" &&
                ReadString(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", fullyReturnedOrder) == "Refunded" &&
                ReadLong(connection, "SELECT COUNT(*) FROM Payments WHERE OrderId=$id", partialOrder) == 3 &&
                ReadLong(connection, "SELECT COUNT(*) FROM Refunds WHERE OrderId=$id", fullyReturnedOrder) == 1);
            var persisted = StaffShiftRepository.GetShiftCloseSummary(actor, positiveShift);
            Add(lines, "Пересчёт и расхождение сохраняются", persisted.CountedCashAmount == countedCash && persisted.CashVarianceAmount == 25m);
            var doubleCloseRejected = false;
            try { StaffShiftRepository.CloseShift(actor, persisted.ExpectedCash, persisted); }
            catch (InvalidOperationException) { doubleCloseRejected = true; }
            Add(lines, "Повторное закрытие не выполняется", doubleCloseRejected && ReadLong(connection, "SELECT COUNT(*) FROM ShiftCookPayroll WHERE ShiftId=$id", positiveShift) == 1);

            var secondShift = Open(actor, cook, 0m, true);
            Add(lines, "Явное открытие с нулевым разменом", StaffShiftRepository.GetShiftCloseSummary(actor, secondShift).OpeningCash == 0m);
            var oldOrderRefund = RefundRepository.CreateRefund(operatorUser, oldOrder, 100m, "Card", "shift-old-order-refund", "Old order refund");
            Add(lines, "Возврат старого заказа относится к текущей смене", oldOrderRefund.RefundId > 0 &&
                ReadLong(connection, "SELECT ShiftId FROM Refunds WHERE Id=$id", oldOrderRefund.RefundId) == secondShift);

            var secondSummary = StaffShiftRepository.GetShiftCloseSummary(actor, secondShift);
            using (var expire = connection.CreateCommand())
            {
                expire.CommandText = "UPDATE Shifts SET ExpiresAt=$expires WHERE Id=$id";
                expire.Parameters.AddWithValue("$expires", now.AddMinutes(40).ToString("O", CultureInfo.InvariantCulture));
                expire.Parameters.AddWithValue("$id", secondShift);
                expire.ExecuteNonQuery();
            }
            var secondWarning = StaffShiftRepository.TryMarkShiftExpiryWarning(now);
            Add(lines, "Новое предупреждение привязано к новой смене", secondWarning is not null && secondWarning.ShiftId == secondShift);

            var closeResults = new System.Collections.Concurrent.ConcurrentBag<bool>();
            using var start = new ManualResetEventSlim(false);
            var closeAttempts = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                start.Wait();
                try
                {
                    StaffShiftRepository.CloseShift(actor, secondSummary.ExpectedCash, secondSummary);
                    closeResults.Add(true);
                }
                catch (InvalidOperationException) { closeResults.Add(false); }
                catch (SqliteException) { closeResults.Add(false); }
            })).ToArray();
            start.Set();
            Task.WaitAll(closeAttempts);
            Add(lines, "Два параллельных закрытия дают ровно один результат", closeResults.Count == 2 && closeResults.Count(x => x) == 1 &&
                ReadLong(connection, "SELECT COUNT(*) FROM ShiftCookPayroll WHERE ShiftId=$id", secondShift) == 1);

            return new ShiftCashSmokeTestResult(lines.All(x => x.StartsWith("PASS", StringComparison.Ordinal)), string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            lines.Add("FAIL: Необработанная ошибка теста: " + ex);
            return new ShiftCashSmokeTestResult(false, string.Join(Environment.NewLine, lines));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            if (Directory.Exists(directory)) Directory.Delete(directory);
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", previousDbPath);
        }
    }

    private static long Open(AppUser actor, long cookId, decimal cash, bool zeroConfirmed)
    {
        StaffShiftRepository.OpenShift(actor, cookId, cash, zeroConfirmed);
        return StaffShiftRepository.GetOpenShiftId() ?? throw new InvalidOperationException("Открытая смена не найдена.");
    }

    private static void RejectOpen(List<string> lines, AppUser actor, long cookId, decimal cash, bool confirmed, string name)
    {
        var rejected = false;
        try { StaffShiftRepository.OpenShift(actor, cookId, cash, confirmed); }
        catch (InvalidOperationException) { rejected = true; }
        Add(lines, name, rejected);
    }

    private static long CreateUser(SqliteConnection connection, string name, string login, string role,
        string salt, string hash, string stamp)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt) VALUES($name,$login,$role,$salt,$hash,1,$created); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$name", name); command.Parameters.AddWithValue("$login", login);
        command.Parameters.AddWithValue("$role", role); command.Parameters.AddWithValue("$salt", salt);
        command.Parameters.AddWithValue("$hash", hash); command.Parameters.AddWithValue("$created", stamp);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long CreateGuest(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Guests(FullName,Phone,BirthDate) VALUES('Shift Guest',$phone,'1990-01-01'); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$phone", "+7" + Random.Shared.Next(1000000000, 1999999999).ToString(CultureInfo.InvariantCulture));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long CreateOrder(SqliteConnection connection, long guestId, string number, decimal total, string stamp)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,PickupType,PickupDate,PickupTime,CookingStatus,HandoverStatus,
PaymentStatus,CreatedAt,TotalAmount,Comment) VALUES($number,$guest,'Pickup','2030-01-01','12:00','InProgress','NotIssued','Unpaid',$created,$total,'Shift smoke');
SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$number", number); command.Parameters.AddWithValue("$guest", guestId);
        command.Parameters.AddWithValue("$created", stamp); command.Parameters.AddWithValue("$total", total.ToString("0.00", CultureInfo.InvariantCulture));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long ReadLong(SqliteConnection connection, string sql, long value, long? shift = null)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", value);
        if (shift.HasValue) command.Parameters.AddWithValue("$shift", shift.Value);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string ReadString(SqliteConnection connection, string sql, long orderId)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", orderId);
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static void Add(List<string> lines, string name, bool pass) => lines.Add($"{(pass ? "PASS" : "FAIL")}: {name}");
}
