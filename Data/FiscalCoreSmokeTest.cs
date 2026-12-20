using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record FiscalCoreSmokeTestResult(bool Success, string Report);

public static class FiscalCoreSmokeTest
{
    public static FiscalCoreSmokeTestResult Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"FeniksBaganFiscalCoreSmokeTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var dbPath = Path.Combine(directory, "fiscal-core.db");
        var previousDbPath = Environment.GetEnvironmentVariable("FENIKSBAGAN_DB_PATH");
        Environment.SetEnvironmentVariable("FENIKSBAGAN_DB_PATH", dbPath);
        var lines = new List<string>();
        try
        {
            Database.Initialize();
            using var connection = new SqliteConnection(Database.ConnectionString);
            connection.Open();
            var now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            var (salt, hash) = PasswordHasher.Hash("1234");
            var adminId = InsertUser(connection, "Fiscal Test Admin", "fiscal_test_admin", "Administrator", salt, hash, now);
            var cashierId = InsertUser(connection, "Fiscal Test Cashier", "fiscal_test_cashier", "Cashier", salt, hash, now);
            var cookId = InsertUser(connection, "Fiscal Test Cook", "fiscal_test_cook", "Cook", salt, hash, now);
            var guestId = InsertGuest(connection);
            var admin = new AppUser(adminId, "Fiscal Test Admin", "fiscal_test_admin", "Administrator");
            var cashier = new AppUser(cashierId, "Fiscal Test Cashier", "fiscal_test_cashier", "Cashier");
            var shift1 = OpenShift(admin, cookId, 100m, false);

            var noProviderPaymentOrder = InsertOrder(connection, guestId, "FC-NO-PROVIDER-PAYMENT", 25m, 25m, 0m, 0m, "Pickup", now);
            var noProviderRefundOrder = InsertOrder(connection, guestId, "FC-NO-PROVIDER-REFUND", 25m, 25m, 0m, 0m, "Pickup", now);
            using (var seedPayment = connection.CreateCommand())
            {
                seedPayment.CommandText = @"INSERT INTO Payments(OrderId,Method,Amount,CreatedAt,IsVoided,PaymentKey,CreatedByUserId,
CashReceivedAmount,CashAppliedAmount,ChangeAmount,ShiftId)
VALUES($order,'Card','25.00',$at,0,'fc-no-provider-seed',$user,'0.00','0.00','0.00',$shift)";
                seedPayment.Parameters.AddWithValue("$order", noProviderRefundOrder);
                seedPayment.Parameters.AddWithValue("$at", now);
                seedPayment.Parameters.AddWithValue("$user", cashierId);
                seedPayment.Parameters.AddWithValue("$shift", shift1);
                seedPayment.ExecuteNonQuery();
            }
            var paymentsBeforeNoProvider = ReadLong(connection, "SELECT COUNT(*) FROM Payments");
            var refundsBeforeNoProvider = ReadLong(connection, "SELECT COUNT(*) FROM Refunds");
            var operationsBeforeNoProvider = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations");
            var paymentBlockedWithoutProvider = false;
            try { PaymentRepository.RegisterPayment(cashier, noProviderPaymentOrder, "Card", 25m, "fc-no-provider-payment"); }
            catch (InvalidOperationException ex) { paymentBlockedWithoutProvider = ex.Message.Contains("провайдер не настроен", StringComparison.OrdinalIgnoreCase); }
            var refundBlockedWithoutProvider = false;
            try { RefundRepository.CreateRefund(cashier, noProviderRefundOrder, 10m, "Card", "fc-no-provider-refund", "No provider"); }
            catch (InvalidOperationException ex) { refundBlockedWithoutProvider = ex.Message.Contains("провайдер не настроен", StringComparison.OrdinalIgnoreCase); }
            Add(lines, "Без настроенного провайдера оплата и возврат блокируются до финансовой записи",
                paymentBlockedWithoutProvider && refundBlockedWithoutProvider &&
                ReadLong(connection, "SELECT COUNT(*) FROM Payments") == paymentsBeforeNoProvider &&
                ReadLong(connection, "SELECT COUNT(*) FROM Refunds") == refundsBeforeNoProvider &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == operationsBeforeNoProvider &&
                ReadText(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", noProviderPaymentOrder) == "Unpaid");

            var provider = new MockFiscalProvider();
            using var providerScope = FiscalOperationCoordinator.UseProviderForTesting(provider);
            FiscalOperationCoordinator.EnsureReadyForFinancialOperation();
            Add(lines, "Миграция v22 и безопасное тестовое окружение", ReadLong(connection, "PRAGMA user_version") == 22);

            var ordinaryOrder = InsertOrder(connection, guestId, "FC-ORDINARY", 100m, 100m, 0m, 0m, "Pickup", now);
            var ordinaryPayment = PaymentRepository.RegisterPayment(cashier, ordinaryOrder, "Card", 100m, "fc-ordinary-payment");
            var ordinaryKey = "fiscal:payment:fc-ordinary-payment";
            var ordinaryId = ReadOperationId(connection, ordinaryKey);
            Add(lines, "Обычная оплата сохраняет документ и попытку Mock", ordinaryPayment.PaymentId > 0 &&
                ReadStatus(connection, ordinaryId) == "Confirmed" && ReadLong(connection,
                    "SELECT COUNT(*) FROM FiscalDocuments WHERE FiscalOperationId=$id AND IsTestDocument=1", ordinaryId) == 1 &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperationAttempts WHERE FiscalOperationId=$id", ordinaryId) == 1);

            var mixedOrder = InsertOrder(connection, guestId, "FC-MIXED", 975m, 1000m, 100m, 75m, "Delivery", now);
            var dishIds = InsertMenu(connection);
            var itemA = InsertOrderItem(connection, mixedOrder, dishIds.DishA, "Tempura", 300m, 20m, 2, 640m, dishIds.Modifier);
            InsertOrderItem(connection, mixedOrder, dishIds.DishB, "Rice", 180m, 0m, 2, 360m, null);
            var mixedParts = new[]
            {
                new PaymentPart("Cash", 300m, 350m, 300m, 50m),
                new PaymentPart("Card", 150m, 0m, 0m, 0m)
            };
            var mixedPayment = PaymentRepository.RegisterMixedPayment(cashier, mixedOrder, mixedParts, "fc-mixed-payment");
            var mixedKey = "fiscal:payment:fc-mixed-payment";
            var mixedId = ReadOperationId(connection, mixedKey);
            var mixedSnapshot = ReadSnapshot(connection, mixedId);
            Add(lines, "Смешанная оплата содержит позиции, модификаторы, скидку, доставку и все PaymentId",
                mixedPayment.Remaining == 525m && mixedSnapshot.OperationType == "PaymentPrepayment" &&
                mixedSnapshot.TaxAttributes.PaymentMethod == "PartialPrepayment" &&
                mixedSnapshot.Items.Count == 2 && mixedSnapshot.Items[0].Modifiers.Single().ModifierId == dishIds.Modifier &&
                mixedSnapshot.Items[0].GrossLineTotal == 640m && mixedSnapshot.OrderDiscountAmount == 100m &&
                mixedSnapshot.DeliveryAmount == 75m && mixedSnapshot.OrderTotal == 975m &&
                mixedSnapshot.Payments.Select(x => x.Method).OrderBy(x => x).SequenceEqual(new[] { "Card", "Cash" }) &&
                mixedSnapshot.Payments.Single(x => x.Method == "Cash").CashReceived == 350m &&
                mixedSnapshot.Payments.Single(x => x.Method == "Cash").CashApplied == 300m &&
                mixedSnapshot.Payments.Single(x => x.Method == "Cash").Change == 50m &&
                mixedSnapshot.PaymentIds.Count == 2 && mixedSnapshot.ShiftId == shift1 &&
                mixedSnapshot.UserId == cashierId && mixedSnapshot.TaxAttributes.Status == "NotConfigured");
            Add(lines, "Частичная оплата создаёт отдельную immutable-операцию", mixedPayment.PaymentStatus == "PartiallyPaid" &&
                mixedSnapshot.Amount == 450m && mixedSnapshot.PrepaymentFiscalDocumentId is null);

            var stagedOrder = InsertOrder(connection, guestId, "FC-STAGED-HANDOVER", 100m, 100m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, stagedOrder, "Card", 40m, "fc-staged-prepay-1");
            var stagedFirstId = ReadOperationId(connection, "fiscal:payment:fc-staged-prepay-1");
            PaymentRepository.RegisterPayment(cashier, stagedOrder, "Cash", 60m, "fc-staged-prepay-2");
            var stagedSecondId = ReadOperationId(connection, "fiscal:payment:fc-staged-prepay-2");
            var stagedSecondSnapshot = ReadSnapshot(connection, stagedSecondId);
            OrderManagementRepository.MarkIssued(cashier, stagedOrder);
            var stagedBalanceKey = "fiscal:balance:" + stagedOrder.ToString(CultureInfo.InvariantCulture);
            var stagedBalanceId = ReadOperationId(connection, stagedBalanceKey);
            var stagedBalance = ReadSnapshot(connection, stagedBalanceId);
            Add(lines, "Две предоплаты связываются с двумя чеками, затем закрываются одним зачётом аванса",
                stagedFirstId > 0 && stagedSecondSnapshot.PrepaymentFiscalDocumentId is not null &&
                stagedSecondSnapshot.TaxAttributes.PaymentMethod == "FullPrepayment" &&
                stagedBalance.OperationType == "PaymentBalance" && stagedBalance.TaxAttributes.PaymentMethod == "FullPayment" && stagedBalance.Amount == 100m &&
                stagedBalance.PrepaymentDocuments?.Count == 2 &&
                stagedBalance.Payments.Single().Method == "PrepaymentOffset" &&
                stagedBalance.Payments.Single().Amount == 100m &&
                FiscalRepository.GetOperationStatus(stagedBalanceId) == "Confirmed" &&
                OrderManagementRepository.Get(cashier, stagedOrder)?.HandoverStatus == "Issued");

            var atHandoverOrder = InsertOrder(connection, guestId, "FC-HANDOVER-REMAINDER", 100m, 100m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, atHandoverOrder, "Card", 40m, "fc-handover-prepay");
            var atHandover = PaymentRepository.RegisterMixedPayment(cashier, atHandoverOrder, new[]
            {
                new PaymentPart("Cash", 30m, 30m, 30m, 0m),
                new PaymentPart("Card", 30m, 0m, 0m, 0m)
            }, "fc-handover-final", isFinalSettlement: true);
            var atHandoverKey = "fiscal:balance:" + atHandoverOrder.ToString(CultureInfo.InvariantCulture);
            var atHandoverId = ReadOperationId(connection, atHandoverKey);
            var atHandoverSnapshot = ReadSnapshot(connection, atHandoverId);
            OrderManagementRepository.MarkIssued(cashier, atHandoverOrder);
            Add(lines, "Оплата остатка при выдаче формирует полный расчёт с зачётом предоплаты и новыми способами оплаты",
                atHandover.Remaining == 0m && atHandoverSnapshot.OperationType == "PaymentBalance" &&
                atHandoverSnapshot.TaxAttributes.PaymentMethod == "FullPayment" &&
                atHandoverSnapshot.Amount == 100m && atHandoverSnapshot.PrepaymentDocuments?.Count == 1 &&
                atHandoverSnapshot.Payments.Any(x => x.Method == "PrepaymentOffset" && x.Amount == 40m) &&
                atHandoverSnapshot.Payments.Any(x => x.Method == "Cash" && x.Amount == 30m) &&
                atHandoverSnapshot.Payments.Any(x => x.Method == "Card" && x.Amount == 30m) &&
                FiscalRepository.GetOperationStatus(atHandoverId) == "Confirmed" &&
                OrderManagementRepository.Get(cashier, atHandoverOrder)?.HandoverStatus == "Issued");

            var handoverRefund = RefundRepository.CreateRefund(cashier, atHandoverOrder, 10m,
                "Card", "fc-handover-refund", "Возврат после окончательного расчёта");
            var handoverRefundId = ReadOperationId(connection, "fiscal:refund:fc-handover-refund");
            var handoverRefundSnapshot = ReadSnapshot(connection, handoverRefundId);
            Add(lines, "Возврат после финального расчёта сохраняет связь с предоплатой и окончательными платежами",
                handoverRefund.RefundId > 0 && handoverRefundSnapshot.SourcePayments.Count == 3 &&
                handoverRefundSnapshot.SourcePayments.All(x => x.FiscalOperationId is not null && x.FiscalStatus == "Confirmed") &&
                FiscalRepository.GetOperationStatus(handoverRefundId) == "Confirmed");

            var paymentsAfterIssuedRefund = ReadLong(connection, "SELECT COUNT(*) FROM Payments WHERE OrderId=$id", atHandoverOrder);
            var postIssuePaymentBlocked = false;
            try { PaymentRepository.RegisterPayment(cashier, atHandoverOrder, "Card", 10m, "fc-post-issue-payment"); }
            catch (InvalidOperationException ex) { postIssuePaymentBlocked = ex.Message.Contains("Выданный заказ", StringComparison.OrdinalIgnoreCase); }
            Add(lines, "После выдачи нельзя принимать новую оплату даже после частичного возврата",
                postIssuePaymentBlocked && ReadLong(connection, "SELECT COUNT(*) FROM Payments WHERE OrderId=$id", atHandoverOrder) == paymentsAfterIssuedRefund);

            var operationsBeforeReplay = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations");
            var attemptsBeforeReplay = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperationAttempts WHERE FiscalOperationId=$id", mixedId);
            var replay = PaymentRepository.RegisterMixedPayment(cashier, mixedOrder, mixedParts, "fc-mixed-payment");
            Add(lines, "Повтор с тем же ключом не создаёт операцию или попытку", replay.WasAlreadyRegistered &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == operationsBeforeReplay &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperationAttempts WHERE FiscalOperationId=$id", mixedId) == attemptsBeforeReplay);
            var changedKeyRejected = false;
            try
            {
                PaymentRepository.RegisterMixedPayment(cashier, mixedOrder, new[]
                {
                    new PaymentPart("Cash", 299m, 349m, 299m, 50m), mixedParts[1]
                }, "fc-mixed-payment");
            }
            catch (InvalidOperationException) { changedKeyRejected = true; }
            Add(lines, "Повтор с тем же ключом и изменёнными суммами запрещён", changedKeyRejected);

            var simpleRefund = RefundRepository.CreateRefund(cashier, ordinaryOrder, 10m, "Card", "fc-simple-refund", "Smoke");
            var simpleRefundId = ReadOperationId(connection, "fiscal:refund:fc-simple-refund");
            var simpleRefundSnapshot = ReadSnapshot(connection, simpleRefundId);
            Add(lines, "Обычный возврат снимком связан с RefundId и исходной оплатой", simpleRefund.RefundId > 0 &&
                simpleRefundSnapshot.RefundId == simpleRefund.RefundId && simpleRefundSnapshot.SourcePayments.Single().PaymentId == ordinaryPayment.PaymentId &&
                simpleRefundSnapshot.Refunds.Single().Method == "Card" && simpleRefundSnapshot.ShiftId == shift1);

            var mixedRefund = RefundRepository.CreateItemRefund(cashier, mixedOrder,
                new[] { new RefundItemRequest(itemA, 1) }, "Mixed", "fc-mixed-refund", "Item refund", new[]
                {
                    new RefundSplitEntry("Cash", 200m), new RefundSplitEntry("Card", 88m)
                });
            var mixedRefundId = ReadOperationId(connection, "fiscal:refund:fc-mixed-refund");
            var mixedRefundSnapshot = ReadSnapshot(connection, mixedRefundId);
            Add(lines, "Смешанный возврат фиксирует RefundSplits, позицию, количество, скидку и модификатор",
                mixedRefund.Amount == 288m && mixedRefundSnapshot.ReturnItems.Single().OrderItemId == itemA &&
                mixedRefundSnapshot.ReturnItems.Single().RefundedQuantity == 1 && mixedRefundSnapshot.ReturnItems.Single().RefundAmount == 288m &&
                mixedRefundSnapshot.ReturnItems.Single().DiscountAmount == 32m &&
                mixedRefundSnapshot.ReturnItems.Single().Modifiers.Single().Name == "Extra sauce" &&
                mixedRefundSnapshot.Refunds.Sum(x => x.Amount) == 288m && mixedRefundSnapshot.SourcePayments.Count == 2);

            provider.Scenario = MockFiscalScenario.CreatedButResponseLost;
            var lostOrder = InsertOrder(connection, guestId, "FC-LOST", 40m, 40m, 0m, 0m, "Pickup", now);
            var sendsBeforeLost = provider.SendCount;
            PaymentRepository.RegisterPayment(cashier, lostOrder, "Card", 40m, "fc-lost-response");
            var lostId = ReadOperationId(connection, "fiscal:payment:fc-lost-response");
            var lostAsUnknown = ReadStatus(connection, lostId) == "Unknown";
            var sendsAfterLost = provider.SendCount;
            var blockedDuringUnknown = false;
            var refundBlockedDuringUnknown = false;
            var unknownBlockedOrder = InsertOrder(connection, guestId, "FC-UNKNOWN-BLOCK", 5m, 5m, 0m, 0m, "Pickup", now);
            var paymentsBeforeUnknownBlock = ReadLong(connection, "SELECT COUNT(*) FROM Payments");
            var refundsBeforeUnknownBlock = ReadLong(connection, "SELECT COUNT(*) FROM Refunds");
            var operationsBeforeUnknownBlock = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations");
            try { PaymentRepository.RegisterPayment(cashier, unknownBlockedOrder, "Card", 5m, "fc-unknown-block"); }
            catch (InvalidOperationException ex) { blockedDuringUnknown = ex.Message.Contains("неизвестным результатом", StringComparison.OrdinalIgnoreCase); }
            try { RefundRepository.CreateRefund(cashier, unknownBlockedOrder, 1m, "Card", "fc-unknown-refund-block", "Unknown blocked"); }
            catch (InvalidOperationException ex) { refundBlockedDuringUnknown = ex.Message.Contains("неизвестным результатом", StringComparison.OrdinalIgnoreCase); }
            provider.Scenario = MockFiscalScenario.Confirmed;
            FiscalOperationCoordinator.RecoverUnknownOperations();
            Add(lines, "Потерянный ответ после создания документа восстанавливается сверкой без resend",
                lostAsUnknown && ReadStatus(connection, lostId) == "Confirmed" && provider.SendCount == sendsAfterLost &&
                provider.SendCount == sendsBeforeLost + 1 && ReadLong(connection,
                    "SELECT COUNT(*) FROM FiscalDocuments WHERE FiscalOperationId=$id", lostId) == 1);
            Add(lines, "Unknown блокирует новую оплату до сверки и не создаёт записей",
                blockedDuringUnknown && ReadLong(connection, "SELECT COUNT(*) FROM Payments") == paymentsBeforeUnknownBlock &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == operationsBeforeUnknownBlock &&
                ReadText(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", unknownBlockedOrder) == "Unpaid");
            Add(lines, "Unknown блокирует новый возврат без финансовых или фискальных записей",
                refundBlockedDuringUnknown && ReadLong(connection, "SELECT COUNT(*) FROM Refunds") == refundsBeforeUnknownBlock &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == operationsBeforeUnknownBlock);

            provider.Scenario = MockFiscalScenario.UnknownWithoutDocument;
            var interruptedOrder = InsertOrder(connection, guestId, "FC-INTERRUPTED", 50m, 50m, 0m, 0m, "Pickup", now);
            var sendsBeforeInterrupted = provider.SendCount;
            PaymentRepository.RegisterPayment(cashier, interruptedOrder, "Card", 50m, "fc-interrupted");
            var interruptedId = ReadOperationId(connection, "fiscal:payment:fc-interrupted");
            ExecId(connection, "UPDATE FiscalOperations SET Status='Sending' WHERE Id=$id", interruptedId);
            ExecIdText(connection, @"INSERT INTO FiscalOperationAttempts(FiscalOperationId,AttemptNumber,SnapshotHash,StatusBefore,StatusAfter,StartedAt,RequestPayload)
SELECT Id,2,SnapshotHash,'Unknown','Sending',$now,SnapshotPayload FROM FiscalOperations WHERE Id=$id", interruptedId,
                DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
            FiscalRepository.RecoverAtStartup();
            var restartBecameUnknown = ReadStatus(connection, interruptedId) == "Unknown";
            var unfinishedRecorded = ReadLong(connection,
                "SELECT COUNT(*) FROM FiscalOperationAttempts WHERE FiscalOperationId=$id AND AttemptNumber=2 AND FinishedAt IS NOT NULL AND StatusAfter='Unknown'", interruptedId) == 1;
            FiscalOperationCoordinator.RecoverUnknownOperations();
            Add(lines, "Перезапуск при Sending фиксирует Unknown и не отправляет повторно",
                restartBecameUnknown && unfinishedRecorded && provider.SendCount == sendsBeforeInterrupted + 1);
            Add(lines, "Unknown без достоверного результата переходит в ManualReview без повтора",
                ReadStatus(connection, interruptedId) == "ManualReview" && provider.SendCount == sendsBeforeInterrupted + 1);
            var blockedDuringManualReview = false;
            var refundBlockedDuringManualReview = false;
            var reviewBlockedOrder = InsertOrder(connection, guestId, "FC-MANUAL-REVIEW-BLOCK", 5m, 5m, 0m, 0m, "Pickup", now);
            var paymentsBeforeManualReviewBlock = ReadLong(connection, "SELECT COUNT(*) FROM Payments");
            var refundsBeforeManualReviewBlock = ReadLong(connection, "SELECT COUNT(*) FROM Refunds");
            var operationsBeforeManualReviewBlock = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations");
            try { PaymentRepository.RegisterPayment(cashier, reviewBlockedOrder, "Card", 5m, "fc-manual-review-block"); }
            catch (InvalidOperationException ex) { blockedDuringManualReview = ex.Message.Contains("ручной проверки", StringComparison.OrdinalIgnoreCase); }
            try { RefundRepository.CreateRefund(cashier, reviewBlockedOrder, 1m, "Card", "fc-manual-review-refund-block", "Manual review blocked"); }
            catch (InvalidOperationException ex) { refundBlockedDuringManualReview = ex.Message.Contains("ручной проверки", StringComparison.OrdinalIgnoreCase); }
            Add(lines, "ManualReview блокирует новые оплаты без изменения заказа", blockedDuringManualReview &&
                ReadLong(connection, "SELECT COUNT(*) FROM Payments") == paymentsBeforeManualReviewBlock &&
                ReadText(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", reviewBlockedOrder) == "Unpaid");
            Add(lines, "ManualReview блокирует новые возвраты без записей",
                refundBlockedDuringManualReview && ReadLong(connection, "SELECT COUNT(*) FROM Refunds") == refundsBeforeManualReviewBlock &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == operationsBeforeManualReviewBlock &&
                ReadText(connection, "SELECT PaymentStatus FROM Orders WHERE Id=$id", reviewBlockedOrder) == "Unpaid");
            FiscalRepository.ManuallyConfirm(admin, interruptedId, "Smoke сверка", "FD-INTERRUPTED-TEST",
                "FP-INTERRUPTED-TEST", "RCPT-INTERRUPTED-TEST", 50m, "Card", shift1.ToString(CultureInfo.InvariantCulture),
                "Разблокировка тестовой операции", "Smoke");

            provider.Scenario = MockFiscalScenario.RejectedBeforeCreation;
            var rejectedOrder = InsertOrder(connection, guestId, "FC-REJECTED", 30m, 30m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, rejectedOrder, "Card", 30m, "fc-rejected");
            var rejectedId = ReadOperationId(connection, "fiscal:payment:fc-rejected");
            var rejectedNoDocument = ReadStatus(connection, rejectedId) == "Rejected" && ReadLong(connection,
                "SELECT COUNT(*) FROM FiscalDocuments WHERE FiscalOperationId=$id", rejectedId) == 0;
            provider.Scenario = MockFiscalScenario.Confirmed;
            FiscalOperationCoordinator.RetryAfterVerifiedNoDocument(rejectedId);
            Add(lines, "Однозначный отказ без документа разрешает retry с прежним ключом и новой попыткой",
                rejectedNoDocument && ReadStatus(connection, rejectedId) == "Confirmed" &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperationAttempts WHERE FiscalOperationId=$id", rejectedId) == 2 &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations WHERE FiscalOperationKey='fiscal:payment:fc-rejected'") == 1);

            var immutableSnapshotRejected = false;
            try { ExecId(connection, "UPDATE FiscalOperations SET SnapshotPayload=SnapshotPayload||'x' WHERE Id=$id", ordinaryId); }
            catch (SqliteException) { immutableSnapshotRejected = true; }
            Add(lines, "Триггер запрещает изменение сохранённого снимка", immutableSnapshotRejected);
            var immutableDocumentRejected = false;
            try { ExecId(connection, "UPDATE FiscalDocuments SET FiscalDocumentNumber='REAL-FD' WHERE FiscalOperationId=$id", ordinaryId); }
            catch (SqliteException) { immutableDocumentRejected = true; }
            Add(lines, "Триггер запрещает изменение подтверждённого документа", immutableDocumentRejected);

            provider.Scenario = MockFiscalScenario.DelayedConfirmed;
            provider.DelayMilliseconds = 600;
            var concurrentOrder = InsertOrder(connection, guestId, "FC-CONCURRENT", 60m, 60m, 0m, 0m, "Pickup", now);
            var sendCountBeforeConcurrent = provider.SendCount;
            var concurrentPayment = Task.Run(() => PaymentRepository.RegisterPayment(cashier, concurrentOrder, "Card", 60m, "fc-concurrent"));
            var concurrentId = WaitForOperation(connection, "fiscal:payment:fc-concurrent", TimeSpan.FromSeconds(10));
            var concurrentStarted = concurrentId > 0 && ReadStatus(connection, concurrentId) == "Sending";
            if (concurrentStarted) FiscalOperationCoordinator.ProcessCreatedOperation(concurrentId);
            concurrentPayment.GetAwaiter().GetResult();
            provider.DelayMilliseconds = 0;
            Add(lines, "Параллельная обработка одного ключа создаёт ровно одну отправку",
                concurrentStarted && provider.SendCount == sendCountBeforeConcurrent + 1 && ReadStatus(connection, concurrentId) == "Confirmed");

            provider.Scenario = MockFiscalScenario.UnknownWithoutDocument;
            var manualOrder = InsertOrder(connection, guestId, "FC-MANUAL", 20m, 20m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, manualOrder, "Card", 20m, "fc-manual-confirm");
            var manualId = ReadOperationId(connection, "fiscal:payment:fc-manual-confirm");
            FiscalRepository.ManuallyConfirm(admin, manualId, "Сверка с внешним журналом", "FD-MANUAL-TEST",
                "FP-MANUAL-TEST", "RCPT-MANUAL-TEST", 20m, "Card", shift1.ToString(CultureInfo.InvariantCulture),
                "Проверено администратором", "ManualReview");
            Add(lines, "Ручное подтверждение хранит отдельный статус и аудит администратора",
                ReadStatus(connection, manualId) == "ManuallyConfirmed" &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalManualConfirmations WHERE FiscalOperationId=$id AND AdministratorUserId=$user AND Basis='Сверка с внешним журналом'", manualId, adminId) == 1 &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalDocuments WHERE FiscalOperationId=$id AND Status='ManuallyConfirmed' AND IsTestDocument=0", manualId) == 1);

            provider.Scenario = MockFiscalScenario.Confirmed;
            var oldOrder = InsertOrder(connection, guestId, "FC-OLD-ORDER", 100m, 100m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, oldOrder, "Card", 100m, "fc-old-order-payment");
            var oldPaymentShift = shift1;
            var closingPreview = StaffShiftRepository.GetShiftCloseSummary(admin, shift1);
            StaffShiftRepository.CloseShift(admin, closingPreview.ExpectedCash, closingPreview);
            var shift2 = OpenShift(admin, cookId, 20m, false);
            provider.Scenario = MockFiscalScenario.Confirmed;
            RefundRepository.CreateRefund(cashier, oldOrder, 10m, "Card", "fc-old-order-refund", "Old order");
            var oldRefundId = ReadOperationId(connection, "fiscal:refund:fc-old-order-refund");
            var oldRefundSnapshot = ReadSnapshot(connection, oldRefundId);
            Add(lines, "Возврат старого заказа связан с исходной оплатой и текущей сменой",
                oldRefundSnapshot.ShiftId == shift2 && oldRefundSnapshot.SourcePayments.Single().ShiftId == oldPaymentShift &&
                ReadLong(connection, "SELECT ShiftId FROM Refunds WHERE RefundKey='fc-old-order-refund'") == shift2);

            var expiredOrder = InsertOrder(connection, guestId, "FC-EXPIRED", 100m, 100m, 0m, 0m, "Pickup", now);
            var countBeforeExpired = ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations");
            ExecIdText(connection, "UPDATE Shifts SET ExpiresAt=$at WHERE Id=$id", shift2,
                DateTimeOffset.Now.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture));
            var paymentBlocked = false;
            try { PaymentRepository.RegisterPayment(cashier, expiredOrder, "Card", 100m, "fc-expired-payment"); }
            catch (InvalidOperationException) { paymentBlocked = true; }
            var refundBlocked = false;
            try { RefundRepository.CreateRefund(cashier, oldOrder, 10m, "Card", "fc-expired-refund", "Expired shift"); }
            catch (InvalidOperationException) { refundBlocked = true; }
            Add(lines, "Просроченная общая смена блокирует новые платежи и возвраты без фискальных записей",
                paymentBlocked && refundBlocked && ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations") == countBeforeExpired);

            var pendingForClose = new List<string>();
            using (var pending = connection.CreateCommand())
            {
                pending.CommandText = @"SELECT Id,FiscalOperationKey,OperationType,Status FROM FiscalOperations
 WHERE ShiftId=$shift AND Status IN ('Created','Sending','AwaitingResult','Unknown','ManualReview') ORDER BY Id";
                pending.Parameters.AddWithValue("$shift", shift2);
                using var pendingReader = pending.ExecuteReader();
                while (pendingReader.Read())
                    pendingForClose.Add(pendingReader.GetInt64(0).ToString(CultureInfo.InvariantCulture) + ":" +
                        pendingReader.GetString(1) + "/" + pendingReader.GetString(2) + "/" + pendingReader.GetString(3));
            }
            if (pendingForClose.Count > 0)
                lines.Add("DEBUG pending shift2: " + string.Join("; ", pendingForClose));

            var expiredPreview = StaffShiftRepository.GetShiftCloseSummary(admin, shift2);
            StaffShiftRepository.CloseShift(admin, expiredPreview.ExpectedCash, expiredPreview);
            var hashTestShift = OpenShift(admin, cookId, 20m, false);
            provider.Scenario = MockFiscalScenario.UnknownWithoutDocument;
            var hashOrder = InsertOrder(connection, guestId, "FC-HASH-MISMATCH", 25m, 25m, 0m, 0m, "Pickup", now);
            PaymentRepository.RegisterPayment(cashier, hashOrder, "Card", 25m, "fc-hash-mismatch");
            var hashId = ReadOperationId(connection, "fiscal:payment:fc-hash-mismatch");
            var checksBeforeMismatch = provider.CheckCount;
            Exec(connection, "DROP TRIGGER TR_FiscalOperations_ImmutableSnapshot");
            ExecId(connection, "UPDATE FiscalOperations SET SnapshotPayload=SnapshotPayload||' ' WHERE Id=$id", hashId);
            Exec(connection, @"CREATE TRIGGER TR_FiscalOperations_ImmutableSnapshot
BEFORE UPDATE OF SnapshotPayload,SnapshotHash,IsImmutable ON FiscalOperations
WHEN OLD.IsImmutable=1 AND (NEW.SnapshotPayload<>OLD.SnapshotPayload OR NEW.SnapshotHash<>OLD.SnapshotHash OR NEW.IsImmutable<>OLD.IsImmutable)
BEGIN SELECT RAISE(ABORT,'Fiscal operation snapshots are immutable.'); END");
            FiscalOperationCoordinator.RecoverUnknownOperations();
            Add(lines, "Хеш-несовпадение блокирует проверку/отправку и переводит операцию в ManualReview",
                ReadStatus(connection, hashId) == "ManualReview" && provider.CheckCount == checksBeforeMismatch);

            Add(lines, "Успешный Mock-документ маркирован тестовым и никогда не назван реальным чеком",
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalDocuments WHERE FiscalOperationId=$id AND IsTestDocument=1 AND FiscalDocumentNumber LIKE 'MOCK-TEST-FD-%'", ordinaryId) == 1 &&
                FiscalRepository.GetUserStatusText(ordinaryKey).Contains("не реальный фискальный чек", StringComparison.OrdinalIgnoreCase) &&
                !FiscalRepository.GetUserStatusText(ordinaryKey).Contains("реальной ККТ", StringComparison.OrdinalIgnoreCase));
            Add(lines, "Повторное выполнение одного финансового ключа не создаёт дубликаты операций",
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperations WHERE FiscalOperationKey=$key", mixedKey) == 1 &&
                ReadLong(connection, "SELECT COUNT(*) FROM FiscalOperationPayments fp JOIN FiscalOperations f ON f.Id=fp.FiscalOperationId WHERE f.FiscalOperationKey=$key", mixedKey) == 2);

            var hashTestPreview = StaffShiftRepository.GetShiftCloseSummary(admin, hashTestShift);
            StaffShiftRepository.CloseShift(admin, hashTestPreview.ExpectedCash, hashTestPreview);
            return new FiscalCoreSmokeTestResult(lines.All(x => x.StartsWith("PASS", StringComparison.Ordinal)), string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            lines.Add("FAIL: Необработанная ошибка: " + ex);
            return new FiscalCoreSmokeTestResult(false, string.Join(Environment.NewLine, lines));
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

    private static long OpenShift(AppUser admin, long cookId, decimal cash, bool zeroConfirmed)
    {
        StaffShiftRepository.OpenShift(admin, cookId, cash, zeroConfirmed);
        return StaffShiftRepository.GetOpenShiftId() ?? throw new InvalidOperationException("Shift did not open.");
    }

    private static long InsertUser(SqliteConnection connection, string name, string login, string role,
        string salt, string hash, string createdAt)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt)
VALUES($name,$login,$role,$salt,$hash,1,$created); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$name", name); command.Parameters.AddWithValue("$login", login);
        command.Parameters.AddWithValue("$role", role); command.Parameters.AddWithValue("$salt", salt);
        command.Parameters.AddWithValue("$hash", hash); command.Parameters.AddWithValue("$created", createdAt);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long ReadLong(SqliteConnection connection, string sql, long id, long userId)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$user", userId);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long InsertGuest(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Guests(FullName,Phone,BirthDate) VALUES('Fiscal Core Guest','+79990001001','1990-01-01'); SELECT last_insert_rowid();";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long InsertOrder(SqliteConnection connection, long guestId, string number, decimal total,
        decimal subtotal, decimal discount, decimal delivery, string pickupType, string createdAt)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"INSERT INTO Orders(OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,
CookingStatus,HandoverStatus,PaymentStatus,CreatedAt,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
TotalAmount,DeliveryFee,Comment)
VALUES($number,$guest,'Fiscal Core Guest','+79990001001',$pickup,'2026-12-14','12:00','InProgress','NotIssued','Unpaid',
$created,$subtotal,$discount,$percent,'Smoke discount',$total,$delivery,'Fiscal smoke'); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$number", number); command.Parameters.AddWithValue("$guest", guestId);
        command.Parameters.AddWithValue("$pickup", pickupType); command.Parameters.AddWithValue("$created", createdAt);
        command.Parameters.AddWithValue("$subtotal", Money(subtotal)); command.Parameters.AddWithValue("$discount", Money(discount));
        command.Parameters.AddWithValue("$percent", subtotal == 0m ? "0" : Money(discount / subtotal * 100m));
        command.Parameters.AddWithValue("$total", Money(total)); command.Parameters.AddWithValue("$delivery", Money(delivery));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static (long DishA, long DishB, long Modifier) InsertMenu(SqliteConnection connection)
    {
        using var category = connection.CreateCommand();
        category.CommandText = "INSERT INTO MenuCategories(Name) VALUES('Fiscal Smoke'); SELECT last_insert_rowid();";
        var categoryId = Convert.ToInt64(category.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var dishA = connection.CreateCommand();
        dishA.CommandText = "INSERT INTO MenuDishes(CategoryId,Name,Price) VALUES($category,'Tempura','300.00'); SELECT last_insert_rowid();";
        dishA.Parameters.AddWithValue("$category", categoryId);
        var dishAId = Convert.ToInt64(dishA.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var dishB = connection.CreateCommand();
        dishB.CommandText = "INSERT INTO MenuDishes(CategoryId,Name,Price) VALUES($category,'Rice','180.00'); SELECT last_insert_rowid();";
        dishB.Parameters.AddWithValue("$category", categoryId);
        var dishBId = Convert.ToInt64(dishB.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var modifier = connection.CreateCommand();
        modifier.CommandText = "INSERT INTO Modifiers(Name,Price) VALUES('Extra sauce','20.00'); SELECT last_insert_rowid();";
        var modifierId = Convert.ToInt64(modifier.ExecuteScalar(), CultureInfo.InvariantCulture);
        return (dishAId, dishBId, modifierId);
    }

    private static long InsertOrderItem(SqliteConnection connection, long orderId, long dishId, string name,
        decimal basePrice, decimal modifierPrice, int quantity, decimal lineTotal, long? modifierId)
    {
        using var item = connection.CreateCommand();
        item.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,Quantity,ModifiersTotal,LineTotal)
VALUES($order,$dish,$name,$base,'',$quantity,$mods,$line); SELECT last_insert_rowid();";
        item.Parameters.AddWithValue("$order", orderId); item.Parameters.AddWithValue("$dish", dishId);
        item.Parameters.AddWithValue("$name", name); item.Parameters.AddWithValue("$base", Money(basePrice));
        item.Parameters.AddWithValue("$quantity", quantity); item.Parameters.AddWithValue("$mods", Money(modifierPrice));
        item.Parameters.AddWithValue("$line", Money(lineTotal));
        var itemId = Convert.ToInt64(item.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (modifierId.HasValue)
        {
            using var modifier = connection.CreateCommand();
            modifier.CommandText = "INSERT INTO OrderItemModifiers(OrderItemId,ModifierId,ModifierName,Price) VALUES($item,$modifier,'Extra sauce',$price)";
            modifier.Parameters.AddWithValue("$item", itemId); modifier.Parameters.AddWithValue("$modifier", modifierId.Value);
            modifier.Parameters.AddWithValue("$price", Money(modifierPrice)); modifier.ExecuteNonQuery();
        }
        return itemId;
    }

    private static long ReadOperationId(SqliteConnection connection, string key) =>
        ReadLong(connection, "SELECT Id FROM FiscalOperations WHERE FiscalOperationKey=$key", key);

    private static string ReadStatus(SqliteConnection connection, long id) =>
        Convert.ToString(ReadScalar(connection, "SELECT Status FROM FiscalOperations WHERE Id=$id", id), CultureInfo.InvariantCulture) ?? string.Empty;

    private static FiscalDocumentSnapshot ReadSnapshot(SqliteConnection connection, long id)
    {
        var payload = Convert.ToString(ReadScalar(connection, "SELECT SnapshotPayload FROM FiscalOperations WHERE Id=$id", id), CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException("Fiscal snapshot missing.");
        return JsonSerializer.Deserialize<FiscalDocumentSnapshot>(payload,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Fiscal snapshot could not be deserialized.");
    }

    private static long WaitForOperation(SqliteConnection connection, string key, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id,Status FROM FiscalOperations WHERE FiscalOperationKey=$key";
            command.Parameters.AddWithValue("$key", key);
            using var reader = command.ExecuteReader();
            if (reader.Read() && reader.GetString(1) == "Sending") return reader.GetInt64(0);
            Thread.Sleep(10);
        }
        return 0;
    }

    private static long ReadLong(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long ReadLong(SqliteConnection connection, string sql, long id)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static long ReadLong(SqliteConnection connection, string sql, string key)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$key", key);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static object? ReadScalar(SqliteConnection connection, string sql, long id)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar();
    }

    private static string ReadText(SqliteConnection connection, string sql, long id) =>
        Convert.ToString(ReadScalar(connection, sql, id), CultureInfo.InvariantCulture) ?? string.Empty;

    private static void ExecId(SqliteConnection connection, string sql, long id)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static void ExecIdText(SqliteConnection connection, string sql, long id, string text)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        if (sql.Contains("$at", StringComparison.Ordinal)) command.Parameters.AddWithValue("$at", text ?? string.Empty);
        if (sql.Contains("$now", StringComparison.Ordinal)) command.Parameters.AddWithValue("$now", text ?? string.Empty);
        if (sql.Contains("$payload", StringComparison.Ordinal)) command.Parameters.AddWithValue("$payload", text ?? string.Empty);
        command.ExecuteNonQuery();
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static void Add(List<string> lines, string name, bool pass) => lines.Add($"{(pass ? "PASS" : "FAIL")}: {name}");
}
