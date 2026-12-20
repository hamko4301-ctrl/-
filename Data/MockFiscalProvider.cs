using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FeniksBagan.Data;

public enum MockFiscalScenario
{
    Confirmed,
    RejectedBeforeCreation,
    CreatedButResponseLost,
    UnknownWithoutDocument,
    DelayedConfirmed,
    ExceptionBeforeCreation,
    ExceptionAfterCreation
}

public sealed class MockFiscalProvider : IFiscalProvider
{
    private readonly ConcurrentDictionary<string, StoredResult> _results = new(StringComparer.Ordinal);
    private int _sendCount;
    private int _documentCount;
    private int _checkCount;

    public string ProviderName => "MockFiscalProvider (TEST ONLY)";
    public bool IsTestProvider => true;
    public bool IsAvailable => true;
    public FiscalProviderResultKind NextResult { get; set; } = FiscalProviderResultKind.Confirmed;
    public MockFiscalScenario? Scenario { get; set; }
    public int DelayMilliseconds { get; set; }
    public int SendCount => Volatile.Read(ref _sendCount);
    public int DocumentCreationCount => Volatile.Read(ref _documentCount);
    public int CheckCount => Volatile.Read(ref _checkCount);

    public FiscalProviderResult Send(FiscalOperationSnapshot snapshot)
    {
        Interlocked.Increment(ref _sendCount);
        if (DelayMilliseconds > 0) Thread.Sleep(DelayMilliseconds);
        var scenario = Scenario ?? NextResult switch
        {
            FiscalProviderResultKind.Confirmed => MockFiscalScenario.Confirmed,
            FiscalProviderResultKind.Rejected => MockFiscalScenario.RejectedBeforeCreation,
            _ => MockFiscalScenario.UnknownWithoutDocument
        };

        if (scenario == MockFiscalScenario.ExceptionBeforeCreation)
            throw new InvalidOperationException("Mock-only injected failure before document creation.");

        var hash = FiscalRepository.ComputeSnapshotHash(snapshot.PayloadJson);
        if (_results.TryGetValue(snapshot.OperationKey, out var existing))
        {
            if (!string.Equals(existing.SnapshotHash, hash, StringComparison.Ordinal))
                return WithResponse(new FiscalProviderResult(FiscalProviderResultKind.Unknown, "MOCK_HASH_CONFLICT",
                    "Mock provider operation key was reused with a different snapshot."));
            if (existing.Document is not null) return Confirmed(existing.Document);
            if (!existing.Result.DefinitelyNotCreated || scenario == MockFiscalScenario.RejectedBeforeCreation)
                return existing.Result;
            _results.TryRemove(snapshot.OperationKey, out _);
        }

        if (scenario == MockFiscalScenario.RejectedBeforeCreation)
        {
            var rejected = new FiscalProviderResult(FiscalProviderResultKind.Rejected, "MOCK_REJECTED_BEFORE_CREATE",
                "Mock explicitly confirms no test document was created.", DefinitelyNotCreated: true);
            _results.TryAdd(snapshot.OperationKey, new StoredResult(hash, rejected, null));
            return WithResponse(rejected);
        }

        if (scenario == MockFiscalScenario.UnknownWithoutDocument)
            return WithResponse(new FiscalProviderResult(FiscalProviderResultKind.Unknown, "MOCK_UNKNOWN",
                "Mock has no verifiable result and created no known document."));

        var document = CreateDocument(snapshot);
        Interlocked.Increment(ref _documentCount);
        var success = Confirmed(document);
        _results[snapshot.OperationKey] = new StoredResult(hash, success, document);

        if (scenario == MockFiscalScenario.ExceptionAfterCreation)
            throw new InvalidOperationException("Mock-only injected failure after test document creation.");
        if (scenario == MockFiscalScenario.CreatedButResponseLost)
            return WithResponse(new FiscalProviderResult(FiscalProviderResultKind.Unknown, "MOCK_RESPONSE_LOST",
                "Mock created a test document, then simulated loss of the response."));
        if (scenario == MockFiscalScenario.DelayedConfirmed && DelayMilliseconds == 0) Thread.Sleep(200);
        return WithResponse(success);
    }

    public FiscalProviderCheckResult CheckResult(string operationKey, string snapshotHash)
    {
        Interlocked.Increment(ref _checkCount);
        if (!_results.TryGetValue(operationKey, out var stored))
            return WithResponse(new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "MOCK_RESULT_NOT_RETAINED", ErrorMessage: "Mock provider cannot verify a prior result."));
        if (!string.Equals(stored.SnapshotHash, snapshotHash, StringComparison.Ordinal))
            return WithResponse(new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "MOCK_HASH_CONFLICT", ErrorMessage: "Snapshot hash does not match the stored mock operation."));
        if (stored.Document is not null)
            return WithResponse(new FiscalProviderCheckResult(FiscalProviderCheckKind.Confirmed, stored.Document));
        if (stored.Result.DefinitelyNotCreated)
            return WithResponse(new FiscalProviderCheckResult(FiscalProviderCheckKind.DefinitelyNotCreated,
                ErrorCode: stored.Result.ErrorCode, ErrorMessage: stored.Result.ErrorMessage,
                ResponsePayload: stored.Result.ResponsePayload));
        return WithResponse(new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
            ErrorCode: "MOCK_RESULT_UNKNOWN", ErrorMessage: "Mock result cannot be established."));
    }

    private static FiscalDocumentResult CreateDocument(FiscalOperationSnapshot snapshot)
    {
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.OperationKey))).ToLowerInvariant()[..16];
        var data = JsonSerializer.Serialize(new
        {
            testOnly = true,
            provider = "MockFiscalProvider",
            operationKey = snapshot.OperationKey,
            snapshotHash = FiscalRepository.ComputeSnapshotHash(snapshot.PayloadJson),
            amount = snapshot.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
        });
        return new FiscalDocumentResult("MOCK-TEST-FD-" + suffix, "MOCK-TEST-FP-" + suffix,
            "MOCK-TEST-RECEIPT-" + suffix, snapshot.ShiftId?.ToString(),
            DateTimeOffset.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            data, IsTestDocument: true);
    }

    private static FiscalProviderResult Confirmed(FiscalDocumentResult document) =>
        new(FiscalProviderResultKind.Confirmed, Document: document, ResponsePayload: JsonSerializer.Serialize(new
        {
            testOnly = true,
            kind = "Confirmed",
            document.FiscalDocumentNumber,
            document.FiscalSign,
            document.ReceiptNumber
        }));

    private static FiscalProviderResult WithResponse(FiscalProviderResult result) =>
        result.ResponsePayload is not null ? result : result with { ResponsePayload = JsonSerializer.Serialize(new
        {
            testOnly = true,
            kind = result.Kind.ToString(),
            result.ErrorCode,
            result.ErrorMessage,
            result.DefinitelyNotCreated
        }) };

    private static FiscalProviderCheckResult WithResponse(FiscalProviderCheckResult result) =>
        result.ResponsePayload is not null ? result : result with { ResponsePayload = JsonSerializer.Serialize(new
        {
            testOnly = true,
            kind = result.Kind.ToString(),
            result.ErrorCode,
            result.ErrorMessage,
            result.Document?.FiscalDocumentNumber,
            result.Document?.FiscalSign,
            result.Document?.ReceiptNumber
        }) };

    private sealed record StoredResult(string SnapshotHash, FiscalProviderResult Result, FiscalDocumentResult? Document);
}
