using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FeniksBagan.Data;

/// <summary>
/// Direct USB provider for ATOL Driver 10. Uses the vendor .NET wrapper and its
/// processJson API. Ambiguous fiscal results are never retried automatically.
/// </summary>
public sealed class AtolNativeFiscalProvider : IFiscalProvider, IFiscalShiftProvider,
    IFiscalConfigurationValidator, IDisposable
{
    private readonly AtolNativeApiRuntime _runtime;
    private readonly string _deviceIdentity;
    private readonly string _taxSystem;
    private readonly string _vatMode;
    private readonly string _subjectType;
    private readonly string _operatorName;
    private readonly string _operatorInn;
    private readonly string _settlementAddress;
    private readonly string _settlementPlace;
    private readonly object _sync = new();
    private NativeApiSession? _session;

    public static string InitializationDiagnostic { get; private set; } = "Проверка Native API ещё не выполнялась.";
    public static string ConnectionDiagnostic { get; private set; } = "USB-соединение с ККТ ещё не проверялось.";

    private AtolNativeFiscalProvider(AtolNativeApiRuntime runtime, string deviceIdentity,
        string taxSystem, string vatMode, string subjectType, string operatorName,
        string operatorInn, string settlementAddress, string settlementPlace)
    {
        _runtime = runtime;
        _deviceIdentity = deviceIdentity;
        _taxSystem = taxSystem;
        _vatMode = vatMode;
        _subjectType = subjectType;
        _operatorName = operatorName;
        _operatorInn = operatorInn;
        _settlementAddress = settlementAddress;
        _settlementPlace = settlementPlace;
    }

    public string ProviderName => "АТОЛ Native API · USB";
    public bool IsTestProvider => false;
    public bool IsAvailable => _runtime.IsCompatible;

    public static AtolNativeFiscalProvider? TryCreateFromSettings()
    {
        InitializationDiagnostic = "Проверка конфигурации Native API...";
        ConnectionDiagnostic = "USB-соединение с ККТ ещё не проверялось.";
        try
        {
            var settings = SettingsRepository.GetAll();
            string Get(string key) => settings.TryGetValue(key, out var value) ? value.Trim() : string.Empty;
            if (Get("AtolNativeFiscalProviderEnabled") != "1")
            {
                InitializationDiagnostic = "Native API отключён в настройках ККТ. Включите Native API и перезапустите Феникс-Баган.";
                return null;
            }

            var deviceIdentity = Get("AtolDeviceId");
            var taxSystem = Get("FiscalTaxSystem");
            var vatMode = Get("FiscalVatMode");
            var subjectType = Get("FiscalSubjectType");
            var operatorName = Get("AtolOperatorName");
            var operatorInn = Get("AtolOperatorInn");
            var address = Get("AtolSettlementAddress");
            var place = Get("AtolSettlementPlace");
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(deviceIdentity)) missing.Add("идентификатор ККТ");
            if (string.IsNullOrWhiteSpace(taxSystem)) missing.Add("система налогообложения");
            if (string.IsNullOrWhiteSpace(vatMode)) missing.Add("ставка НДС");
            if (string.IsNullOrWhiteSpace(subjectType)) missing.Add("предмет расчёта");
            if (string.IsNullOrWhiteSpace(operatorName)) missing.Add("кассир");
            if (string.IsNullOrWhiteSpace(address)) missing.Add("адрес расчётов");
            if (missing.Count > 0)
            {
                InitializationDiagnostic = "Не заполнены обязательные параметры: " + string.Join(", ", missing) + ".";
                return null;
            }

            _ = MapTaxSystem(taxSystem);
            _ = MapVat(vatMode);
            _ = MapSubject(subjectType);
            var runtime = AtolNativeApiRuntime.Find();
            InitializationDiagnostic = "Комплект ATOL Native API найден; архитектура DLL совместима с процессом " +
                (Environment.Is64BitProcess ? "x64" : "x86") + ". Проверяется USB-связь с ККТ.";
            return new AtolNativeFiscalProvider(runtime, deviceIdentity, taxSystem, vatMode,
                subjectType, operatorName, operatorInn, address, place);
        }
        catch (Exception ex)
        {
            InitializationDiagnostic = ex.GetType().Name + ": " + ex.Message;
            System.Diagnostics.Trace.TraceError("ATOL Native API provider configuration is unavailable: {0}", ex);
            SystemDiagnosticsRepository.WriteEvent("ERROR", "ATOL Native API", "Не удалось инициализировать фискальный провайдер: " + ex.Message, ex);
            return null;
        }
    }

    public void ValidateConfiguration(FiscalTaxAttributesSnapshot attributes)
    {
        if (attributes.Status != "Configured" ||
            !string.Equals(attributes.TaxSystem, _taxSystem, StringComparison.Ordinal) ||
            !string.Equals(attributes.VatMode, _vatMode, StringComparison.Ordinal) ||
            !string.Equals(attributes.SubjectType, _subjectType, StringComparison.Ordinal) ||
            !string.Equals(attributes.DeviceId, _deviceIdentity, StringComparison.Ordinal) ||
            !string.Equals(attributes.OperatorName, _operatorName, StringComparison.Ordinal) ||
            !string.Equals(attributes.OperatorInn ?? string.Empty, _operatorInn, StringComparison.Ordinal))
            throw new InvalidOperationException("Налоговые реквизиты или кассир изменились после запуска FeniksBagan. Перезапустите программу после проверки настроек ККТ.");

        var settings = SettingsRepository.GetAll();
        string Get(string key) => settings.TryGetValue(key, out var value) ? value.Trim() : string.Empty;
        if (Get("AtolNativeFiscalProviderEnabled") != "1" ||
            !string.Equals(Get("AtolDeviceId"), _deviceIdentity, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolSettlementAddress"), _settlementAddress, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolSettlementPlace"), _settlementPlace, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolOperatorName"), _operatorName, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolOperatorInn"), _operatorInn, StringComparison.Ordinal) ||
            !string.Equals(Get("FiscalTaxSystem"), _taxSystem, StringComparison.Ordinal) ||
            !string.Equals(Get("FiscalVatMode"), _vatMode, StringComparison.Ordinal) ||
            !string.Equals(Get("FiscalSubjectType"), _subjectType, StringComparison.Ordinal))
            throw new InvalidOperationException("Настройки Native API или налоговые реквизиты изменились. Перезапустите FeniksBagan.");
    }

    private NativeApiSession GetSession()
    {
        if (_session is { IsOpen: true }) return _session;
        ResetSession();
        _session = _runtime.OpenSession();
        return _session;
    }

    private void ResetSession()
    {
        var current = _session;
        _session = null;
        try { current?.Dispose(); } catch { }
    }

    public AtolShiftStatus GetShiftStatus()
    {
        lock (_sync)
        {
            try
            {
                // Connection diagnostics must not execute a JSON task. validateJson()
                // depends on the vendor json_{type}.js script set and can fail with
                // validateTask() missing even when USB and queryData work correctly.
                // ReadShiftState uses the native queryData API and is read-only.
                var session = GetSession();
                var shift = session.ReadShiftState();
                var isOpen = shift.State switch
                {
                    var value when value == shift.Closed => false,
                    var value when value == shift.Opened || value == shift.Expired => true,
                    _ => (bool?)null
                };
                var expired = shift.State == shift.Expired;
                ConnectionDiagnostic = "USB: СВЯЗЬ УСТАНОВЛЕНА. ККТ отвечает через Native API; " +
                    "состояние смены получено read-only queryData: " +
                    (isOpen == true ? "открыта" : isOpen == false ? "закрыта" : "не определена") +
                    ", номер " + shift.Number.ToString(CultureInfo.InvariantCulture) +
                    (expired ? ". ВНИМАНИЕ: смена истекла." : ". Готовность ФН и JSON-скриптов отдельно не проверялась.");
                return new AtolShiftStatus(true, isOpen, ProviderName, _deviceIdentity,
                    shift.Number.ToString(CultureInfo.InvariantCulture), OpenedAt: shift.DateTime,
                    Error: expired ? "expired" : null);
            }
            catch (Exception ex)
            {
                ResetSession();
                ConnectionDiagnostic = "USB: СВЯЗЬ НЕ ПОДТВЕРЖДЕНА. " + ex.GetType().Name + ": " + ex.Message;
                return new AtolShiftStatus(false, null, ProviderName, _deviceIdentity, Error: ex.Message);
            }
        }
    }

    /// <summary>
    /// Performs read-only checks for the fiscal pipeline. It queries device status
    /// through Native API and validates (but does not execute) a harmless JSON task.
    /// No receipt, payment, shift, or other fiscal document is created.
    /// </summary>
    public (bool Success, string Details) RunReadOnlyFiscalDiagnostics()
    {
        lock (_sync)
        {
            try
            {
                var session = GetSession();
                var shift = session.ReadShiftState();
                var readinessError = session.GetDeviceReadinessError();
                if (readinessError is not null)
                    return (false, "Native API и USB отвечают; смена " +
                        shift.Number.ToString(CultureInfo.InvariantCulture) +
                        ". Проверка готовности ККТ/ФН не пройдена: " + readinessError);

                try
                {
                    // validateJson only checks the task and required script availability.
                    // It does not call processJson and cannot register a fiscal document.
                    session.ValidateJsonTask("{\\"type\\":\\"getDeviceStatus\\"}");
                }
                catch (Exception ex)
                {
                    return (false, "USB, queryData и состояние ККТ/ФН доступны, но проверка JSON-сценария " +
                        "getDeviceStatus через validateJson завершилась ошибкой: " +
                        ex.GetType().Name + ": " + ex.Message);
                }

                return (true, "Native API отвечает; смена " +
                    shift.Number.ToString(CultureInfo.InvariantCulture) +
                    "; состояние ККТ/ФН получено через queryData; JSON-сценарий getDeviceStatus успешно прошёл validateJson. " +
                    "Фискальные документы не создавались. Проверка полного сценария продажи ещё не выполнялась.");
            }
            catch (Exception ex)
            {
                ResetSession();
                return (false, "Безопасная проверка фискального канала завершилась ошибкой: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    public FiscalShiftCommandResult OpenShift()
    {
        lock (_sync)
        {
            var before = GetShiftStatus();
            if (!before.IsAvailable || before.IsOpen is null)
                return new FiscalShiftCommandResult(false, before, Error: before.Error ?? "Состояние смены неизвестно.");
            if (before.IsOpen == true && before.Error is null)
                return new FiscalShiftCommandResult(true, before);
            if (before.IsOpen == true && before.Error != "expired")
                return new FiscalShiftCommandResult(false, before, Error: before.Error ?? "Смена уже открыта, но ККТ не готова.");

            if (before.Error == "expired")
            {
                var closed = CloseShift();
                if (!closed.Confirmed)
                    return new FiscalShiftCommandResult(false, closed.Status,
                        Error: closed.Error ?? "Не удалось закрыть просроченную смену.");
            }

            try
            {
                var session = GetSession();
                var readinessError = session.GetDeviceReadinessError();
                if (readinessError is not null)
                    return new FiscalShiftCommandResult(false, GetShiftStatus(), Error: readinessError);

                var documentState = session.OpenShiftNative(_operatorName, _operatorInn);
                var document = session.ReadRecentDocuments(1).FirstOrDefault();
                var after = GetShiftStatus();
                var confirmed = documentState.Closed && after.IsAvailable &&
                    after.IsOpen == true && after.Error is null &&
                    !string.IsNullOrWhiteSpace(document.Number) &&
                    !string.IsNullOrWhiteSpace(document.FiscalSign);
                var printWarning = documentState.Printed ? null :
                    "Отчёт об открытии смены закрыт в ФН, но не подтверждена его печать. Повторно открывать смену нельзя; проверьте печать ККТ.";
                return new FiscalShiftCommandResult(confirmed, after, document.Number,
                    document.FiscalSign, confirmed ? printWarning : "АТОЛ не подтвердил закрытие документа открытия смены и состояние смены.");
            }
            catch (Exception ex)
            {
                ResetSession();
                return new FiscalShiftCommandResult(false, GetShiftStatus(), Error: ex.Message);
            }
        }
    }

    public FiscalShiftCommandResult CloseShift()
    {
        lock (_sync)
        {
            var before = GetShiftStatus();
            if (!before.IsAvailable || before.IsOpen is null)
                return new FiscalShiftCommandResult(false, before, Error: before.Error ?? "Состояние смены неизвестно.");
            if (before.IsOpen == false)
                return new FiscalShiftCommandResult(true, before);
            if (!string.IsNullOrWhiteSpace(before.Error) && before.Error != "expired")
                return new FiscalShiftCommandResult(false, before, Error: before.Error);

            try
            {
                var session = GetSession();
                var readinessError = session.GetDeviceReadinessError();
                if (readinessError is not null)
                    return new FiscalShiftCommandResult(false, before, Error: readinessError);

                var documentState = session.CloseShiftNative(_operatorName, _operatorInn);
                var document = session.ReadRecentDocuments(1).FirstOrDefault();
                var after = GetShiftStatus();
                var confirmed = documentState.Closed && after.IsAvailable &&
                    after.IsOpen == false &&
                    !string.IsNullOrWhiteSpace(document.Number) &&
                    !string.IsNullOrWhiteSpace(document.FiscalSign);
                var printWarning = documentState.Printed ? null :
                    "Отчёт о закрытии смены закрыт в ФН, но не подтверждена его печать. Смена уже закрыта; не повторяйте закрытие.";
                return new FiscalShiftCommandResult(confirmed, after, document.Number,
                    document.FiscalSign, confirmed ? printWarning : "АТОЛ не подтвердил закрытие документа и состояние смены.");
            }
            catch (Exception ex)
            {
                ResetSession();
                return new FiscalShiftCommandResult(false, GetShiftStatus(), Error: ex.Message);
            }
        }
    }

    public FiscalProviderResult Send(FiscalOperationSnapshot snapshot)
    {
        lock (_sync)
        {
            if (snapshot.Document is null)
                return Unknown("SNAPSHOT_MISSING", "Фискальный снимок не содержит документа.");

            var marker = CreateOperationMarker(snapshot.OperationKey, FiscalRepository.ComputeSnapshotHash(snapshot.PayloadJson));
            var attempted = false;
            NativeApiSession? session = null;
            try
            {
                session = GetSession();
                ValidateConfiguration(snapshot.Document.TaxAttributes);
                var readinessError = GetDeviceReadinessError(session.ExecuteJsonTask(
                    JsonSerializer.Serialize(new { type = "getDeviceStatus" })));
                if (readinessError is not null)
                    return new FiscalProviderResult(FiscalProviderResultKind.Rejected, "ATOL_NOT_READY",
                        readinessError, DefinitelyNotCreated: true);

                var envelope = AtolWebRequestsFiscalProvider.BuildRequestPayload(snapshot.Document,
                    _deviceIdentity, marker, _taxSystem, _vatMode, _subjectType, _operatorName,
                    _operatorInn, _settlementAddress, _settlementPlace);
                var task = BuildNativeTask(envelope, marker);
                try
                {
                    session.ValidateJsonTask(task);
                }
                catch (Exception ex)
                {
                    return new FiscalProviderResult(FiscalProviderResultKind.Rejected,
                        "ATOL_NATIVE_JSON_REJECTED", ex.Message, DefinitelyNotCreated: true);
                }

                attempted = true;
                var resultJson = session.ExecuteValidatedJsonTask(task);
                var document = ParseFiscalDocument(resultJson);
                if (string.IsNullOrWhiteSpace(document.FiscalDocumentNumber) ||
                    string.IsNullOrWhiteSpace(document.FiscalSign))
                    return Unknown("ATOL_NATIVE_RESULT_INCOMPLETE",
                        "Драйвер выполнил задание, но не вернул номер ФД и ФПД. Повторная отправка запрещена.", resultJson);

                var printWarning = TryContinuePrintIfNeeded(session, resultJson);
                return new FiscalProviderResult(FiscalProviderResultKind.Confirmed,
                    ErrorCode: printWarning is null ? null : "ATOL_NOT_PRINTED",
                    ErrorMessage: printWarning, Document: document, ResponsePayload: resultJson);
            }
            catch (Exception ex)
            {
                if (attempted)
                {
                    var recovered = session is null ? null : TryReadLastDocument(session, marker);
                    if (recovered is not null)
                        return new FiscalProviderResult(FiscalProviderResultKind.Confirmed,
                            Document: recovered, ResponsePayload: "Восстановлено по реквизиту операции 1191.");
                    var diagnostic = session is null ? ex.Message : TryReadLastDocumentDiagnostic(session);
                    ResetSession();
                    return Unknown("ATOL_NATIVE_RESULT_UNKNOWN",
                        "Результат прямой фискализации неоднозначен. Автоматический повтор запрещён; требуется сверка последнего документа ФН. " + ex.Message,
                        diagnostic);
                }
                ResetSession();
                return new FiscalProviderResult(FiscalProviderResultKind.Rejected,
                    "ATOL_NATIVE_PRECHECK_FAILED", ex.Message, DefinitelyNotCreated: true);
            }
        }
    }

    public FiscalProviderCheckResult CheckResult(string operationKey, string snapshotHash)
    {
        lock (_sync)
        {
            var marker = CreateOperationMarker(operationKey, snapshotHash);
            try
            {
                var session = GetSession();
                var recovered = TryReadLastDocument(session, marker);
                if (recovered is not null)
                    return new FiscalProviderCheckResult(FiscalProviderCheckKind.Confirmed,
                        recovered, ResponsePayload: "Найден документ ФН с совпадающим реквизитом операции 1191.");

                return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                    ErrorCode: "ATOL_NATIVE_RESULT_NOT_CORRELATED",
                    ErrorMessage: "В последнем документе ФН не найден маркер этой операции. Повторная фискализация запрещена.",
                    ResponsePayload: TryReadLastDocumentDiagnostic(session));
            }
            catch (Exception ex)
            {
                ResetSession();
                return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                    ErrorCode: "ATOL_NATIVE_CHECK_FAILED", ErrorMessage: ex.Message);
            }
        }
    }

    internal static string BuildNativeTask(string envelope, string marker)
    {
        var root = JsonNode.Parse(envelope) as JsonObject
            ?? throw new InvalidOperationException("Не удалось разобрать фискальный пакет АТОЛ.");
        var request = root["request"] as JsonArray;
        var task = request is { Count: > 0 } ? request[0] as JsonObject : null;
        if (task is null)
            throw new InvalidOperationException("Фискальный пакет АТОЛ не содержит задания.");

        var items = task["items"] as JsonArray;
        if (items is null || items.Count == 0)
            throw new InvalidOperationException("Фискальный документ не содержит товарных позиций.");
        JsonObject? markerTarget = null;
        foreach (var node in items)
        {
            if (node is not JsonObject item)
                throw new InvalidOperationException("Неверный формат товарной позиции фискального документа.");
            var hasAttribute = item.TryGetPropertyValue("additionalAttribute", out var attribute) &&
                attribute is not null &&
                !(attribute is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var existing) &&
                  string.IsNullOrWhiteSpace(existing));
            if (!hasAttribute && markerTarget is null) markerTarget = item;
        }
        if (markerTarget is null)
            throw new InvalidOperationException("Нельзя безопасно добавить маркер сверки: у всех позиций уже заполнен дополнительный реквизит 1191.");
        // Preserve existing item attributes. Store the recovery marker only on the first free position.
        markerTarget["additionalAttribute"] = marker;
        markerTarget["additionalAttributePrint"] = false;
        return task.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static FiscalDocumentResult ParseFiscalDocument(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("fiscalParams", out var fiscal))
            throw new InvalidOperationException("АТОЛ не вернул блок fiscalParams.");
        string? Read(string key)
        {
            if (!fiscal.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }
        return new FiscalDocumentResult(Read("fiscalDocumentNumber"), Read("fiscalDocumentSign"),
            Read("fiscalReceiptNumber"), Read("shiftNumber"), Read("fiscalDocumentDateTime"),
            json, false);
    }

    private static FiscalDocumentResult? TryReadLastDocument(NativeApiSession session, string marker)
    {
        try
        {
            foreach (var candidate in session.ReadRecentDocuments(50, marker))
            {
                if (!string.Equals(candidate.Marker, marker, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(candidate.Number) || string.IsNullOrWhiteSpace(candidate.FiscalSign)) continue;
                return new FiscalDocumentResult(candidate.Number, candidate.FiscalSign, null, null,
                    candidate.DateTime?.ToString("O", CultureInfo.InvariantCulture), candidate.Raw, false);
            }
            return null;
        }
        catch { return null; }
    }

    private static string? TryReadLastDocumentDiagnostic(NativeApiSession session)
    {
        try
        {
            var documents = session.ReadRecentDocuments(1);
            return documents.Count > 0 ? documents[0].Raw : "Последний документ ФН не найден.";
        }
        catch (Exception ex) { return "Не удалось прочитать последний документ ФН: " + ex.Message; }
    }

    private static string? TryContinuePrintIfNeeded(NativeApiSession session, string resultJson)
    {
        try
        {
            using var document = JsonDocument.Parse(resultJson);
            if (!document.RootElement.TryGetProperty("warnings", out var warnings) ||
                !warnings.TryGetProperty("notPrinted", out var notPrinted) ||
                notPrinted.ValueKind != JsonValueKind.True)
                return null;

            try
            {
                session.ExecuteJsonCommand("{\"type\":\"continuePrint\"}");
                return null;
            }
            catch (Exception ex)
            {
                return "Фискальный документ уже закрыт в ФН, но не допечатан. Исправьте проблему с бумагой/печатью и выполните допечатку. Повторно проводить продажу или возврат нельзя. " + ex.Message;
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? GetDeviceReadinessError(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("deviceStatus", out var status))
            return "АТОЛ не вернул состояние устройства ККТ.";
        if (ReadBoolean(status, "blocked") != false)
            return "ККТ заблокирована либо не удалось проверить признак блокировки.";
        if (ReadBoolean(status, "fiscal") != true || ReadBoolean(status, "fnFiscal") != true ||
            ReadBoolean(status, "fnPresent") != true)
            return "ККТ или фискальный накопитель не находятся в рабочем фискальном режиме.";
        if (ReadBoolean(status, "paperPresent") != true)
            return "В ККТ отсутствует чековая лента.";
        return null;
    }

    private static bool? ReadBoolean(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    internal static string CreateOperationMarker(string operationKey, string snapshotHash)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(operationKey + "|" + snapshotHash));
        return "FB" + Convert.ToHexString(hash.AsSpan(0, 15));
    }

    private static string MapTaxSystem(string value) => value switch
    {
        "osn" => "osn",
        "patent" => "patent",
        "usn_income" => "usnIncome",
        "usn_income_outcome" => "usnIncomeOutcome",
        "esn" => "esn",
        _ => throw new InvalidOperationException("Неподдерживаемая система налогообложения: " + value)
    };

    private static string MapVat(string value) => value switch
    {
        "none" or "vat0" or "vat5" or "vat7" or "vat10" or "vat20" or "vat22" => value,
        _ => throw new InvalidOperationException("Неподдерживаемая ставка НДС: " + value)
    };

    private static string MapSubject(string value) => value switch
    {
        "commodity" or "product" or "service" or "job" => value,
        _ => throw new InvalidOperationException("Неподдерживаемый предмет расчёта: " + value)
    };

    private static FiscalProviderResult Unknown(string code, string message, string? payload = null) =>
        new(FiscalProviderResultKind.Unknown, code, message, ResponsePayload: payload);

    public void Dispose()
    {
        lock (_sync) ResetSession();
    }

    private sealed class AtolNativeApiRuntime
    {
        private readonly string _nativePath;
        private readonly string _wrapperPath;
        private AtolNativeApiRuntime(string nativePath, string wrapperPath)
        {
            _nativePath = nativePath;
            _wrapperPath = wrapperPath;
        }

        public bool IsCompatible => File.Exists(_nativePath) && File.Exists(_wrapperPath) &&
            ReadPeMachine(_nativePath) == (Environment.Is64BitProcess ? "x64" : "x86");

        public static AtolNativeApiRuntime Find()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
            var candidates = new List<AtolNativeApiRuntime>();
            foreach (var root in roots)
            {
                var kktRoot = Path.Combine(root, "ATOL", "Drivers10", "KKT");
                var native = Path.Combine(kktRoot, "fptr10.dll");
                var wrapper = Path.Combine(kktRoot, "langs", "netcore", "Atol.Drivers10.Fptr.dll");
                if (File.Exists(native) && File.Exists(wrapper))
                    candidates.Add(new AtolNativeApiRuntime(native, wrapper));
            }
            var compatible = candidates.FirstOrDefault(x => x.IsCompatible);
            if (compatible is not null) return compatible;
            if (candidates.Count == 0)
                throw new FileNotFoundException("Не найден комплект fptr10.dll и Atol.Drivers10.Fptr.dll в ATOL\\Drivers10\\KKT.");
            throw new BadImageFormatException("Разрядность fptr10.dll не совпадает с разрядностью FeniksBagan. Нужна согласованная сборка x86 или x64.");
        }

        public NativeApiSession OpenSession() => new(_nativePath, _wrapperPath);

        private static string ReadPeMachine(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt16() != 0x5A4D) return "unknown";
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset > stream.Length - 6) return "unknown";
            stream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return "unknown";
            return reader.ReadUInt16() switch
            {
                0x014c => "x86",
                0x8664 => "x64",
                _ => "unknown"
            };
        }
    }

    private sealed class NativeApiSession : IDisposable
    {
        private readonly object _fptr;
        private readonly Type _apiType;
        private readonly Type _constants;
        private bool _opened;
        public bool IsOpen => _opened;

        public NativeApiSession(string nativePath, string wrapperPath)
        {
            var assembly = Assembly.LoadFrom(wrapperPath);
            var fptrType = assembly.GetType("Atol.Drivers10.Fptr.Fptr", throwOnError: true)!;
            _apiType = assembly.GetType("Atol.Drivers10.Fptr.IFptr", throwOnError: true)!;
            _constants = assembly.GetTypes().First(type =>
                type.Name == "Constants" && type.Namespace == "Atol.Drivers10.Fptr");
            _fptr = Activator.CreateInstance(fptrType, nativePath)
                ?? throw new InvalidOperationException("Не удалось создать экземпляр драйвера АТОЛ.");
            try
            {
                var portSetting = Constant("LIBFPTR_SETTING_PORT");
                var usbPort = Constant("LIBFPTR_PORT_USB");
                Check("setSingleSetting", portSetting, Convert.ToString(usbPort, CultureInfo.InvariantCulture)!);
                Check("applySingleSettings");
                Check("open");
                _opened = true;
            }
            catch
            {
                try { Call("close"); } catch { }
                try { Call("destroy"); } catch { }
                throw;
            }
        }

        public string ExecuteJsonTask(string task)
        {
            ValidateJsonTask(task);
            return ExecuteValidatedJsonTask(task);
        }

        public void ValidateJsonTask(string task)
        {
            SetParam(Constant("LIBFPTR_PARAM_JSON_DATA"), task);
            Check("validateJson");
        }

        public string ExecuteValidatedJsonTask(string task)
        {
            SetParam(Constant("LIBFPTR_PARAM_JSON_DATA"), task);
            Check("processJson");
            return Convert.ToString(Call("getParamString", Constant("LIBFPTR_PARAM_JSON_DATA")),
                CultureInfo.InvariantCulture) ?? throw new InvalidOperationException("АТОЛ не вернул результат JSON-задания.");
        }

        public void ExecuteJsonCommand(string task)
        {
            ValidateJsonTask(task);
            SetParam(Constant("LIBFPTR_PARAM_JSON_DATA"), task);
            Check("processJson");
        }

        public (int State, int Number, int Closed, int Opened, int Expired, DateTime? DateTime) ReadShiftState()
        {
            SetParam(Constant("LIBFPTR_PARAM_DATA_TYPE"), Constant("LIBFPTR_DT_SHIFT_STATE"));
            Check("queryData");
            var state = Convert.ToInt32(Call("getParamInt", Constant("LIBFPTR_PARAM_SHIFT_STATE")), CultureInfo.InvariantCulture);
            var number = Convert.ToInt32(Call("getParamInt", Constant("LIBFPTR_PARAM_SHIFT_NUMBER")), CultureInfo.InvariantCulture);
            DateTime? dateTime = null;
            try
            {
                var value = Call("getParamDateTime", Constant("LIBFPTR_PARAM_DATE_TIME"));
                if (value is DateTime date) dateTime = date;
            }
            catch { }
            return (state, number, ConstantInt("LIBFPTR_SS_CLOSED"),
                ConstantInt("LIBFPTR_SS_OPENED"), ConstantInt("LIBFPTR_SS_EXPIRED"), dateTime);
        }

        public string? GetDeviceReadinessError()
        {
            SetParam(Constant("LIBFPTR_PARAM_DATA_TYPE"), Constant("LIBFPTR_DT_STATUS"));
            Check("queryData");
            if (ReadBool("LIBFPTR_PARAM_BLOCKED") != false)
                return "ККТ заблокирована либо не удалось проверить признак блокировки.";
            if (ReadBool("LIBFPTR_PARAM_FISCAL") != true ||
                ReadBool("LIBFPTR_PARAM_FN_FISCAL") != true ||
                ReadBool("LIBFPTR_PARAM_FN_PRESENT") != true)
                return "ККТ не фискализирована, ФН не фискализирован или фискальный накопитель не обнаружен.";
            if (ReadBool("LIBFPTR_PARAM_RECEIPT_PAPER_PRESENT") != true)
                return "В ККТ отсутствует чековая лента или драйвер не подтвердил её наличие.";
            return null;
        }

        public (bool Closed, bool Printed) OpenShiftNative(string operatorName, string operatorInn)
        {
            LoginOperator(operatorName, operatorInn);
            Check("openShift");
            return CompletePendingDocument();
        }

        public (bool Closed, bool Printed) CloseShiftNative(string operatorName, string operatorInn)
        {
            LoginOperator(operatorName, operatorInn);
            SetParam(Constant("LIBFPTR_PARAM_REPORT_TYPE"), Constant("LIBFPTR_RT_CLOSE_SHIFT"));
            Check("report");
            return CompletePendingDocument();
        }

        private void LoginOperator(string operatorName, string operatorInn)
        {
            // ATOL Native API documents cashier name as parameter 1021 and INN as 1203.
            SetParam(1021, operatorName);
            if (!string.IsNullOrWhiteSpace(operatorInn))
                SetParam(1203, operatorInn);
            Check("operatorLogin");
        }

        private (bool Closed, bool Printed) CompletePendingDocument()
        {
            Check("checkDocumentClosed");
            var closed = ReadBool("LIBFPTR_PARAM_DOCUMENT_CLOSED") == true;
            var printed = ReadBool("LIBFPTR_PARAM_DOCUMENT_PRINTED") == true;
            if (!closed)
                throw new InvalidOperationException("АТОЛ не подтвердил закрытие фискального отчёта. Повтор операции запрещён до проверки состояния ККТ и ФН.");

            if (!printed)
            {
                try
                {
                    Check("continuePrint");
                    Check("checkDocumentClosed");
                    printed = ReadBool("LIBFPTR_PARAM_DOCUMENT_PRINTED") == true;
                }
                catch
                {
                    // The fiscal document may already be closed in FN. Never repeat the fiscal command.
                    printed = false;
                }
            }
            return (closed, printed);
        }

        private bool? ReadBool(string parameterName)
        {
            var value = Call("getParamBool", Constant(parameterName));
            return value is bool result ? result : value is null ? null :
                Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        }

        public IReadOnlyList<(string? Number, string? FiscalSign, string? Marker, DateTime? DateTime, string Raw)> ReadRecentDocuments(int maximum, string? expectedMarker = null)
        {
            var documents = new List<(string? Number, string? FiscalSign, string? Marker, DateTime? DateTime, string Raw)>();
            SetParam(Constant("LIBFPTR_PARAM_FN_DATA_TYPE"), Constant("LIBFPTR_FNDT_LAST_DOCUMENT"));
            Check("fnQueryData");
            var lastNumber = Convert.ToInt32(Call("getParamInt", Constant("LIBFPTR_PARAM_DOCUMENT_NUMBER")), CultureInfo.InvariantCulture);
            for (var offset = 0; offset < Math.Clamp(maximum, 1, 100); offset++)
            {
                var number = lastNumber - offset;
                if (number <= 0) break;
                try
                {
                    if (offset > 0)
                    {
                        SetParam(Constant("LIBFPTR_PARAM_FN_DATA_TYPE"), Constant("LIBFPTR_FNDT_DOCUMENT_BY_NUMBER"));
                        SetParam(Constant("LIBFPTR_PARAM_DOCUMENT_NUMBER"), number);
                        Check("fnQueryData");
                    }
                    var actualNumber = Convert.ToString(Call("getParamInt", Constant("LIBFPTR_PARAM_DOCUMENT_NUMBER")), CultureInfo.InvariantCulture);
                    var sign = Convert.ToString(Call("getParamString", Constant("LIBFPTR_PARAM_FISCAL_SIGN")), CultureInfo.InvariantCulture);
                    var dateValue = Call("getParamDateTime", Constant("LIBFPTR_PARAM_DATE_TIME"));
                    var date = dateValue is DateTime dateTime ? dateTime : (DateTime?)null;
                    var marker = ReadDocumentMarker(number, expectedMarker);
                    var raw = JsonSerializer.Serialize(new { documentNumber = actualNumber, fiscalSign = sign, marker, dateTime = date });
                    documents.Add((actualNumber, sign, marker, date, raw));
                }
                catch
                {
                    // A missing/unreadable older document is not evidence that the operation was not created.
                }
            }
            return documents;
        }

        private string? ReadDocumentMarker(int documentNumber, string? expectedMarker)
        {
            SetParam(Constant("LIBFPTR_PARAM_RECORDS_TYPE"), Constant("LIBFPTR_RT_FN_DOCUMENT_TLVS"));
            SetParam(Constant("LIBFPTR_PARAM_DOCUMENT_NUMBER"), documentNumber);
            Check("beginReadRecords");
            var recordsId = Convert.ToString(Call("getParamString", Constant("LIBFPTR_PARAM_RECORDS_ID")), CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(recordsId))
                throw new InvalidOperationException("АТОЛ не вернул идентификатор чтения записей ФН.");

            try
            {
                while (true)
                {
                    SetParam(Constant("LIBFPTR_PARAM_RECORDS_ID"), recordsId);
                    var next = Call("readNextRecord");
                    if (next is null || Convert.ToInt32(next, CultureInfo.InvariantCulture) != 0) break;
                    var tagNumber = Convert.ToInt32(Call("getParamInt", Constant("LIBFPTR_PARAM_TAG_NUMBER")), CultureInfo.InvariantCulture);
                    if (tagNumber != 1191) continue;
                    var value = Convert.ToString(Call("getParamString", Constant("LIBFPTR_PARAM_TAG_VALUE")), CultureInfo.InvariantCulture);
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    if (expectedMarker is null || string.Equals(value, expectedMarker, StringComparison.Ordinal))
                        return value;
                }
                return null;
            }
            finally
            {
                try
                {
                    SetParam(Constant("LIBFPTR_PARAM_RECORDS_ID"), recordsId);
                    Call("endReadRecords");
                }
                catch { }
            }
        }

        private object Constant(string name)
        {
            var field = _constants.GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (field is not null) return field.GetRawConstantValue() ?? field.GetValue(null) ?? throw new InvalidOperationException("Константа АТОЛ пуста: " + name);
            var property = _constants.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (property is not null) return property.GetValue(null) ?? throw new InvalidOperationException("Константа АТОЛ пуста: " + name);
            throw new MissingMemberException(_constants.FullName, name);
        }

        private int ConstantInt(string name) => Convert.ToInt32(Constant(name), CultureInfo.InvariantCulture);

        private void SetParam(object key, object value) => Check("setParam", key, value);

        private void Check(string name, params object[] args)
        {
            var result = Call(name, args);
            if (result is not null && Convert.ToInt32(result, CultureInfo.InvariantCulture) < 0)
                throw new InvalidOperationException("АТОЛ: " + ErrorDescription());
        }

        private string ErrorDescription()
        {
            try { return Convert.ToString(Call("errorDescription"), CultureInfo.InvariantCulture) ?? "ошибка драйвера"; }
            catch { return "ошибка драйвера"; }
        }

        private object? Call(string name, params object[] args)
        {
            var methods = _apiType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(method => method.Name == name && method.GetParameters().Length == args.Length);
            foreach (var method in methods)
            {
                try
                {
                    var parameters = method.GetParameters();
                    var converted = new object?[args.Length];
                    for (var index = 0; index < args.Length; index++)
                    {
                        var targetType = Nullable.GetUnderlyingType(parameters[index].ParameterType) ?? parameters[index].ParameterType;
                        converted[index] = targetType.IsInstanceOfType(args[index])
                            ? args[index]
                            : Convert.ChangeType(args[index], targetType, CultureInfo.InvariantCulture);
                    }
                    return method.Invoke(_fptr, converted);
                }
                catch (InvalidCastException) { }
                catch (FormatException) { }
                catch (ArgumentException) { }
                catch (TargetInvocationException ex)
                {
                    throw new InvalidOperationException(ex.InnerException?.Message ?? ex.Message, ex.InnerException ?? ex);
                }
            }
            throw new MissingMethodException(_fptr.GetType().FullName, name + "(" + args.Length + " args)");
        }

        public void Dispose()
        {
            if (!_opened)
            {
                try { Call("destroy"); } catch { }
                return;
            }
            try { Call("close"); } catch { }
            _opened = false;
            try { Call("destroy"); } catch { }
        }
    }
}