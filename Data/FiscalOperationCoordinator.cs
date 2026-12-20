using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public static class FiscalOperationCoordinator
{
    private static readonly object ProviderSync = new();
    private static IFiscalProvider? _provider;
    private static bool _testProviderExplicitlyEnabled;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static void ConfigureProductionProvider(IFiscalProvider? provider)
    {
        if (provider?.IsTestProvider == true)
            throw new InvalidOperationException("В рабочую конфигурацию нельзя устанавливать тестовый фискальный провайдер.");
        lock (ProviderSync)
        {
            if (_testProviderExplicitlyEnabled)
                throw new InvalidOperationException("Нельзя заменять провайдер во время активного тестового режима.");
            _provider = provider;
            _testProviderExplicitlyEnabled = false;
        }
    }

    public static void ValidateProviderShiftForOpening()
    {
        var provider = CurrentProvider();
        if (provider is not IFiscalShiftProvider shiftProvider) return;
        if (!provider.IsAvailable)
            throw new InvalidOperationException("АТОЛ недоступен. Общая смена не открыта.");
        var status = shiftProvider.GetShiftStatus();
        var state = FiscalShiftReconciliation.Evaluate(false, status);
        if (state != FiscalShiftReconciliationState.BothClosed || !string.IsNullOrWhiteSpace(status.Error))
            throw new InvalidOperationException(FiscalShiftReconciliation.GetUserMessage(state) +
                (string.IsNullOrWhiteSpace(status.Error) ? "" : " " + status.Error));
    }

    public static void EnsureProviderShiftOpen(long internalShiftId)
    {
        var provider = CurrentProvider();
        if (provider is not IFiscalShiftProvider shiftProvider) return;
        if (!provider.IsAvailable)
            throw new InvalidOperationException("АТОЛ недоступен. Фискальная смена не открыта.");

        var status = shiftProvider.GetShiftStatus();
        if (!status.IsAvailable || status.IsOpen is null)
            throw new InvalidOperationException("Не удалось подтвердить состояние смены АТОЛ: " + (status.Error ?? "неизвестная ошибка"));
        if (!string.IsNullOrWhiteSpace(status.Error))
            throw new InvalidOperationException("ККТ не готова к открытию смены: " + status.Error);
        if (status.IsOpen == true) return;

        var opened = shiftProvider.OpenShift();
        if (!opened.Confirmed)
            throw new InvalidOperationException("Не удалось открыть смену АТОЛ: " + (opened.Error ?? "результат неизвестен"));
        var after = shiftProvider.GetShiftStatus();
        if (!after.IsAvailable || after.IsOpen != true || !string.IsNullOrWhiteSpace(after.Error))
            throw new InvalidOperationException("После команды открытия состояние смены АТОЛ не подтверждено.");
    }

    public static void EnsureProviderShiftSynchronized(long internalShiftId)
    {
        var provider = CurrentProvider();
        if (provider is not IFiscalShiftProvider shiftProvider) return;
        if (!provider.IsAvailable)
            throw new InvalidOperationException("АТОЛ недоступен. Оплата и возврат заблокированы.");
        var status = shiftProvider.GetShiftStatus();
        if (!status.IsAvailable || status.IsOpen is null || !string.IsNullOrWhiteSpace(status.Error))
            throw new InvalidOperationException("Не удалось достоверно определить состояние смены АТОЛ. Финансовая операция заблокирована. " +
                (status.Error ?? "Нет подтверждённого ответа ККТ."));
        if (status.IsOpen == false)
        {
            // Внутренняя смена открыта, а ККТ достоверно сообщает, что её смена закрыта.
            // Повторно открываем только при известном состоянии «закрыта», затем сверяем ещё раз.
            var reopened = shiftProvider.OpenShift();
            if (!reopened.Confirmed)
                throw new InvalidOperationException("Не удалось восстановить смену АТОЛ: " +
                    (reopened.Error ?? "результат неизвестен") + ". Оплаты и возвраты заблокированы.");
            status = shiftProvider.GetShiftStatus();
        }
        var state = FiscalShiftReconciliation.Evaluate(true, status);
        if (state != FiscalShiftReconciliationState.SynchronizedOpen || !string.IsNullOrWhiteSpace(status.Error))
            throw new InvalidOperationException(FiscalShiftReconciliation.GetUserMessage(state) +
                (string.IsNullOrWhiteSpace(status.Error) ? "" : " " + status.Error));
    }

    public static void CloseProviderShift(long internalShiftId)
    {
        var provider = CurrentProvider();
        if (provider is not IFiscalShiftProvider shiftProvider) return;
        if (!provider.IsAvailable)
            throw new InvalidOperationException("ККТ недоступна. Внутренняя смена не закрыта, чтобы не оставить фискальную смену АТОЛ в неизвестном состоянии.");

        var status = shiftProvider.GetShiftStatus();
        if (!status.IsAvailable || status.IsOpen is null)
            throw new InvalidOperationException(FiscalShiftReconciliation.GetUserMessage(FiscalShiftReconciliationState.AtolStateUnknown) +
                (string.IsNullOrWhiteSpace(status.Error) ? "" : " " + status.Error));
        if (status.IsOpen == false)
        {
            SystemDiagnosticsRepository.WriteEvent("WARN", "ATOLShift",
                "Внутренняя смена закрывается после сверки: фискальная смена АТОЛ уже была закрыта.");
            return;
        }
        if (!string.IsNullOrWhiteSpace(status.Error) && status.Error != "expired")
            throw new InvalidOperationException("ККТ не готова к закрытию смены: " + status.Error);
        var closed = shiftProvider.CloseShift();
        if (!closed.Confirmed)
            throw new InvalidOperationException("Не удалось закрыть смену АТОЛ: " + (closed.Error ?? "результат неизвестен"));
    }

    internal static IDisposable UseProviderForTesting(IFiscalProvider provider)
    {
#if !DEBUG
        throw new InvalidOperationException("Тестовый фискальный провайдер доступен только в Debug-сборке.");
#else
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.IsTestProvider)
            throw new InvalidOperationException("Тестовый hook принимает только явно помеченный тестовый провайдер.");
        lock (ProviderSync)
        {
            var previous = _provider;
            var previousTestMode = _testProviderExplicitlyEnabled;
            _provider = provider;
            _testProviderExplicitlyEnabled = true;
            return new ProviderScope(previous, previousTestMode);
        }
#endif
    }

    public static void EnsureReadyForFinancialOperation()
    {
        var provider = CurrentProvider();
        if (provider is null)
            throw new InvalidOperationException("Фискальный провайдер не настроен. Оплата и возврат временно запрещены.");
        if (!provider.IsAvailable)
            throw new InvalidOperationException("Фискальный провайдер недоступен. Оплата и возврат временно запрещены.");
        if (provider.IsTestProvider && !IsExplicitTestProvider(provider))
            throw new InvalidOperationException("Тестовый фискальный провайдер не включён в явном тестовом режиме.");

        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        if (provider is IFiscalConfigurationValidator configurationValidator)
            configurationValidator.ValidateConfiguration(FiscalSnapshotBuilder.ReadTaxAttributesForPreflight(connection));
        using (var pending = connection.CreateCommand())
        {
            pending.CommandText = "SELECT EXISTS(SELECT 1 FROM FiscalOperations WHERE Status IN ('Unknown','ManualReview'))";
            if (Convert.ToInt64(pending.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("Есть фискальная операция с неизвестным результатом или требующая ручной проверки. Новые оплаты и возвраты заблокированы до её разрешения.");
        }

        var shiftId = StaffShiftRepository.GetFinancialShiftId(connection, null);
        EnsureProviderShiftSynchronized(shiftId);
    }

    public static void ProcessCreatedOperation(long fiscalOperationId)
    {
        try
        {
            var provider = EnsureProviderCanProcess(CurrentProvider());
            var started = StartAttempt(fiscalOperationId, provider, false);
            if (started is null) return;

            FiscalProviderResult result;
            try
            {
                result = provider.Send(started.Snapshot);
            }
            catch (Exception ex)
            {
                result = new FiscalProviderResult(FiscalProviderResultKind.Unknown, "PROVIDER_EXCEPTION",
                    ex.Message, ResponsePayload: JsonSerializer.Serialize(new { kind = "Unknown", exception = ex.GetType().FullName, message = ex.Message }));
            }
            FinishSend(started, provider, result);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Fiscal dispatch deferred for operation {0}: {1}", fiscalOperationId, ex);
        }
    }

    public static void RecoverAtStartup()
    {
        FiscalRepository.RecoverAtStartup();
        RecoverUnknownOperations();
    }

    public static void RecoverUnknownOperations()
    {
        var ids = new List<long>();
        using (var connection = new SqliteConnection(Database.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id FROM FiscalOperations WHERE Status='Unknown' ORDER BY CreatedAt,Id";
            using var reader = command.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetInt64(0));
        }

        foreach (var id in ids) RecoverUnknownOperation(id);
    }

    public static void RetryAfterVerifiedNoDocument(long fiscalOperationId)
    {
        var provider = EnsureProviderCanProcess(CurrentProvider());
        var started = StartAttempt(fiscalOperationId, provider, true)
            ?? throw new InvalidOperationException("Повторная отправка не разрешена для текущего состояния.");
        FiscalProviderResult result;
        try
        {
            result = provider.Send(started.Snapshot);
        }
        catch (Exception ex)
        {
            result = new FiscalProviderResult(FiscalProviderResultKind.Unknown, "PROVIDER_EXCEPTION",
                ex.Message, ResponsePayload: JsonSerializer.Serialize(new { kind = "Unknown", exception = ex.GetType().FullName, message = ex.Message }));
        }
        FinishSend(started, provider, result);
    }

    internal static bool IsAllowedTransition(string from, string to) => (from, to) switch
    {
        ("Created", "Sending" or "VoidedByRollback" or "ManualReview" or "Superseded") => true,
        ("Sending", "AwaitingResult" or "Unknown" or "Confirmed" or "Rejected" or "ManualReview") => true,
        ("AwaitingResult", "Unknown" or "Confirmed" or "Rejected" or "ManualReview") => true,
        ("Unknown", "AwaitingResult" or "Confirmed" or "Rejected" or "ManualReview" or "ManuallyConfirmed") => true,
        ("Rejected", "Sending" or "ManualReview" or "Superseded") => true,
        ("ManualReview", "ManuallyConfirmed") => true,
        _ => false
    };

    private static IFiscalProvider? CurrentProvider()
    {
        lock (ProviderSync) return _provider;
    }

    private static bool IsExplicitTestProvider(IFiscalProvider provider)
    {
        lock (ProviderSync) return _testProviderExplicitlyEnabled && ReferenceEquals(_provider, provider);
    }

    private static IFiscalProvider EnsureProviderCanProcess(IFiscalProvider? provider)
    {
        if (provider is null || !provider.IsAvailable)
            throw new InvalidOperationException("Фискальный провайдер не настроен или недоступен.");
        if (provider.IsTestProvider && !IsExplicitTestProvider(provider))
            throw new InvalidOperationException("Тестовый фискальный провайдер не включён в явном тестовом режиме.");
        return provider;
    }

    private static StartedAttempt? StartAttempt(long id, IFiscalProvider provider, bool retryRejected)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var operation = ReadOperation(connection, transaction, id);
        if (operation is null) throw new InvalidOperationException("Фискальная операция не найдена.");

        var expectedState = retryRejected ? "Rejected" : "Created";
        if (operation.Status != expectedState) return null;
        if (HasFiscalDocument(connection, transaction, id))
        {
            MoveToManualReview(connection, transaction, operation, "DOCUMENT_ALREADY_EXISTS",
                "У операции уже есть документ; повторная отправка запрещена.");
            transaction.Commit();
            return null;
        }
        if (operation.ProviderName is not null &&
            !string.Equals(operation.ProviderName, provider.ProviderName, StringComparison.Ordinal))
        {
            MoveToManualReview(connection, transaction, operation, "PROVIDER_MISMATCH",
                "Провайдер операции отличается от текущего тестового провайдера.");
            transaction.Commit();
            return null;
        }

        if (retryRejected && !HasVerifiedNoDocument(connection, transaction, id))
            throw new InvalidOperationException("Повтор разрешён только после сохранённого достоверного подтверждения отсутствия документа.");

        var payloadHash = FiscalRepository.ComputeSnapshotHash(operation.SnapshotPayload);
        if (!string.Equals(payloadHash, operation.SnapshotHash, StringComparison.Ordinal))
        {
            RecordHashFailure(connection, transaction, operation, expectedState, operation.SnapshotPayload);
            transaction.Commit();
            return null;
        }

        FiscalDocumentSnapshot? document;
        try { document = JsonSerializer.Deserialize<FiscalDocumentSnapshot>(operation.SnapshotPayload, JsonOptions); }
        catch (JsonException)
        {
            MoveToManualReview(connection, transaction, operation, "SNAPSHOT_INVALID", "Сохранённый снимок не удалось прочитать.");
            transaction.Commit();
            return null;
        }
        if (document is null)
        {
            MoveToManualReview(connection, transaction, operation, "SNAPSHOT_INVALID", "Сохранённый снимок пуст.");
            transaction.Commit();
            return null;
        }

        var attemptNumber = NextAttemptNumber(connection, transaction, id);
        var now = Stamp(DateTimeOffset.Now);
        using (var attempt = connection.CreateCommand())
        {
            attempt.Transaction = transaction;
            attempt.CommandText = @"INSERT INTO FiscalOperationAttempts(FiscalOperationId,AttemptNumber,SnapshotHash,
StatusBefore,StatusAfter,StartedAt,RequestPayload)
VALUES($id,$number,$hash,$before,'Sending',$now,$payload)";
            attempt.Parameters.AddWithValue("$id", id);
            attempt.Parameters.AddWithValue("$number", attemptNumber);
            attempt.Parameters.AddWithValue("$hash", operation.SnapshotHash);
            attempt.Parameters.AddWithValue("$before", operation.Status);
            attempt.Parameters.AddWithValue("$now", now);
            attempt.Parameters.AddWithValue("$payload", operation.SnapshotPayload);
            attempt.ExecuteNonQuery();
        }
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            if (!IsAllowedTransition(operation.Status, "Sending"))
                throw new InvalidOperationException($"Недопустимый переход {operation.Status} -> Sending.");
            update.CommandText = @"UPDATE FiscalOperations SET Status='Sending',ProviderName=$provider,IsTestProvider=$test,
LastAttemptAt=$now,ErrorCode=NULL,ErrorMessage=NULL WHERE Id=$id AND Status=$before";
            update.Parameters.AddWithValue("$provider", provider.ProviderName);
            update.Parameters.AddWithValue("$test", provider.IsTestProvider ? 1 : 0);
            update.Parameters.AddWithValue("$now", now);
            update.Parameters.AddWithValue("$id", id);
            update.Parameters.AddWithValue("$before", operation.Status);
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Состояние фискальной операции изменилось до отправки.");
        }
        using (var financial = connection.CreateCommand())
        {
            financial.Transaction = transaction;
            financial.CommandText = "UPDATE FinancialOperations SET Status='FiscalPending' WHERE OperationKey=$key";
            financial.Parameters.AddWithValue("$key", operation.OperationKey);
            financial.ExecuteNonQuery();
        }
        transaction.Commit();

        var paymentParts = document.Payments;
        var refundParts = document.Refunds;
        var paymentId = document.PaymentIds.Count == 1 ? document.PaymentIds[0] : operation.PaymentId;
        var snapshot = new FiscalOperationSnapshot(operation.OperationKey, operation.OperationType,
            operation.OrderId ?? document.OrderId, paymentId, operation.RefundId ?? document.RefundId,
            operation.ShiftId ?? document.ShiftId, operation.CreatedByUserId, operation.Amount,
            paymentParts, refundParts, operation.SnapshotPayload, operation.CreatedAt, document,
            provider.IsTestProvider);
        return new StartedAttempt(operation, attemptNumber, snapshot);
    }

    private static void FinishSend(StartedAttempt started, IFiscalProvider provider, FiscalProviderResult result)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = ReadOperation(connection, transaction, started.Operation.Id)
            ?? throw new InvalidOperationException("Фискальная операция не найдена при завершении попытки.");
        if (current.Status is not ("Sending" or "AwaitingResult")) return;

        var response = result.ResponsePayload ?? JsonSerializer.Serialize(result);
        var status = result.Kind switch
        {
            FiscalProviderResultKind.Confirmed when result.Document is not null &&
                IsDocumentForProvider(provider, result.Document) => "Confirmed",
            FiscalProviderResultKind.Confirmed => "ManualReview",
            FiscalProviderResultKind.Rejected when result.DefinitelyNotCreated => "Rejected",
            FiscalProviderResultKind.Rejected => "Unknown",
            _ => "Unknown"
        };
        var errorCode = result.ErrorCode;
        var errorMessage = result.ErrorMessage;
        if (result.Kind == FiscalProviderResultKind.Confirmed && status == "ManualReview")
        {
            errorCode = "UNVERIFIED_DOCUMENT_RESULT";
            errorMessage = "Провайдер вернул успех без обязательных фискальных реквизитов либо признак тестового документа не соответствует режиму провайдера.";
        }
        if (!string.Equals(FiscalRepository.ComputeSnapshotHash(current.SnapshotPayload), current.SnapshotHash, StringComparison.Ordinal))
        {
            status = "ManualReview";
            errorCode = "SNAPSHOT_HASH_MISMATCH";
            errorMessage = "Хеш снимка изменился во время отправки.";
        }
        if (!IsAllowedTransition(current.Status, status))
            throw new InvalidOperationException($"Недопустимый переход {current.Status} -> {status}.");

        var now = Stamp(DateTimeOffset.Now);
        string? documentData = null;
        if (status == "Confirmed" && result.Document is not null)
        {
            documentData = result.Document.DocumentData ?? JsonSerializer.Serialize(result.Document);
            using var document = connection.CreateCommand();
            document.Transaction = transaction;
            document.CommandText = @"INSERT INTO FiscalDocuments(FiscalOperationId,FiscalDocumentNumber,FiscalSign,
ReceiptNumber,ShiftNumber,RegisteredAt,DocumentData,DocumentHash,Status,IsTestDocument)
VALUES($id,$fd,$fp,$receipt,$shift,$registered,$data,$hash,'Confirmed',$testDocument)";
            document.Parameters.AddWithValue("$id", current.Id);
            document.Parameters.AddWithValue("$fd", (object?)result.Document.FiscalDocumentNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$fp", (object?)result.Document.FiscalSign ?? DBNull.Value);
            document.Parameters.AddWithValue("$receipt", (object?)result.Document.ReceiptNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$shift", (object?)result.Document.ShiftNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$registered", (object?)result.Document.RegisteredAt ?? now);
            document.Parameters.AddWithValue("$data", documentData);
            document.Parameters.AddWithValue("$hash", FiscalRepository.ComputeSnapshotHash(documentData));
            document.Parameters.AddWithValue("$testDocument", result.Document.IsTestDocument ? 1 : 0);
            document.ExecuteNonQuery();
        }
        SaveAttemptResult(connection, transaction, current.Id, started.AttemptNumber, status,
            errorCode, errorMessage, response, documentData, now);
        UpdateOperationAndFinancialState(connection, transaction, current, status, errorCode, errorMessage, now);
        transaction.Commit();
    }

    private static void RecoverUnknownOperation(long id)
    {
        var provider = CurrentProvider();
        if (provider is null || !provider.IsAvailable ||
            (provider.IsTestProvider && !IsExplicitTestProvider(provider))) return;
        RecoveryAttempt? recovery;
        try { recovery = StartRecoveryAttempt(id, provider); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Fiscal reconciliation deferred for operation {0}: {1}", id, ex);
            return;
        }
        if (recovery is null) return;

        FiscalProviderCheckResult result;
        try { result = provider.CheckResult(recovery.Operation.OperationKey, recovery.Operation.SnapshotHash); }
        catch (Exception ex)
        {
            result = new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "CHECK_EXCEPTION", ErrorMessage: ex.Message,
                ResponsePayload: JsonSerializer.Serialize(new { kind = "Unknown", exception = ex.GetType().FullName, message = ex.Message }));
        }
        FinishRecovery(recovery, provider, result);
    }

    private static RecoveryAttempt? StartRecoveryAttempt(long id, IFiscalProvider provider)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var operation = ReadOperation(connection, transaction, id);
        if (operation is null || operation.Status != "Unknown") return null;
        if (HasFiscalDocument(connection, transaction, id))
        {
            MoveToManualReview(connection, transaction, operation, "DOCUMENT_ALREADY_EXISTS",
                "Документ уже существует; требуется ручная сверка статуса.");
            transaction.Commit();
            return null;
        }
        if (!string.Equals(FiscalRepository.ComputeSnapshotHash(operation.SnapshotPayload), operation.SnapshotHash, StringComparison.Ordinal))
        {
            MoveToManualReview(connection, transaction, operation, "SNAPSHOT_HASH_MISMATCH", "Снимок не прошёл проверку SHA256 при восстановлении.");
            transaction.Commit();
            return null;
        }

        if (operation.ProviderName is not null && !string.Equals(operation.ProviderName, provider.ProviderName, StringComparison.Ordinal))
        {
            MoveToManualReview(connection, transaction, operation, "PROVIDER_MISMATCH", "Провайдер исходной попытки недоступен для сверки.");
            transaction.Commit();
            return null;
        }

        var attemptNumber = NextAttemptNumber(connection, transaction, id);
        var now = Stamp(DateTimeOffset.Now);
        using (var attempt = connection.CreateCommand())
        {
            attempt.Transaction = transaction;
            attempt.CommandText = @"INSERT INTO FiscalOperationAttempts(FiscalOperationId,AttemptNumber,SnapshotHash,
StatusBefore,StatusAfter,StartedAt,RequestPayload)
VALUES($id,$number,$hash,'Unknown','AwaitingResult',$now,$payload)";
            attempt.Parameters.AddWithValue("$id", id);
            attempt.Parameters.AddWithValue("$number", attemptNumber);
            attempt.Parameters.AddWithValue("$hash", operation.SnapshotHash);
            attempt.Parameters.AddWithValue("$now", now);
            attempt.Parameters.AddWithValue("$payload", operation.SnapshotPayload);
            attempt.ExecuteNonQuery();
        }
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            if (!IsAllowedTransition("Unknown", "AwaitingResult"))
                throw new InvalidOperationException("Недопустимый переход Unknown -> AwaitingResult.");
            update.CommandText = "UPDATE FiscalOperations SET Status='AwaitingResult',LastAttemptAt=$now WHERE Id=$id AND Status='Unknown'";
            update.Parameters.AddWithValue("$now", now); update.Parameters.AddWithValue("$id", id);
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Статус изменился во время восстановления.");
        }
        transaction.Commit();
        return new RecoveryAttempt(operation, attemptNumber);
    }

    private static void FinishRecovery(RecoveryAttempt recovery, IFiscalProvider provider, FiscalProviderCheckResult result)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var operation = ReadOperation(connection, transaction, recovery.Operation.Id);
        if (operation is null || operation.Status != "AwaitingResult") return;
        var status = result.Kind switch
        {
            FiscalProviderCheckKind.Confirmed when result.Document is not null && IsDocumentForProvider(provider, result.Document) => "Confirmed",
            FiscalProviderCheckKind.Confirmed => "ManualReview",
            FiscalProviderCheckKind.DefinitelyNotCreated => "Rejected",
            _ => "ManualReview"
        };
        var errorCode = result.ErrorCode;
        var errorMessage = result.ErrorMessage;
        if (status == "ManualReview" && string.IsNullOrEmpty(errorCode))
        {
            errorCode = "RESULT_UNRESOLVED";
            errorMessage = "Провайдер не смог достоверно определить, был ли создан документ.";
        }
        if (!string.Equals(FiscalRepository.ComputeSnapshotHash(operation.SnapshotPayload), operation.SnapshotHash, StringComparison.Ordinal))
        {
            status = "ManualReview";
            errorCode = "SNAPSHOT_HASH_MISMATCH";
            errorMessage = "Хеш снимка изменился во время восстановления.";
        }
        if (status == "Confirmed" && HasFiscalDocument(connection, transaction, operation.Id))
        {
            status = "ManualReview";
            errorCode = "DOCUMENT_ALREADY_EXISTS";
            errorMessage = "По операции уже сохранён документ; результат сверки требует проверки.";
        }
        if (!IsAllowedTransition(operation.Status, status))
            throw new InvalidOperationException($"Недопустимый переход {operation.Status} -> {status}.");

        var now = Stamp(DateTimeOffset.Now);
        string? documentData = null;
        if (status == "Confirmed" && result.Document is not null)
        {
            documentData = result.Document.DocumentData ?? JsonSerializer.Serialize(result.Document);
            using var document = connection.CreateCommand(); document.Transaction = transaction;
            document.CommandText = @"INSERT INTO FiscalDocuments(FiscalOperationId,FiscalDocumentNumber,FiscalSign,
ReceiptNumber,ShiftNumber,RegisteredAt,DocumentData,DocumentHash,Status,IsTestDocument)
VALUES($id,$fd,$fp,$receipt,$shift,$registered,$data,$hash,'Confirmed',$testDocument)";
            document.Parameters.AddWithValue("$id", operation.Id);
            document.Parameters.AddWithValue("$fd", (object?)result.Document.FiscalDocumentNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$fp", (object?)result.Document.FiscalSign ?? DBNull.Value);
            document.Parameters.AddWithValue("$receipt", (object?)result.Document.ReceiptNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$shift", (object?)result.Document.ShiftNumber ?? DBNull.Value);
            document.Parameters.AddWithValue("$registered", (object?)result.Document.RegisteredAt ?? now);
            document.Parameters.AddWithValue("$data", documentData);
            document.Parameters.AddWithValue("$hash", FiscalRepository.ComputeSnapshotHash(documentData));
            document.Parameters.AddWithValue("$testDocument", result.Document.IsTestDocument ? 1 : 0);
            document.ExecuteNonQuery();
        }
        SaveAttemptResult(connection, transaction, operation.Id, recovery.AttemptNumber, status,
            errorCode, errorMessage, result.ResponsePayload ?? JsonSerializer.Serialize(result), documentData, now);
        UpdateOperationAndFinancialState(connection, transaction, operation, status, errorCode, errorMessage, now);
        transaction.Commit();
    }

    private static void RecordHashFailure(SqliteConnection connection, SqliteTransaction transaction,
        OperationData operation, string statusBefore, string requestPayload)
    {
        var now = Stamp(DateTimeOffset.Now);
        var attemptNumber = NextAttemptNumber(connection, transaction, operation.Id);
        using (var attempt = connection.CreateCommand())
        {
            attempt.Transaction = transaction;
            attempt.CommandText = @"INSERT INTO FiscalOperationAttempts(FiscalOperationId,AttemptNumber,SnapshotHash,
StatusBefore,StatusAfter,ErrorCode,ErrorMessage,StartedAt,FinishedAt,RequestPayload,ProviderResponsePayload)
VALUES($id,$number,$hash,$before,'ManualReview','SNAPSHOT_HASH_MISMATCH','Снимок не прошёл проверку SHA256.',$now,$now,$payload,'{""kind"":""ManualReview""}')";
            attempt.Parameters.AddWithValue("$id", operation.Id); attempt.Parameters.AddWithValue("$number", attemptNumber);
            attempt.Parameters.AddWithValue("$hash", operation.SnapshotHash); attempt.Parameters.AddWithValue("$before", statusBefore);
            attempt.Parameters.AddWithValue("$now", now); attempt.Parameters.AddWithValue("$payload", requestPayload);
            attempt.ExecuteNonQuery();
        }
        MoveToManualReview(connection, transaction, operation, "SNAPSHOT_HASH_MISMATCH", "Снимок не прошёл проверку SHA256.");
    }

    private static void MoveToManualReview(SqliteConnection connection, SqliteTransaction transaction,
        OperationData operation, string errorCode, string errorMessage)
    {
        if (!IsAllowedTransition(operation.Status, "ManualReview"))
            throw new InvalidOperationException($"Недопустимый переход {operation.Status} -> ManualReview.");
        using var update = connection.CreateCommand(); update.Transaction = transaction;
        update.CommandText = "UPDATE FiscalOperations SET Status='ManualReview',ErrorCode=$code,ErrorMessage=$message WHERE Id=$id AND Status=$before";
        update.Parameters.AddWithValue("$code", errorCode); update.Parameters.AddWithValue("$message", errorMessage);
        update.Parameters.AddWithValue("$id", operation.Id); update.Parameters.AddWithValue("$before", operation.Status);
        if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Не удалось перевести операцию в ManualReview.");
        using var financial = connection.CreateCommand(); financial.Transaction = transaction;
        financial.CommandText = "UPDATE FinancialOperations SET Status='ManualReview' WHERE OperationKey=$key";
        financial.Parameters.AddWithValue("$key", operation.OperationKey); financial.ExecuteNonQuery();
    }

    private static void SaveAttemptResult(SqliteConnection connection, SqliteTransaction transaction, long operationId,
        int attemptNumber, string status, string? errorCode, string? errorMessage, string response, string? documentData, string finishedAt)
    {
        using var attempt = connection.CreateCommand(); attempt.Transaction = transaction;
        attempt.CommandText = @"UPDATE FiscalOperationAttempts SET StatusAfter=$status,ErrorCode=$code,ErrorMessage=$message,
ProviderResponsePayload=$response,DocumentData=$document,FinishedAt=$finished
WHERE FiscalOperationId=$id AND AttemptNumber=$number AND FinishedAt IS NULL";
        attempt.Parameters.AddWithValue("$status", status);
        attempt.Parameters.AddWithValue("$code", (object?)errorCode ?? DBNull.Value);
        attempt.Parameters.AddWithValue("$message", (object?)errorMessage ?? DBNull.Value);
        attempt.Parameters.AddWithValue("$response", response);
        attempt.Parameters.AddWithValue("$document", (object?)documentData ?? DBNull.Value);
        attempt.Parameters.AddWithValue("$finished", finishedAt);
        attempt.Parameters.AddWithValue("$id", operationId);
        attempt.Parameters.AddWithValue("$number", attemptNumber);
        if (attempt.ExecuteNonQuery() != 1) throw new InvalidOperationException("Незавершённая запись попытки не найдена.");
    }

    private static void UpdateOperationAndFinancialState(SqliteConnection connection, SqliteTransaction transaction,
        OperationData operation, string status, string? errorCode, string? errorMessage, string at)
    {
        using var update = connection.CreateCommand(); update.Transaction = transaction;
        update.CommandText = @"UPDATE FiscalOperations SET Status=$status,ErrorCode=$code,ErrorMessage=$message,
ConfirmedAt=CASE WHEN $status='Confirmed' THEN $at ELSE ConfirmedAt END WHERE Id=$id AND Status=$before";
        update.Parameters.AddWithValue("$status", status);
        update.Parameters.AddWithValue("$code", (object?)errorCode ?? DBNull.Value);
        update.Parameters.AddWithValue("$message", (object?)errorMessage ?? DBNull.Value);
        update.Parameters.AddWithValue("$at", at);
        update.Parameters.AddWithValue("$id", operation.Id);
        update.Parameters.AddWithValue("$before", operation.Status);
        if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Состояние фискальной операции изменилось.");

        var financialStatus = status switch
        {
            "Confirmed" => "Registered",
            "Rejected" => "Rejected",
            "Unknown" => "Unknown",
            "ManualReview" => "ManualReview",
            _ => "FiscalPending"
        };
        using var financial = connection.CreateCommand(); financial.Transaction = transaction;
        financial.CommandText = "UPDATE FinancialOperations SET Status=$status,CompletedAt=$at WHERE OperationKey=$key";
        financial.Parameters.AddWithValue("$status", financialStatus);
        financial.Parameters.AddWithValue("$at", at);
        financial.Parameters.AddWithValue("$key", operation.OperationKey);
        financial.ExecuteNonQuery();
    }

    private static OperationData? ReadOperation(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = @"SELECT Id,FiscalOperationKey,OperationType,OrderId,PaymentId,RefundId,ShiftId,
CreatedByUserId,Amount,SnapshotPayload,SnapshotHash,Status,CreatedAt,ProviderName,IsTestProvider
FROM FiscalOperations WHERE Id=$id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new OperationData(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.GetInt64(7), decimal.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
            reader.GetString(9), reader.GetString(10), reader.GetString(11),
            DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture),
            reader.IsDBNull(13) ? null : reader.GetString(13), !reader.IsDBNull(14) && reader.GetInt64(14) == 1);
    }

    private static int NextAttemptNumber(SqliteConnection connection, SqliteTransaction transaction, long operationId)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(AttemptNumber),0)+1 FROM FiscalOperationAttempts WHERE FiscalOperationId=$id";
        command.Parameters.AddWithValue("$id", operationId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static bool HasVerifiedNoDocument(SqliteConnection connection, SqliteTransaction transaction, long operationId)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT ProviderResponsePayload FROM FiscalOperationAttempts WHERE FiscalOperationId=$id AND FinishedAt IS NOT NULL ORDER BY AttemptNumber DESC LIMIT 1";
        command.Parameters.AddWithValue("$id", operationId);
        var payload = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(payload)) return false;
        try
        {
            using var response = JsonDocument.Parse(payload);
            return (response.RootElement.TryGetProperty("definitelyNotCreated", out var safe) ||
                    response.RootElement.TryGetProperty("DefinitelyNotCreated", out safe)) &&
                safe.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static bool HasFiscalDocument(SqliteConnection connection, SqliteTransaction transaction, long operationId)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM FiscalDocuments WHERE FiscalOperationId=$id)";
        command.Parameters.AddWithValue("$id", operationId);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    private static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static bool IsDocumentForProvider(IFiscalProvider provider, FiscalDocumentResult document) =>
        !string.IsNullOrWhiteSpace(document.FiscalDocumentNumber) &&
        !string.IsNullOrWhiteSpace(document.FiscalSign) &&
        (provider.IsTestProvider ? document.IsTestDocument : !document.IsTestDocument);

    private sealed record OperationData(long Id, string OperationKey, string OperationType, long? OrderId,
        long? PaymentId, long? RefundId, long? ShiftId, long CreatedByUserId, decimal Amount,
        string SnapshotPayload, string SnapshotHash, string Status, DateTimeOffset CreatedAt,
        string? ProviderName, bool IsTestProvider);
    private sealed record StartedAttempt(OperationData Operation, int AttemptNumber, FiscalOperationSnapshot Snapshot);
    private sealed record RecoveryAttempt(OperationData Operation, int AttemptNumber);

    private sealed class ProviderScope : IDisposable
    {
        private readonly IFiscalProvider? _previous;
        private readonly bool _previousTestMode;
        private bool _disposed;
        public ProviderScope(IFiscalProvider? previous, bool previousTestMode)
        {
            _previous = previous;
            _previousTestMode = previousTestMode;
        }
        public void Dispose()
        {
            if (_disposed) return;
            lock (ProviderSync)
            {
                _provider = _previous;
                _testProviderExplicitlyEnabled = _previousTestMode;
            }
            _disposed = true;
        }
    }
}
