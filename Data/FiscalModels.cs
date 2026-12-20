using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public enum FiscalProviderResultKind
{
    Confirmed,
    Rejected,
    Unknown
}

public sealed record FiscalDocumentResult(string? FiscalDocumentNumber, string? FiscalSign,
    string? ReceiptNumber, string? ShiftNumber, string? RegisteredAt,
    string? DocumentData = null, bool IsTestDocument = false);

public sealed record FiscalProviderResult(FiscalProviderResultKind Kind, string? ErrorCode = null,
    string? ErrorMessage = null, FiscalDocumentResult? Document = null,
    bool DefinitelyNotCreated = false, string? ResponsePayload = null);

public enum FiscalProviderCheckKind
{
    Confirmed,
    DefinitelyNotCreated,
    Unknown
}

public sealed record FiscalProviderCheckResult(FiscalProviderCheckKind Kind,
    FiscalDocumentResult? Document = null, string? ErrorCode = null,
    string? ErrorMessage = null, string? ResponsePayload = null);

public interface IFiscalProvider
{
    string ProviderName { get; }
    bool IsTestProvider { get; }
    bool IsAvailable { get; }
    FiscalProviderResult Send(FiscalOperationSnapshot snapshot);
    FiscalProviderCheckResult CheckResult(string operationKey, string snapshotHash);
}

public interface IFiscalShiftProvider
{
    void EnsureShiftOpen(long internalShiftId);
    void CloseShift(long internalShiftId);
}

public sealed record FiscalOperationSnapshot(string OperationKey, string OperationType, long OrderId,
    long? PaymentId, long? RefundId, long? ShiftId, long UserId, decimal Amount,
    IReadOnlyList<FiscalPaymentPartSnapshot> Payments, IReadOnlyList<FiscalRefundPartSnapshot> Refunds,
    string PayloadJson, DateTimeOffset CreatedAt, FiscalDocumentSnapshot? Document = null,
    bool IsTestProvider = true);

public sealed record FiscalPaymentPartSnapshot(string Method, decimal Amount, decimal CashReceived,
    decimal CashApplied, decimal Change, long PaymentId = 0, DateTimeOffset? CreatedAt = null);
public sealed record FiscalRefundPartSnapshot(string Method, decimal Amount);

public sealed record FiscalOperationRow(long Id, string FiscalOperationKey, string RootOperationKey,
    string OperationType, int Version, long? SupersedesOperationId, long? SupersededByOperationId,
    long? OrderId, long? PaymentId, long? RefundId, long? ShiftId, long CreatedByUserId,
    decimal Amount, string SnapshotPayload, string SnapshotHash, string Status,
    string? ErrorCode, string? ErrorMessage, DateTimeOffset CreatedAt);

