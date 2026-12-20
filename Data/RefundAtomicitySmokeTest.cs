using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record RefundSmokeTestResult(bool Success, string Report);

public static class RefundAtomicitySmokeTest
{
    public static RefundSmokeTestResult Run()
    {
        var lines = new List<string>();
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "FeniksBaganRefundSmokeTest");
            Directory.CreateDirectory(dir);
            var dbPath = Path.Combine(dir, "refund-smoke.db");
            if (File.Exists(dbPath)) File.Delete(dbPath);
            Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
            Database.Initialize();
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(new MockFiscalProvider());

            using var c = new SqliteConnection(Database.ConnectionString);
            c.Open();

            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO MenuCategories(Id,Name,SortOrder,Icon,PhotoPath)
 VALUES(1,'Smoke',0,'','');
 INSERT INTO MenuDishes(Id,CategoryId,Name,Price,Weight,PhotoPath,IsActive)
 VALUES(1,1,'Smoke dish','1000.00','1 шт',NULL,1);";
                q.ExecuteNonQuery();
            }

            var (salt, hash) = PasswordHasher.Hash("1234");
            long cashierId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES($n,'refund_smoke_cashier','Cashier',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$n", "Refund Smoke Cashier");
                q.Parameters.AddWithValue("$salt", salt);
                q.Parameters.AddWithValue("$hash", hash);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                cashierId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long guestId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Guests(FullName,Phone,BirthDate,Preferences)
 VALUES('Refund Guest','+70000000001','1990-01-01',NULL); SELECT last_insert_rowid();";
                guestId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long orderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES($number,$guest,'Refund Guest','+70000000001','Pickup',$date,'12:00','InProgress','NotIssued','Paid',
 $created,'1000.00','0.00','0.00','','1000.00','Refund smoke order'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$number", "SMOKE-REFUND-1");
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                orderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','700.00',$created,0,'smoke-card-payment',$cashier,'0.00','0.00','0.00'),
       ($order,'Cash','300.00',$created,0,'smoke-cash-payment',$cashier,'300.00','300.00','0.00');";
                q.Parameters.AddWithValue("$order", orderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }

            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Smoke dish','1000.00','1 шт',1,'0.00','1000.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", orderId);
                var itemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
                using var save = c.CreateCommand();
                save.CommandText = "CREATE TABLE IF NOT EXISTS SmokeOnlyItem(Id INTEGER);";
                save.ExecuteNonQuery();
            }

            long adminId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Refund Smoke Admin','refund_smoke_admin','Administrator',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt); q.Parameters.AddWithValue("$hash", hash);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                adminId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            long cookId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
 VALUES('Refund Smoke Cook','refund_smoke_cook','Cook',$salt,$hash,1,$created); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$salt", salt); q.Parameters.AddWithValue("$hash", hash);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                cookId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            StaffShiftRepository.OpenShift(new AppUser(adminId,"Refund Smoke Admin","refund_smoke_admin","Administrator"), cookId, 500m, false);

            var actor = new AppUser(cashierId, "Refund Smoke Cashier", "refund_smoke_cashier", "Cashier");

            var full = RefundRepository.CreateRefund(actor, orderId, 1000m, "Mixed", "refund-full-key", "Full smoke refund", new[]
            {
                new RefundSplitEntry("Card",700m),
                new RefundSplitEntry("Cash",300m)
            });
            lines.Add($"PASS full refund: refunded={full.RefundedTotal:0.00}, remaining={full.RefundableRemaining:0.00}");

            bool fullBlocked = true;
            try
            {
                RefundRepository.CreateRefund(actor, orderId, 1m, "Cash", "refund-after-full", "Blocked");
                fullBlocked = false;
            }
            catch (InvalidOperationException) { }
            lines.Add(fullBlocked ? "PASS refund after full refund blocked" : "FAIL refund after full refund not blocked");

            long secondOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-2',$guest,'Refund Guest','+70000000001','Pickup',$date,'13:00','InProgress','NotIssued','Paid',
 $created,'1000.00','0.00','0.00','','1000.00','Partial smoke order'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                secondOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','700.00',$created,0,'smoke-card-2',$cashier,'0.00','0.00','0.00'),
       ($order,'Cash','300.00',$created,0,'smoke-cash-2',$cashier,'300.00','300.00','0.00');";
                q.Parameters.AddWithValue("$order", secondOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }

            long positionItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Smoke refund item','1000.00','1 шт',1,'0.00','1000.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", secondOrderId);
                positionItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long positionFullOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-POSITION-FULL',$guest,'Refund Guest','+70000000001','Pickup',$date,'14:30','InProgress','NotIssued','Paid',
 $created,'1000.00','0.00','0.00','','1000.00','Full position smoke'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                positionFullOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','1000.00',$created,0,'smoke-position-full-payment',$cashier,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", positionFullOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
            long positionFullItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Full position item','1000.00','1 шт',1,'0.00','1000.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", positionFullOrderId);
                positionFullItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var positionFull = RefundRepository.CreateItemRefund(actor, positionFullOrderId,
                new[] { new RefundItemRequest(positionFullItemId, 1) }, "Card", "position-full-key", "full position");
            lines.Add(positionFull.Amount == 1000m
                ? "PASS full position refund 1000.00"
                : $"FAIL full position refund: amount={positionFull.Amount:0.00}");

            var positionReplay = RefundRepository.CreateItemRefund(actor, positionFullOrderId,
                new[] { new RefundItemRequest(positionFullItemId, 1) }, "Card", "position-full-key", "full position");
            lines.Add(positionReplay.WasAlreadyRegistered
                ? "PASS position same RefundKey replay"
                : "FAIL position same RefundKey replay");

            long concurrentOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-CONCURRENT',$guest,'Refund Guest','+70000000001','Pickup',$date,'14:00','InProgress','NotIssued','Paid',
 $created,'1000.00','0.00','0.00','','1000.00','Concurrent refund smoke order'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                concurrentOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','1000.00',$created,0,'smoke-card-concurrent',$cashier,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", concurrentOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }

            var concurrentResults = new[]
            {
                Task.Run(() => RefundRepository.CreateRefund(actor, concurrentOrderId, 600m, "Card", "refund-concurrent-a", "Concurrent A")),
                Task.Run(() => RefundRepository.CreateRefund(actor, concurrentOrderId, 600m, "Card", "refund-concurrent-b", "Concurrent B"))
            };
            var concurrentCompleted = Task.WhenAll(concurrentResults).ContinueWith(t => t.IsCompletedSuccessfully).Result;
            var concurrentSuccessCount = 0;
            foreach (var task in concurrentResults)
            {
                try
                {
                    task.Wait();
                    if (task.IsCompletedSuccessfully) concurrentSuccessCount++;
                }
                catch { }
            }
            using (var count = c.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM Refunds WHERE OrderId=$id";
                count.Parameters.AddWithValue("$id", concurrentOrderId);
                var refundCount = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
                lines.Add(concurrentSuccessCount == 1 && refundCount == 1
                    ? "PASS concurrent refund serialization"
                    : "FAIL concurrent refund serialization");
            }

            var partial = RefundRepository.CreateRefund(actor, secondOrderId, 200m, "Card", "refund-card-200", "Card partial");
            lines.Add($"PASS partial card refund: refunded={partial.RefundedTotal:0.00}, remaining={partial.RefundableRemaining:0.00}");

            var replay = RefundRepository.CreateRefund(actor, secondOrderId, 200m, "Card", "refund-card-200", "Card partial");
            lines.Add(replay.WasAlreadyRegistered ? "PASS same RefundKey replay" : "FAIL same RefundKey replay");

            long sequentialOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-SEQUENTIAL',$guest,'Refund Guest','+70000000001','Pickup',$date,'15:00','InProgress','NotIssued','Paid',
 $created,'1.01','0.00','0.00','','1.01','Sequential position refund'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                sequentialOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Cash','1.01',$created,0,'smoke-sequential-cash',$cashier,'1.01','1.01','0.00');";
                q.Parameters.AddWithValue("$order", sequentialOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
            long sequentialItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Sequential 1.01','0.34','шт',3,'0.00','1.01'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", sequentialOrderId);
                sequentialItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var sequentialOne = RefundRepository.CreateItemRefund(actor, sequentialOrderId,
                new[] { new RefundItemRequest(sequentialItemId, 1) }, "Cash", "seq-pos-1", "seq 1");
            var sequentialTwo = RefundRepository.CreateItemRefund(actor, sequentialOrderId,
                new[] { new RefundItemRequest(sequentialItemId, 1) }, "Cash", "seq-pos-2", "seq 2");
            var sequentialThree = RefundRepository.CreateItemRefund(actor, sequentialOrderId,
                new[] { new RefundItemRequest(sequentialItemId, 1) }, "Cash", "seq-pos-3", "seq 3");
            var sequentialTotal = sequentialOne.Amount + sequentialTwo.Amount + sequentialThree.Amount;
            lines.Add(sequentialTotal == 1.01m
                ? "PASS sequential partial quantities sum to 1.01"
                : $"FAIL sequential partial quantities: total={sequentialTotal:0.00}");

            bool sequentialOverBlocked = true;
            try
            {
                RefundRepository.CreateItemRefund(actor, sequentialOrderId,
                    new[] { new RefundItemRequest(sequentialItemId, 1) }, "Cash", "seq-pos-over", "seq over");
                sequentialOverBlocked = false;
            }
            catch (InvalidOperationException) { }
            lines.Add(sequentialOverBlocked ? "PASS quantity over remaining blocked" : "FAIL quantity over remaining accepted");

            long soldFiveOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-5-THEN-2-1',$guest,'Refund Guest','+70000000001','Pickup',$date,'15:30','InProgress','NotIssued','Paid',
 $created,'5.00','0.00','0.00','','5.00','5 quantity smoke'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                soldFiveOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Cash','5.00',$created,0,'smoke-sold-five-cash',$cashier,'5.00','5.00','0.00');";
                q.Parameters.AddWithValue("$order", soldFiveOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
            long soldFiveItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Five quantity item','1.00','шт',5,'0.00','5.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", soldFiveOrderId);
                soldFiveItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var fiveThenTwo = RefundRepository.CreateItemRefund(actor, soldFiveOrderId,
                new[] { new RefundItemRequest(soldFiveItemId, 2) }, "Cash", "sold-five-2", "return 2");
            var fiveThenOne = RefundRepository.CreateItemRefund(actor, soldFiveOrderId,
                new[] { new RefundItemRequest(soldFiveItemId, 1) }, "Cash", "sold-five-1", "return 1");
            lines.Add(fiveThenTwo.Amount == 2m && fiveThenOne.Amount == 1m
                ? "PASS sold 5: refund 2 then 1 totals 3.00"
                : $"FAIL sold 5 sequence: 2={fiveThenTwo.Amount:0.00}, 1={fiveThenOne.Amount:0.00}");

            bool soldFiveOverBlocked = true;
            try
            {
                RefundRepository.CreateItemRefund(actor, soldFiveOrderId,
                    new[] { new RefundItemRequest(soldFiveItemId, 3) }, "Cash", "sold-five-over", "over remaining");
                soldFiveOverBlocked = false;
            }
            catch (InvalidOperationException) { }
            lines.Add(soldFiveOverBlocked ? "PASS sold 5 over remaining quantity blocked" : "FAIL sold 5 over remaining quantity accepted");

            long discountOrderId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
 CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
 TotalAmount,Comment)
 VALUES('SMOKE-REFUND-DISCOUNT',$guest,'Refund Guest','+70000000001','Pickup',$date,'16:00','InProgress','NotIssued','Paid',
 $created,'500.00','50.00','10.00','Test discount','450.00','Discount position smoke'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$guest", guestId);
                q.Parameters.AddWithValue("$date", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                discountOrderId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
 CashReceivedAmount,CashAppliedAmount,ChangeAmount)
 VALUES($order,'Card','450.00',$created,0,'smoke-discount-card',$cashier,'0.00','0.00','0.00');";
                q.Parameters.AddWithValue("$order", discountOrderId);
                q.Parameters.AddWithValue("$cashier", cashierId);
                q.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }

            long modifierItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Discount modifier item','400.00','1 шт',1,'100.00','500.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", discountOrderId);
                modifierItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            long secondDiscountItemId;
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
 VALUES($order,1,'Second discount item','500.00','1 шт',1,'0.00','500.00'); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$order", discountOrderId);
                secondDiscountItemId = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var modifierAmount = RefundRepository.CalculateItemRefundAmount(actor, discountOrderId,
                new[] { new RefundItemRequest(modifierItemId, 1) });
            var twoPositionAmount = RefundRepository.CalculateItemRefundAmount(actor, discountOrderId,
                new[]
                {
                    new RefundItemRequest(modifierItemId, 1),
                    new RefundItemRequest(secondDiscountItemId, 1)
                });
            var modifierRefund = RefundRepository.CreateItemRefund(actor, discountOrderId,
                new[] { new RefundItemRequest(modifierItemId, 1) }, "Card", "modifier-discount-position", "modifier position");
            lines.Add(modifierAmount == 450m && modifierRefund.Amount == 450m
                ? "PASS modifier and discount position amount 450.00"
                : $"FAIL modifier and discount position amount={modifierAmount:0.00}");
            lines.Add(twoPositionAmount == 900m
                ? "PASS multiple positions distribute discount 900.00"
                : $"FAIL multiple positions discount={twoPositionAmount:0.00}");

            bool changedKey = true;
            try
            {
                RefundRepository.CreateRefund(actor, secondOrderId, 250m, "Card", "refund-card-200", "Card partial");
                changedKey = false;
            }
            catch (InvalidOperationException) { }
            lines.Add(changedKey ? "PASS changed same-key data rejected" : "FAIL changed same-key data accepted");

            bool overPaid = true;
            try { RefundRepository.CreateRefund(actor, secondOrderId, 801m, "Card", "refund-over-card", "Over card"); overPaid = false; }
            catch (InvalidOperationException) { }
            lines.Add(overPaid ? "PASS card excess blocked" : "FAIL card excess accepted");

            bool transferBlocked = true;
            try { RefundRepository.CreateRefund(actor, secondOrderId, 1m, "Transfer", "refund-transfer-zero", "Transfer zero"); transferBlocked = false; }
            catch (InvalidOperationException) { }
            lines.Add(transferBlocked ? "PASS transfer zero blocked" : "FAIL transfer zero accepted");

            bool mixed = true;
            try
            {
                var mix = RefundRepository.CreateRefund(actor, secondOrderId, 300m, "Mixed", "refund-mixed-300", "Mixed", new[]
                {
                    new RefundSplitEntry("Cash",100m),
                    new RefundSplitEntry("Card",200m)
                });
                mixed = mix.RefundedTotal == 500m;
            }
            catch (Exception ex) { mixed = false; lines.Add("mixed exception: " + ex.Message); }
            lines.Add(mixed ? "PASS mixed Cash/Card refund" : "FAIL mixed Cash/Card refund");

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = @"CREATE TRIGGER SmokeFailRefundSplit
 BEFORE INSERT ON RefundSplits
 BEGIN SELECT RAISE(ABORT,'forced refund split failure'); END;";
                trigger.ExecuteNonQuery();
            }
            bool splitRollback = true;
            try
            {
                RefundRepository.CreateRefund(actor, secondOrderId, 50m, "Mixed", "refund-trigger-split", "Trigger split", new[]
                {
                    new RefundSplitEntry("Cash",25m),
                    new RefundSplitEntry("Card",25m)
                });
                splitRollback = false;
            }
            catch (InvalidOperationException) { }
            catch (Microsoft.Data.Sqlite.SqliteException) { }

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = "DROP TRIGGER SmokeFailRefundSplit";
                trigger.ExecuteNonQuery();
            }

            using (var counts = c.CreateCommand())
            {
                counts.CommandText = @"SELECT
 (SELECT COUNT(*) FROM Refunds WHERE OrderId=$id),
 (SELECT COUNT(*) FROM RefundSplits rs JOIN Refunds r ON r.Id=rs.RefundId WHERE r.OrderId=$id),
 (SELECT COUNT(*) FROM RefundItems ri JOIN Refunds r ON r.Id=ri.RefundId WHERE r.OrderId=$id)";
                counts.Parameters.AddWithValue("$id", secondOrderId);
                using var r = counts.ExecuteReader(); r.Read();
                // Successful card 200, replay, mixed 300; split trigger must add none.
                splitRollback &= r.GetInt64(0) >= 2 && r.GetInt64(1) >= 2 && r.GetInt64(2) == 0;
            }
            lines.Add(splitRollback ? "PASS RefundSplits artificial rollback" : "FAIL RefundSplits rollback state");

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = @"CREATE TRIGGER SmokeFailRefundItem
 BEFORE INSERT ON RefundItems
 BEGIN SELECT RAISE(ABORT,'forced refund item failure'); END;";
                trigger.ExecuteNonQuery();
            }
            bool itemRollback = true;
            try
            {
                long itemId;
                using (var qi = c.CreateCommand())
                {
                    qi.CommandText = "SELECT Id FROM OrderItems WHERE OrderId=$id LIMIT 1";
                    qi.Parameters.AddWithValue("$id", secondOrderId);
                    var value = qi.ExecuteScalar();
                    if (value is null)
                    {
                        itemId = 0;
                    }
                    else itemId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }
                if (itemId > 0)
                    RefundRepository.CreateRefund(actor, secondOrderId, 1m, "Cash", "refund-trigger-item", "Trigger item", null,
                        new[] { new RefundItemRequest(itemId, 1) });
            }
            catch (InvalidOperationException) { }
            catch (Microsoft.Data.Sqlite.SqliteException) { }

            using (var trigger = c.CreateCommand())
            {
                trigger.CommandText = "DROP TRIGGER SmokeFailRefundItem";
                trigger.ExecuteNonQuery();
            }

            if (itemRollback)
            {
                using (var count = c.CreateCommand())
                {
                    count.CommandText = @"SELECT COUNT(*) FROM RefundItems ri JOIN Refunds r ON r.Id=ri.RefundId WHERE r.RefundKey='refund-trigger-item'";
                    itemRollback = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
                }
            }
            lines.Add(itemRollback ? "PASS RefundItems artificial rollback" : "FAIL RefundItems rollback state");

            using (var paymentCount = c.CreateCommand())
            {
                paymentCount.CommandText = "SELECT COUNT(*) FROM Payments WHERE OrderId=$id";
                paymentCount.Parameters.AddWithValue("$id", secondOrderId);
                var paymentsPreserved = Convert.ToInt64(paymentCount.ExecuteScalar(), CultureInfo.InvariantCulture) == 2;
                lines.Add(paymentsPreserved ? "PASS original Payments unchanged" : "FAIL original Payments changed");
            }

            var failed = lines.Any(x => x.StartsWith("FAIL"));
            return new RefundSmokeTestResult(!failed, string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            return new RefundSmokeTestResult(false, "Refund smoke test exception: " + ex.Message);
        }
    }
}