public static class FiscalRepository
{
    public static string ComputeSnapshotHash(string payload)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static long CreatePaymentOperation(SqliteConnection connection, SqliteTransaction? transaction,
        AppUser actor, long orderId, long? shiftId, string batchKey,
        IReadOnlyList<PaymentPart> parts, IReadOnlyList<long> paymentIds, decimal amount)
    {
        var operationKey = "fiscal:payment:" + batchKey;
        // Любые деньги, полученные до фактической выдачи товара, являются предоплатой.
        var operationType = "PaymentPrepayment";
        var snapshot = FiscalSnapshotBuilder.BuildPayment(connection, transaction, actor, orderId,
            shiftId, operationType, paymentIds, amount);
        var payload = snapshot.Payload;
        var hash = snapshot.Hash;
        var now = Stamp(snapshot.Document.OperationAt);

        using var financial = connection.CreateCommand();
        financial.Transaction = transaction;
        financial.CommandText = @"INSERT INTO FinancialOperations(OperationKey,BatchKey,OperationType,OrderId,ShiftId,CreatedByUserId,Amount,Status,CreatedAt)
VALUES($key,$batch,$type,$order,$shift,$user,$amount,'FiscalPending',$created); SELECT last_insert_rowid();";
        financial.Parameters.AddWithValue("$key", operationKey);
        financial.Parameters.AddWithValue("$batch", batchKey);
        financial.Parameters.AddWithValue("$type", operationType);
        financial.Parameters.AddWithValue("$order", orderId);
        financial.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
        financial.Parameters.AddWithValue("$user", actor.Id);
        financial.Parameters.AddWithValue("$amount", Money(amount));
        financial.Parameters.AddWithValue("$created", now);
        financial.ExecuteScalar();

        using var fiscal = connection.CreateCommand();
        fiscal.Transaction = transaction;
        fiscal.CommandText = @"INSERT INTO FiscalOperations(FiscalOperationKey,RootOperationKey,OperationType,Version,OrderId,PaymentId,BatchKey,ShiftId,
CreatedByUserId,Amount,SnapshotPayload,SnapshotHash,Status,CreatedAt)
VALUES($key,$root,$operationType,1,$order,$payment,$batch,$shift,$user,$amount,$payload,$hash,'Created',$created); SELECT last_insert_rowid();";
        fiscal.Parameters.AddWithValue("$key", operationKey);
        fiscal.Parameters.AddWithValue("$root", operationKey);
        fiscal.Parameters.AddWithValue("$order", orderId);
        fiscal.Parameters.AddWithValue("$operationType", operationType);
        fiscal.Parameters.AddWithValue("$payment", paymentIds.Count == 1 ? paymentIds[0] : DBNull.Value);
        fiscal.Parameters.AddWithValue("$batch", batchKey);
        fiscal.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
        fiscal.Parameters.AddWithValue("$user", actor.Id);
        fiscal.Parameters.AddWithValue("$amount", Money(amount));
        fiscal.Parameters.AddWithValue("$payload", payload);
        fiscal.Parameters.AddWithValue("$hash", hash);
        fiscal.Parameters.AddWithValue("$created", now);
        var fiscalId = Convert.ToInt64(fiscal.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);

        foreach (var paymentId in paymentIds)
        {
            using var link = connection.CreateCommand();
            link.Transaction = transaction;
            link.CommandText = "INSERT INTO FiscalOperationPayments(FiscalOperationId,PaymentId) VALUES($operation,$payment)";
            link.Parameters.AddWithValue("$operation", fiscalId);
            link.Parameters.AddWithValue("$payment", paymentId);
            link.ExecuteNonQuery();
        }
        return fiscalId;
    }

    public static long CreateBalanceOperation(AppUser actor, long orderId)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        var key = "fiscal:balance:" + orderId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var existing = connection.CreateCommand())
        {
            existing.CommandText = "SELECT Id FROM FiscalOperations WHERE FiscalOperationKey=$key";
            existing.Parameters.AddWithValue("$key", key);
            var value = existing.ExecuteScalar();
            if (value is not null && value != DBNull.Value)
                return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        FiscalOperationCoordinator.EnsureReadyForFinancialOperation();
        using var transaction = connection.BeginTransaction(deferred: false);
        var shiftId = StaffShiftRepository.GetFinancialShiftId(connection, transaction);
        var id = CreateBalanceOperation(connection, transaction, actor, orderId, shiftId,
            Array.Empty<long>(), "handover:" + orderId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        transaction.Commit();
        return id;
    }

    public static long CreateBalanceOperation(SqliteConnection connection, SqliteTransaction? transaction,
        AppUser actor, long orderId, long? shiftId, IReadOnlyList<long> finalPaymentIds, string batchKey)
    {
        const string operationPrefix = "fiscal:balance:";
        var key = operationPrefix + orderId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT Id FROM FiscalOperations WHERE FiscalOperationKey=$key";
            existing.Parameters.AddWithValue("$key", key);
            var value = existing.ExecuteScalar();
            if (value is not null && value != DBNull.Value)
            {
                if (finalPaymentIds.Count > 0)
                    throw new InvalidOperationException("Окончательный расчёт по заказу уже создан. Сначала разрешите его фискальный статус.");
                return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        var snapshot = FiscalSnapshotBuilder.BuildBalance(connection, transaction, actor, orderId, shiftId, finalPaymentIds);
        var payload = snapshot.Payload;
        var hash = snapshot.Hash;
        var now = Stamp(snapshot.Document.OperationAt);

        using (var financial = connection.CreateCommand())
        {
            financial.Transaction = transaction;
            financial.CommandText = @"INSERT INTO FinancialOperations(OperationKey,BatchKey,OperationType,OrderId,ShiftId,CreatedByUserId,Amount,Status,CreatedAt)
VALUES($key,$batch,'PaymentBalance',$order,$shift,$user,$amount,'FiscalPending',$created)";
            financial.Parameters.AddWithValue("$key", key);
            financial.Parameters.AddWithValue("$batch", batchKey);
            financial.Parameters.AddWithValue("$order", orderId);
            financial.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
            financial.Parameters.AddWithValue("$user", actor.Id);
            financial.Parameters.AddWithValue("$amount", Money(snapshot.Document.Amount));
            financial.Parameters.AddWithValue("$created", now);
            financial.ExecuteNonQuery();
        }

        using var fiscal = connection.CreateCommand();
        fiscal.Transaction = transaction;
        fiscal.CommandText = @"INSERT INTO FiscalOperations(FiscalOperationKey,RootOperationKey,OperationType,Version,OrderId,PaymentId,RefundId,BatchKey,ShiftId,
CreatedByUserId,Amount,SnapshotPayload,SnapshotHash,Status,CreatedAt)
VALUES($key,$root,'PaymentBalance',1,$order,$payment,NULL,$batch,$shift,$user,$amount,$payload,$hash,'Created',$created);
SELECT last_insert_rowid();";
        fiscal.Parameters.AddWithValue("$key", key);
        fiscal.Parameters.AddWithValue("$root", key);
        fiscal.Parameters.AddWithValue("$order", orderId);
        fiscal.Parameters.AddWithValue("$payment", finalPaymentIds.Count == 1 ? finalPaymentIds[0] : DBNull.Value);
        fiscal.Parameters.AddWithValue("$batch", batchKey);
        fiscal.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
        fiscal.Parameters.AddWithValue("$user", actor.Id);
        fiscal.Parameters.AddWithValue("$amount", Money(snapshot.Document.Amount));
        fiscal.Parameters.AddWithValue("$payload", payload);
        fiscal.Parameters.AddWithValue("$hash", hash);
        fiscal.Parameters.AddWithValue("$created", now);
        var id = Convert.ToInt64(fiscal.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);

        foreach (var paymentId in finalPaymentIds)
        {
            using var link = connection.CreateCommand();
            link.Transaction = transaction;
            link.CommandText = "INSERT INTO FiscalOperationPayments(FiscalOperationId,PaymentId) VALUES($operation,$payment)";
            link.Parameters.AddWithValue("$operation", id);
            link.Parameters.AddWithValue("$payment", paymentId);
            link.ExecuteNonQuery();
        }
        return id;
    }

    public static string? GetOperationStatusByKey(string operationKey)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status FROM FiscalOperations WHERE FiscalOperationKey=$key";
        command.Parameters.AddWithValue("$key", operationKey);
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string? GetOperationStatus(long operationId)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status FROM FiscalOperations WHERE Id=$id";
        command.Parameters.AddWithValue("$id", operationId);
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static long CreateRefundOperation(SqliteConnection connection, SqliteTransaction? transaction,
        AppUser actor, long orderId, long refundId, long? shiftId, string refundKey,
        decimal amount, string method, IReadOnlyList<RefundSplitEntry> splits)
    {
        var operationKey = "fiscal:refund:" + refundKey;
        var snapshot = FiscalSnapshotBuilder.BuildRefund(connection, transaction, actor, orderId,
            refundId, shiftId, amount, method, splits);
        var operationType = method == "Mixed" ? "MixedRefund" : "Refund";
        var payload = snapshot.Payload;
        var hash = snapshot.Hash;
        var now = Stamp(snapshot.Document.OperationAt);

        using var financial = connection.CreateCommand();
        financial.Transaction = transaction;
        financial.CommandText = @"INSERT INTO FinancialOperations(OperationKey,BatchKey,OperationType,OrderId,ShiftId,CreatedByUserId,Amount,Status,CreatedAt)
VALUES($key,$key,$type,$order,$shift,$user,$amount,'FiscalPending',$created); SELECT last_insert_rowid();";
        financial.Parameters.AddWithValue("$key", operationKey);
        financial.Parameters.AddWithValue("$type", operationType);
        financial.Parameters.AddWithValue("$order", orderId);
        financial.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
        financial.Parameters.AddWithValue("$user", actor.Id);
        financial.Parameters.AddWithValue("$amount", Money(amount));
        financial.Parameters.AddWithValue("$created", now);
        financial.ExecuteScalar();

        using var fiscal = connection.CreateCommand();
        fiscal.Transaction = transaction;
        fiscal.CommandText = @"INSERT INTO FiscalOperations(FiscalOperationKey,RootOperationKey,OperationType,Version,OrderId,PaymentId,RefundId,BatchKey,ShiftId,
CreatedByUserId,Amount,SnapshotPayload,SnapshotHash,Status,CreatedAt)
VALUES($key,$root,$operation,1,$order,NULL,$refund,$refund,$shift,$user,$amount,$payload,$hash,'Created',$created); SELECT last_insert_rowid();";
        fiscal.Parameters.AddWithValue("$key", operationKey);
        fiscal.Parameters.AddWithValue("$root", operationKey);
        fiscal.Parameters.AddWithValue("$operation", method == "Mixed" ? "MixedRefund" : "Refund");
        fiscal.Parameters.AddWithValue("$order", orderId);
        fiscal.Parameters.AddWithValue("$refund", refundId);
        fiscal.Parameters.AddWithValue("$shift", (object?)shiftId ?? DBNull.Value);
        fiscal.Parameters.AddWithValue("$user", actor.Id);
        fiscal.Parameters.AddWithValue("$amount", Money(amount));
        fiscal.Parameters.AddWithValue("$payload", payload);
        fiscal.Parameters.AddWithValue("$hash", hash);
        fiscal.Parameters.AddWithValue("$created", now);
        return Convert.ToInt64(fiscal.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static void RecoverAtStartup()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction(deferred: false);
        var now = Stamp(DateTimeOffset.Now);
        using (var update = c.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = @"UPDATE FiscalOperations SET Status='Unknown',ErrorCode='APP_RESTART',ErrorMessage='Процесс прерван до получения подтверждения провайдера.'
WHERE Status IN ('Sending','AwaitingResult');";
            update.ExecuteNonQuery();
        }
        using (var attempts = c.CreateCommand())
        {
            attempts.Transaction = tx;
            attempts.CommandText = @"UPDATE FiscalOperationAttempts SET StatusAfter='Unknown',ErrorCode='APP_RESTART',
ErrorMessage='Процесс прерван до получения подтверждения провайдера.',
ProviderResponsePayload='{""kind"":""Unknown"",""reason"":""ApplicationRestart""}',FinishedAt=$now
WHERE FinishedAt IS NULL AND FiscalOperationId IN (SELECT Id FROM FiscalOperations WHERE Status='Unknown')";
            attempts.Parameters.AddWithValue("$now", now);
            attempts.ExecuteNonQuery();
        }
        using (var legacy = c.CreateCommand())
        {
            legacy.Transaction = tx;
            legacy.CommandText = @"UPDATE FiscalOperations SET Status='ManualReview',ErrorCode='UNSENT_LEGACY_OPERATION',
ErrorMessage='Операция не имеет записи о попытке отправки; автоматическая отправка отключена во избежание ретроспективной фискализации.'
WHERE Status='Created' AND NOT EXISTS(SELECT 1 FROM FiscalOperationAttempts a WHERE a.FiscalOperationId=FiscalOperations.Id)";
            legacy.ExecuteNonQuery();
        }
        using (var financial = c.CreateCommand())
        {
            financial.Transaction = tx;
            financial.CommandText = @"UPDATE FinancialOperations SET Status='ManualReview'
WHERE OperationKey IN (SELECT FiscalOperationKey FROM FiscalOperations WHERE Status='ManualReview')
AND Status IN ('FiscalPending','Unknown')";
            financial.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static string GetUserStatusText(string operationKey)
    {
        using var connection = new SqliteConnection(Database.ConnectionString); connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status,IsTestProvider,ErrorMessage FROM FiscalOperations WHERE FiscalOperationKey=$key";
        command.Parameters.AddWithValue("$key", operationKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return "Фискальная операция ещё не создана.";
        var status = reader.GetString(0);
        var isTest = !reader.IsDBNull(1) && reader.GetInt64(1) == 1;
        var detail = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
        return status switch
        {
            "Created" => "Финансовая операция сохранена; отправка фискального документа не подтверждена.",
            "Sending" or "AwaitingResult" => "Фискальный документ тестового провайдера формируется; ожидается результат.",
            "Unknown" => "Результат неизвестен. Повторная отправка запрещена; требуется сверка.",
            "Confirmed" when isTest => "Подтверждён тестовым Mock-провайдером — это не реальный фискальный чек.",
            "Confirmed" => "Документ подтверждён провайдером.",
            "Rejected" => "Провайдер однозначно отклонил операцию; документ не зарегистрирован.",
            "ManualReview" => "Требуется ручная проверка." + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail),
            "ManuallyConfirmed" => "Документ подтверждён вручную после сверки.",
            "VoidedByRollback" => "Операция отменена до отправки.",
            "Superseded" => "Операция заменена новой версией.",
            _ => "Неизвестный статус фискальной операции."
        };
    }

    public static void ManuallyConfirm(AppUser administrator, long fiscalOperationId, string basis,
        string fiscalDocumentNumber, string fiscalSign, string receiptNumber, decimal amount,
        string paymentMethod, string? shiftNumber, string? comment, string source)
    {
        RoleAccess.Require(administrator, "Administrator");
        if (string.IsNullOrWhiteSpace(basis) || string.IsNullOrWhiteSpace(fiscalDocumentNumber) ||
            string.IsNullOrWhiteSpace(fiscalSign) || string.IsNullOrWhiteSpace(receiptNumber) ||
            string.IsNullOrWhiteSpace(paymentMethod) || string.IsNullOrWhiteSpace(source))
            throw new ArgumentException("Заполните все обязательные реквизиты ручной сверки.");

        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using var check = c.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT Amount,SnapshotHash,SnapshotPayload,Status FROM FiscalOperations WHERE Id=$id";
        check.Parameters.AddWithValue("$id", fiscalOperationId);
        using var r = check.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("Фискальная операция не найдена.");
        var expected = ReadMoney(r.GetString(0));
        var snapshotHash = r.GetString(1);
        var snapshotPayload = r.GetString(2);
        var status = r.GetString(3);
        r.Close();
        if (status is not ("Unknown" or "ManualReview"))
            throw new InvalidOperationException("Ручное подтверждение допустимо только для Unknown или ManualReview.");
        if (!string.Equals(ComputeSnapshotHash(snapshotPayload), snapshotHash, StringComparison.Ordinal))
        {
            using var invalid = c.CreateCommand(); invalid.Transaction = tx;
            invalid.CommandText = "UPDATE FiscalOperations SET Status='ManualReview',ErrorCode='SNAPSHOT_HASH_MISMATCH',ErrorMessage='Снимок не прошёл проверку SHA256.' WHERE Id=$id AND Status IN ('Unknown','ManualReview')";
            invalid.Parameters.AddWithValue("$id", fiscalOperationId); invalid.ExecuteNonQuery();
            using var financialInvalid = c.CreateCommand(); financialInvalid.Transaction = tx;
            financialInvalid.CommandText = "UPDATE FinancialOperations SET Status='ManualReview' WHERE OperationKey=(SELECT FiscalOperationKey FROM FiscalOperations WHERE Id=$id)";
            financialInvalid.Parameters.AddWithValue("$id", fiscalOperationId); financialInvalid.ExecuteNonQuery();
            tx.Commit();
            throw new InvalidOperationException("Ручное подтверждение заблокировано: хеш сохранённого снимка не совпадает.");
        }
        if (decimal.Round(amount, 2, MidpointRounding.AwayFromZero) != expected)
            throw new InvalidOperationException("Сумма ручной сверки не совпадает с суммой операции.");

        var now = Stamp(DateTimeOffset.Now);
        var manualDocument = System.Text.Json.JsonSerializer.Serialize(new
        {
            source = "ManualConfirmation",
            administratorUserId = administrator.Id,
            basis = basis.Trim(),
            comment = comment?.Trim(),
            fiscalDocumentNumber = fiscalDocumentNumber.Trim(),
            fiscalSign = fiscalSign.Trim(),
            receiptNumber = receiptNumber.Trim(),
            amount = Money(amount),
            paymentMethod = paymentMethod.Trim(),
            shiftNumber = shiftNumber?.Trim(),
            sourceName = source.Trim(),
            confirmedAt = now
        });
        using var document = c.CreateCommand();
        document.Transaction = tx;
        document.CommandText = @"INSERT INTO FiscalDocuments(FiscalOperationId,FiscalDocumentNumber,FiscalSign,ReceiptNumber,ShiftNumber,RegisteredAt,DocumentData,DocumentHash,Status,IsTestDocument)
VALUES($operation,$fd,$fp,$receipt,$shift,$now,$data,$documentHash,'ManuallyConfirmed',0);";
        document.Parameters.AddWithValue("$operation", fiscalOperationId);
        document.Parameters.AddWithValue("$fd", fiscalDocumentNumber.Trim());
        document.Parameters.AddWithValue("$fp", fiscalSign.Trim());
        document.Parameters.AddWithValue("$receipt", receiptNumber.Trim());
        document.Parameters.AddWithValue("$shift", (object?)shiftNumber?.Trim() ?? DBNull.Value);
        document.Parameters.AddWithValue("$now", now);
        document.Parameters.AddWithValue("$data", manualDocument);
        document.Parameters.AddWithValue("$documentHash", ComputeSnapshotHash(manualDocument));
        document.ExecuteNonQuery();

        using var manual = c.CreateCommand();
        manual.Transaction = tx;
        manual.CommandText = @"INSERT INTO FiscalManualConfirmations(FiscalOperationId,AdministratorUserId,ConfirmedAt,Basis,
FiscalDocumentNumber,FiscalSign,ReceiptNumber,Amount,PaymentMethod,ShiftNumber,Comment,Source,SnapshotHash,CreatedAt)
VALUES($operation,$administrator,$now,$basis,$fd,$fp,$receipt,$amount,$method,$shift,$comment,$source,$hash,$created);";
        manual.Parameters.AddWithValue("$operation", fiscalOperationId);
        manual.Parameters.AddWithValue("$administrator", administrator.Id);
        manual.Parameters.AddWithValue("$now", now);
        manual.Parameters.AddWithValue("$basis", basis.Trim());
        manual.Parameters.AddWithValue("$fd", fiscalDocumentNumber.Trim());
        manual.Parameters.AddWithValue("$fp", fiscalSign.Trim());
        manual.Parameters.AddWithValue("$receipt", receiptNumber.Trim());
        manual.Parameters.AddWithValue("$amount", Money(amount));
        manual.Parameters.AddWithValue("$method", paymentMethod.Trim());
        manual.Parameters.AddWithValue("$shift", (object?)shiftNumber?.Trim() ?? DBNull.Value);
        manual.Parameters.AddWithValue("$comment", (object?)comment?.Trim() ?? DBNull.Value);
        manual.Parameters.AddWithValue("$source", source.Trim());
        manual.Parameters.AddWithValue("$hash", snapshotHash);
        manual.Parameters.AddWithValue("$created", now);
        manual.ExecuteNonQuery();

        using var state = c.CreateCommand();
        state.Transaction = tx;
        if (!FiscalOperationCoordinator.IsAllowedTransition(status, "ManuallyConfirmed"))
            throw new InvalidOperationException("Недопустимый переход состояния ручного подтверждения.");
        state.CommandText = "UPDATE FiscalOperations SET Status='ManuallyConfirmed',ConfirmedAt=$now,ErrorCode=NULL,ErrorMessage=NULL WHERE Id=$id AND Status=$status";
        state.Parameters.AddWithValue("$now", now); state.Parameters.AddWithValue("$id", fiscalOperationId);
        state.Parameters.AddWithValue("$status", status);
        if (state.ExecuteNonQuery() != 1) throw new InvalidOperationException("Статус изменился во время ручного подтверждения.");

        using var financial = c.CreateCommand();
        financial.Transaction = tx;
        financial.CommandText = "UPDATE FinancialOperations SET Status='ManuallyConfirmed',CompletedAt=$now WHERE OperationKey=(SELECT FiscalOperationKey FROM FiscalOperations WHERE Id=$id)";
        financial.Parameters.AddWithValue("$now", now); financial.Parameters.AddWithValue("$id", fiscalOperationId);
        financial.ExecuteNonQuery();
        tx.Commit();
    }

    private static string Money(decimal value) => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    private static decimal ReadMoney(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    private static string Stamp(DateTimeOffset value) => value.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}
