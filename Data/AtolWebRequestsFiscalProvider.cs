using System.Globalization;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FeniksBagan.Data;

/// <summary>
/// Production adapter for the local ATOL DTO 10 WebRequests queue.
/// It never retries a request after an ambiguous response; the fiscal coordinator reconciles by the stable UUID.
/// </summary>
public sealed class AtolWebRequestsFiscalProvider : IFiscalProvider, IFiscalShiftProvider, IFiscalConfigurationValidator, IDisposable
{
    private readonly HttpClient _client;
    private readonly Uri _apiBase;
    private readonly string _deviceId;
    private readonly string _login;
    private readonly byte[] _passwordFingerprint;
    private readonly string _taxSystem;
    private readonly string _vatMode;
    private readonly string _subjectType;
    private readonly string _operatorName;
    private readonly string _operatorInn;
    private readonly string _settlementAddress;
    private readonly string _settlementPlace;
    private readonly bool _ownsClient;

    private AtolWebRequestsFiscalProvider(
        Uri apiBase, string deviceId, string login, string password,
        string taxSystem, string vatMode, string subjectType,
        string operatorName, string operatorInn, string settlementAddress,
        string settlementPlace, HttpClient? client = null)
    {
        _apiBase = apiBase;
        _deviceId = deviceId;
        _login = login;
        _passwordFingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        _taxSystem = taxSystem;
        _vatMode = vatMode;
        _subjectType = subjectType;
        _operatorName = operatorName;
        _operatorInn = operatorInn;
        _settlementAddress = settlementAddress;
        _settlementPlace = settlementPlace;
        _client = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _ownsClient = client is null;
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(login + ":" + password));
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));

    public string ProviderName => "ATOL WebRequests";
    public bool IsTestProvider => false;

    public void ValidateConfiguration(FiscalTaxAttributesSnapshot attributes)
    {
        if (attributes.Status != "Configured" ||
            !string.Equals(attributes.TaxSystem, _taxSystem, StringComparison.Ordinal) ||
            !string.Equals(attributes.VatMode, _vatMode, StringComparison.Ordinal) ||
            !string.Equals(attributes.SubjectType, _subjectType, StringComparison.Ordinal) ||
            !string.Equals(attributes.DeviceId, _deviceId, StringComparison.Ordinal) ||
            !string.Equals(attributes.OperatorName, _operatorName, StringComparison.Ordinal) ||
            !string.Equals(attributes.OperatorInn ?? string.Empty, _operatorInn, StringComparison.Ordinal))
            throw new InvalidOperationException("Налоговые реквизиты или кассир изменились после запуска FeniksBagan. Перезапустите программу после проверки настроек ККТ.");

        var settings = SettingsRepository.GetAll();
        string Get(string key) => settings.TryGetValue(key, out var value) ? value.Trim() : string.Empty;
        if (Get("AtolFiscalProviderEnabled") != "1" ||
            !string.Equals(Get("AtolHost"), _apiBase.Host, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Get("AtolDeviceId"), _deviceId, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolAuthUser"), _login, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolSettlementAddress"), _settlementAddress, StringComparison.Ordinal) ||
            !string.Equals(Get("AtolSettlementPlace"), _settlementPlace, StringComparison.Ordinal) ||
            !int.TryParse(Get("AtolPort"), NumberStyles.None, CultureInfo.InvariantCulture, out var currentPort) ||
            currentPort != _apiBase.Port)
            throw new InvalidOperationException("Параметры подключения АТОЛ изменились. Перезапустите FeniksBagan для применения новой конфигурации.");

        var protectedPassword = Get("AtolAuthPasswordProtected");
        if (string.IsNullOrWhiteSpace(protectedPassword))
            throw new InvalidOperationException("Пароль WebRequests отсутствует. Повторно сохраните настройки ККТ.");
        var currentPassword = Encoding.UTF8.GetString(ProtectedData.Unprotect(
            Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser));
        var currentFingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(currentPassword));
        if (!CryptographicOperations.FixedTimeEquals(_passwordFingerprint, currentFingerprint))
            throw new InvalidOperationException("Пароль WebRequests изменён. Перезапустите FeniksBagan.");
    }

    public bool IsAvailable
    {
        get
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var server = _client.GetAsync(new Uri(_apiBase, "serverInfo"), timeout.Token).GetAwaiter().GetResult();
                if (!server.IsSuccessStatusCode) return false;
                using var device = _client.GetAsync(new Uri(_apiBase, "devices/" + Uri.EscapeDataString(_deviceId)), timeout.Token).GetAwaiter().GetResult();
                return device.IsSuccessStatusCode;
            }
            catch { return false; }
        }
    }

    public static AtolWebRequestsFiscalProvider? TryCreateFromSettings()
    {
        try
        {
            var settings = SettingsRepository.GetAll();
            if (!settings.TryGetValue("AtolFiscalProviderEnabled", out var enabled) || enabled != "1")
                return null;

            string Get(string key) => settings.TryGetValue(key, out var value) ? value.Trim() : string.Empty;
            var host = Get("AtolHost");
            if (!IsLoopbackHost(host)) throw new InvalidOperationException("Basic Auth по HTTP разрешён только для локального WebRequests: localhost, 127.0.0.1 или ::1.");
            var portText = Get("AtolPort");
            var deviceId = Get("AtolDeviceId");
            var login = Get("AtolAuthUser");
            var protectedPassword = Get("AtolAuthPasswordProtected");
            if (string.IsNullOrWhiteSpace(host) || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port is < 1 or > 65535 || string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(login) ||
                string.IsNullOrWhiteSpace(protectedPassword))
                return null;

            var password = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser));
            var taxSystem = Get("FiscalTaxSystem");
            var vatMode = Get("FiscalVatMode");
            var subjectType = Get("FiscalSubjectType");
            var operatorName = Get("AtolOperatorName");
            var settlementAddress = Get("AtolSettlementAddress");
            if (string.IsNullOrWhiteSpace(taxSystem) || string.IsNullOrWhiteSpace(vatMode) ||
                string.IsNullOrWhiteSpace(subjectType) || string.IsNullOrWhiteSpace(operatorName) ||
                string.IsNullOrWhiteSpace(settlementAddress))
                return null;

            _ = MapTaxSystem(taxSystem);
            _ = MapVat(vatMode);
            _ = MapSubject(subjectType);

            var uri = new UriBuilder(Uri.UriSchemeHttp, host, port, "/api/v2/").Uri;
            return new AtolWebRequestsFiscalProvider(uri, deviceId, login, password,
                taxSystem, vatMode, subjectType, operatorName, Get("AtolOperatorInn"),
                settlementAddress, Get("AtolSettlementPlace"));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("ATOL provider configuration is unavailable: {0}", ex);
            return null;
        }
    }

    public FiscalProviderResult Send(FiscalOperationSnapshot snapshot)
    {
        try
        {
            if (snapshot.Document is null)
                return Unknown("SNAPSHOT_MISSING", "Фискальный снимок не содержит документа.");
            var uuid = CreateStableUuid(snapshot.OperationKey, FiscalRepository.ComputeSnapshotHash(snapshot.PayloadJson));
            var body = BuildRequestPayload(snapshot.Document, _deviceId, uuid, _taxSystem,
                _vatMode, _subjectType, _operatorName, _operatorInn, _settlementAddress, _settlementPlace);

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_apiBase, "requests"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.ExpectContinue = false;
            using var accepted = _client.Send(request);
            var acceptedBody = accepted.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (accepted.StatusCode != HttpStatusCode.Created)
            {
                if (accepted.StatusCode == HttpStatusCode.Conflict)
                {
                    var duplicateResult = ReadQueuedResult(uuid);
                    if (duplicateResult.Kind == FiscalProviderCheckKind.Confirmed)
                        return new FiscalProviderResult(FiscalProviderResultKind.Confirmed,
                            Document: duplicateResult.Document, ResponsePayload: duplicateResult.ResponsePayload);
                    return Unknown("ATOL_DUPLICATE_UUID_UNRESOLVED",
                        "АТОЛ сообщает о повторном UUID, но существующий результат пока не подтверждён. Повторная отправка запрещена.",
                        duplicateResult.ResponsePayload ?? acceptedBody);
                }
                if ((int)accepted.StatusCode is >= 400 and < 500 && accepted.StatusCode is not HttpStatusCode.RequestTimeout)
                    return new FiscalProviderResult(FiscalProviderResultKind.Rejected, "ATOL_REQUEST_REJECTED",
                        Limit(acceptedBody), DefinitelyNotCreated: true, ResponsePayload: acceptedBody);
                return Unknown("ATOL_QUEUE_UNKNOWN", "Не удалось достоверно определить, принято ли задание АТОЛ: HTTP " +
                    (int)accepted.StatusCode + ". " + Limit(acceptedBody), acceptedBody);
            }

            var acceptedUuid = ReadString(acceptedBody, "uuid");
            if (!string.IsNullOrWhiteSpace(acceptedUuid) &&
                !string.Equals(acceptedUuid, uuid, StringComparison.OrdinalIgnoreCase))
                return Unknown("ATOL_UUID_MISMATCH", "АТОЛ вернул другой UUID задания; требуется сверка.", acceptedBody);

            for (var attempt = 0; attempt < 60; attempt++)
            {
                var check = ReadQueuedResult(uuid);
                if (check.Kind != FiscalProviderCheckKind.Unknown || !string.IsNullOrWhiteSpace(check.ErrorCode))
                {
                    if (check.Kind == FiscalProviderCheckKind.Confirmed)
                        return new FiscalProviderResult(FiscalProviderResultKind.Confirmed,
                            Document: check.Document, ResponsePayload: check.ResponsePayload);
                    if (check.Kind == FiscalProviderCheckKind.DefinitelyNotCreated)
                        return new FiscalProviderResult(FiscalProviderResultKind.Rejected, check.ErrorCode,
                            check.ErrorMessage, DefinitelyNotCreated: true, ResponsePayload: check.ResponsePayload);
                    if (!string.IsNullOrWhiteSpace(check.ErrorCode) && check.ErrorCode != "ATOL_IN_PROGRESS")
                        return Unknown(check.ErrorCode, check.ErrorMessage ?? "Результат задания АТОЛ неоднозначен.", check.ResponsePayload);
                }
                Thread.Sleep(1000);
            }
            return Unknown("ATOL_POLL_TIMEOUT", "АТОЛ не вернул окончательный результат за 60 секунд. Повторная отправка запрещена.");
        }
        catch (HttpRequestException ex) { return Unknown("ATOL_NETWORK_UNKNOWN", ex.Message); }
        catch (TaskCanceledException ex) { return Unknown("ATOL_TIMEOUT_UNKNOWN", ex.Message); }
        catch (Exception ex) { return Unknown("ATOL_PROVIDER_ERROR", ex.Message); }
    }

    public FiscalProviderCheckResult CheckResult(string operationKey, string snapshotHash)
    {
        try
        {
            var uuid = CreateStableUuid(operationKey, snapshotHash);
            return ReadQueuedResult(uuid);
        }
        catch (Exception ex)
        {
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_CHECK_FAILED", ErrorMessage: ex.Message);
        }
    }

    public AtolShiftStatus GetShiftStatus()
    {
        lock (_shiftSync)
        {
            try
            {
                var deviceJson = ExecuteAuxiliaryTask("getDeviceStatus", "atol-device-status:" + Guid.NewGuid().ToString("N"));
                var deviceError = GetDeviceReadinessError(deviceJson);
                var shiftJson = ExecuteAuxiliaryTask("getShiftStatus", "atol-shift-status:" + Guid.NewGuid().ToString("N"));
                var state = ReadShiftState(shiftJson);
                var shiftNumber = ReadShiftNumber(shiftJson);
                bool? isOpen = state switch
                {
                    "opened" or "expired" => true,
                    "closed" => false,
                    _ => null
                };
                var error = state == "expired" ? "expired" : deviceError;
                return new AtolShiftStatus(true, isOpen, ProviderName, _deviceId,
                    shiftNumber, Error: error);
            }
            catch (Exception ex)
            {
                return new AtolShiftStatus(false, null, ProviderName, _deviceId, Error: ex.Message);
            }
        }
    }

    public FiscalShiftCommandResult OpenShift()
    {
        lock (_shiftSync)
        {
            var status = GetShiftStatus();
            if (!status.IsAvailable || status.IsOpen is null)
                return new FiscalShiftCommandResult(false, status, Error: status.Error ?? "Состояние смены неизвестно.");
            if (status.IsOpen == true && status.Error is null)
                return new FiscalShiftCommandResult(true, status);
            if (status.IsOpen == true && status.Error is not null && status.Error != "expired")
                return new FiscalShiftCommandResult(false, status, Error: status.Error);
            if (status.IsOpen == true && status.Error == "expired")
            {
                var expiredClose = CloseShift();
                if (!expiredClose.Confirmed)
                    return new FiscalShiftCommandResult(false, expiredClose.Status,
                        Error: expiredClose.Error ?? "Не удалось закрыть просроченную смену.");
                status = expiredClose.Status;
            }

            try
            {
                var deviceJson = ExecuteAuxiliaryTask("getDeviceStatus", "atol-device-preopen:" + Guid.NewGuid().ToString("N"));
                var deviceError = GetDeviceReadinessError(deviceJson);
                if (deviceError is not null)
                    return new FiscalShiftCommandResult(false, status, Error: deviceError);

                var nextNumber = 1;
                if (int.TryParse(status.ShiftNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var previousNumber))
                    nextNumber = previousNumber + 1;
                var openedJson = ExecuteAuxiliaryTask("openShift",
                    "atol-shift-open:" + _deviceId + ":" + nextNumber.ToString(CultureInfo.InvariantCulture));
                var (documentNumber, fiscalSign) = ReadShiftFiscalDocument(openedJson, "открытие смены");
                var after = GetShiftStatus();
                var confirmed = after.IsAvailable && after.IsOpen == true && after.Error is null;
                if (confirmed)
                    SystemDiagnosticsRepository.WriteEvent("INFO", "ATOLShift",
                        "Фискальная смена АТОЛ открыта. № смены " + (after.ShiftNumber ?? "не определён") +
                        ", ФД " + documentNumber + ".");
                return new FiscalShiftCommandResult(confirmed, after, documentNumber, fiscalSign,
                    confirmed ? null : "АТОЛ не подтвердил открытое состояние смены после команды.");
            }
            catch (Exception ex)
            {
                return new FiscalShiftCommandResult(false, GetShiftStatus(), Error: ex.Message);
            }
        }
    }

    public FiscalShiftCommandResult CloseShift()
    {
        lock (_shiftSync)
        {
            var status = GetShiftStatus();
            if (!status.IsAvailable || status.IsOpen is null)
                return new FiscalShiftCommandResult(false, status, Error: status.Error ?? "Состояние смены неизвестно.");
            if (status.IsOpen == false)
                return new FiscalShiftCommandResult(true, status);
            if (status.Error is not null && status.Error != "expired")
                return new FiscalShiftCommandResult(false, status, Error: status.Error);

            try
            {
                var deviceJson = ExecuteAuxiliaryTask("getDeviceStatus", "atol-device-preclose:" + Guid.NewGuid().ToString("N"));
                var deviceError = GetDeviceReadinessError(deviceJson);
                if (deviceError is not null)
                    return new FiscalShiftCommandResult(false, status, Error: deviceError);

                var shiftNumber = status.ShiftNumber ?? "unknown";
                var closedJson = ExecuteAuxiliaryTask("closeShift",
                    "atol-shift-close:" + _deviceId + ":" + shiftNumber);
                var (documentNumber, fiscalSign) = ReadShiftFiscalDocument(closedJson, "закрытие смены");
                var after = GetShiftStatus();
                var confirmed = after.IsAvailable && after.IsOpen == false;
                if (confirmed)
                    SystemDiagnosticsRepository.WriteEvent("INFO", "ATOLShift",
                        "Фискальная смена АТОЛ закрыта. № смены " + shiftNumber + ", ФД " + documentNumber + ".");
                return new FiscalShiftCommandResult(confirmed, after, documentNumber, fiscalSign,
                    confirmed ? null : "АТОЛ не подтвердил закрытое состояние смены после команды.");
            }
            catch (Exception ex)
            {
                return new FiscalShiftCommandResult(false, GetShiftStatus(), Error: ex.Message);
            }
        }
    }

    private string ExecuteAuxiliaryTask(string taskType, string operationKey)
    {
        var task = new Dictionary<string, object?>
        {
            ["type"] = taskType,
            ["operator"] = new { name = _operatorName, vatin = _operatorInn }
        };
        var taskJson = JsonSerializer.Serialize(task);
        var uuid = CreateStableUuid(operationKey, FiscalRepository.ComputeSnapshotHash(taskJson));
        var envelope = JsonSerializer.Serialize(new
        {
            deviceID = _deviceId,
            uuid,
            request = new[] { task }
        });

        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_apiBase, "requests")))
        {
            request.Content = new StringContent(envelope, Encoding.UTF8, "application/json");
            using var accepted = _client.Send(request);
            var acceptedBody = accepted.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (accepted.StatusCode != HttpStatusCode.Created)
                throw new InvalidOperationException("АТОЛ не подтвердил задание " + taskType + " (HTTP " +
                    (int)accepted.StatusCode + "). " + Limit(acceptedBody));
        }

        for (var attempt = 0; attempt < 60; attempt++)
        {
            using var response = _client.GetAsync(new Uri(_apiBase, "requests/" + Uri.EscapeDataString(uuid))).GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                Thread.Sleep(500);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Не удалось получить результат задания " + taskType +
                    " АТОЛ (HTTP " + (int)response.StatusCode + "). " + Limit(body));

            using var json = JsonDocument.Parse(body);
            var first = FirstTaskResult(json.RootElement);
            var status = GetString(first, "status");
            if (string.Equals(status, "inProgress", StringComparison.OrdinalIgnoreCase))
            {
                Thread.Sleep(500);
                continue;
            }
            if (!string.Equals(status, "ready", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("АТОЛ не подтвердил задание " + taskType + ". " + Limit(body));

            var result = first.TryGetProperty("result", out var resultElement) ? resultElement : first;
            return result.GetRawText();
        }
        throw new InvalidOperationException("Истекло время ожидания результата задания " + taskType +
            ". Повторная команда автоматически не отправляется.");
    }

    private static JsonElement FirstTaskResult(JsonElement root)
    {
        if (root.TryGetProperty("results", out var results) &&
            results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            return results[0];
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out _))
            return root;
        throw new InvalidOperationException("АТОЛ вернул пустой результат задания.");
    }

    private static string? GetDeviceReadinessError(string resultJson)
    {
        using var json = JsonDocument.Parse(resultJson);
        if (!json.RootElement.TryGetProperty("deviceStatus", out var status))
            return "АТОЛ не вернул состояние устройства ККТ.";
        if (GetBoolean(status, "blocked") != false)
            return "ККТ заблокирована либо не удалось проверить признак блокировки.";
        if (GetBoolean(status, "fiscal") != true || GetBoolean(status, "fnFiscal") != true ||
            GetBoolean(status, "fnPresent") != true)
            return "ККТ или фискальный накопитель не находятся в рабочем фискальном режиме.";
        if (GetBoolean(status, "paperPresent") != true)
            return "В ККТ отсутствует чековая лента. Фискальные операции заблокированы.";
        return null;
    }

    private static bool? GetBoolean(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
    }

    private static string ReadShiftState(string resultJson)
    {
        using var json = JsonDocument.Parse(resultJson);
        if (!json.RootElement.TryGetProperty("shiftStatus", out var shiftStatus))
            throw new InvalidOperationException("АТОЛ не вернул объект shiftStatus.");
        return (GetString(shiftStatus, "state") ?? GetString(shiftStatus, "status") ?? "unknown").ToLowerInvariant();
    }

    private static string? ReadShiftNumber(string resultJson)
    {
        using var json = JsonDocument.Parse(resultJson);
        return json.RootElement.TryGetProperty("shiftStatus", out var shiftStatus)
            ? GetString(shiftStatus, "number") : null;
    }

    private static (string DocumentNumber, string FiscalSign) ReadShiftFiscalDocument(string resultJson, string action)
    {
        using var json = JsonDocument.Parse(resultJson);
        var root = json.RootElement;
        var fiscalParams = root.TryGetProperty("fiscalParams", out var fp) ? fp : root;
        var fd = GetString(fiscalParams, "fiscalDocumentNumber");
        var sign = GetString(fiscalParams, "fiscalDocumentSign");
        if (string.IsNullOrWhiteSpace(fd) || string.IsNullOrWhiteSpace(sign))
            throw new InvalidOperationException("АТОЛ не вернул фискальные реквизиты при операции: " + action +
                ". Требуется сверка по журналу ККТ; дальнейшие финансовые операции будут заблокированы.");
        return (fd, sign);
    }

    private readonly object _shiftSync = new();

    private FiscalProviderCheckResult ReadQueuedResult(string uuid)
    {
        using var response = _client.GetAsync(new Uri(_apiBase, "requests/" + Uri.EscapeDataString(uuid))).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_IN_PROGRESS", ErrorMessage: "Задание ещё не появилось в очереди результатов.", ResponsePayload: body);
        if (!response.IsSuccessStatusCode)
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_RESULT_HTTP_" + (int)response.StatusCode,
                ErrorMessage: Limit(body), ResponsePayload: body);

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        JsonElement first;
        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            first = results[0];
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out _))
            first = root;
        else
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_RESULT_EMPTY", ErrorMessage: "АТОЛ вернул пустой результат задания.", ResponsePayload: body);
        var status = GetString(first, "status");
        if (string.Equals(status, "inProgress", StringComparison.OrdinalIgnoreCase))
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_IN_PROGRESS", ErrorMessage: "Задание ещё выполняется.", ResponsePayload: body);
        if (!string.Equals(status, "ready", StringComparison.OrdinalIgnoreCase))
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_RESULT_UNCERTAIN", ErrorMessage: "АТОЛ сообщил ошибку выполнения. Нужна сверка; автоматический повтор запрещён.",
                ResponsePayload: body);

        if (!first.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_FISCAL_PARAMS_MISSING", ErrorMessage: "В результате нет объекта документа.", ResponsePayload: body);
        var fiscalParams = result.TryGetProperty("fiscalParams", out var fp) && fp.ValueKind == JsonValueKind.Object ? fp : result;
        var fd = GetString(fiscalParams, "fiscalDocumentNumber");
        var sign = GetString(fiscalParams, "fiscalDocumentSign");
        if (string.IsNullOrWhiteSpace(fd) || string.IsNullOrWhiteSpace(sign))
            return new FiscalProviderCheckResult(FiscalProviderCheckKind.Unknown,
                ErrorCode: "ATOL_FISCAL_PARAMS_INCOMPLETE", ErrorMessage: "АТОЛ не вернул номер ФД и ФПД. Нужна ручная сверка.",
                ResponsePayload: body);

        var document = new FiscalDocumentResult(fd, sign,
            GetString(fiscalParams, "fiscalReceiptNumber"),
            GetString(fiscalParams, "shiftNumber"),
            GetString(fiscalParams, "fiscalDocumentDateTime"),
            body, IsTestDocument: false);
        return new FiscalProviderCheckResult(FiscalProviderCheckKind.Confirmed, document, ResponsePayload: body);
    }

    internal static string BuildRequestPayload(FiscalDocumentSnapshot document, string deviceId, string uuid,
        string taxSystem, string vatMode, string subjectType, string operatorName, string operatorInn,
        string settlementAddress, string settlementPlace)
    {
        if (document.TaxAttributes.Status != "Configured" ||
            !string.Equals(document.TaxAttributes.TaxSystem, taxSystem, StringComparison.Ordinal) ||
            !string.Equals(document.TaxAttributes.VatMode, vatMode, StringComparison.Ordinal) ||
            !string.Equals(document.TaxAttributes.SubjectType, subjectType, StringComparison.Ordinal) ||
            !string.Equals(document.TaxAttributes.DeviceId, deviceId, StringComparison.Ordinal) ||
            !string.Equals(document.TaxAttributes.OperatorName, operatorName, StringComparison.Ordinal) ||
            !string.Equals(document.TaxAttributes.OperatorInn ?? string.Empty, operatorInn ?? string.Empty, StringComparison.Ordinal))
            throw new InvalidOperationException("Реквизиты налоговой настройки снимка не совпадают с текущей конфигурацией АТОЛ.");

        var atolType = document.OperationType switch
        {
            "PaymentPrepayment" or "PaymentBalance" => "sell",
            "Refund" or "MixedRefund" => "sellReturn",
            _ => throw new InvalidOperationException("Неподдерживаемый тип фискального документа: " + document.OperationType)
        };

        var items = document.OperationType switch
        {
            "PaymentPrepayment" => BuildPrepaymentItems(document, vatMode, subjectType),
            "PaymentBalance" => BuildSaleItems(document, vatMode, subjectType),
            _ => BuildRefundItems(document, vatMode, subjectType)
        };
        var payments = document.OperationType is "Refund" or "MixedRefund"
            ? document.Refunds.Select(x => new { type = MapPaymentType(x.Method), sum = x.Amount }).ToArray()
            : document.Payments.Select(x => new { type = MapPaymentType(x.Method), sum = x.Amount }).ToArray();
        if (payments.Length == 0 || decimal.Round(payments.Sum(x => x.sum), 2, MidpointRounding.AwayFromZero) != document.Amount)
            throw new InvalidOperationException("Сумма способов оплаты не совпадает с суммой фискального документа.");

        var task = new Dictionary<string, object?>
        {
            ["type"] = atolType,
            ["taxationType"] = MapTaxSystem(taxSystem),
            ["electronically"] = false,
            ["ignoreNonFiscalPrintErrors"] = false,
            ["operator"] = new { name = operatorName, vatin = operatorInn ?? string.Empty },
            ["paymentsAddress"] = settlementAddress,
            ["items"] = items,
            ["payments"] = payments,
            ["total"] = document.Amount
        };
        if (!string.IsNullOrWhiteSpace(settlementPlace)) task["paymentsPlace"] = settlementPlace;

        var envelope = new Dictionary<string, object?>
        {
            ["deviceID"] = deviceId,
            ["uuid"] = uuid,
            ["request"] = new[] { task }
        };
        return JsonSerializer.Serialize(envelope);
    }

    private static List<object> BuildPrepaymentItems(FiscalDocumentSnapshot document, string vatMode, string subjectType)
    {
        if (document.Amount <= 0m || document.Amount > document.OrderTotal)
            throw new InvalidOperationException("Сумма предоплаты выходит за пределы заказа.");
        var bases = GetLineBases(document, vatMode, subjectType);
        return AllocateAmounts(bases, document.Amount, document.TaxAttributes.PaymentMethod ?? "PartialPrepayment");
    }

    private static List<object> BuildSaleItems(FiscalDocumentSnapshot document, string vatMode, string subjectType)
    {
        if (decimal.Round(document.OrderTotal, 2, MidpointRounding.AwayFromZero) != document.Amount)
            throw new InvalidOperationException("Окончательный расчёт не равен полной сумме заказа.");
        var bases = GetLineBases(document, vatMode, subjectType);
        var total = bases.Sum(x => x.Amount);
        if (decimal.Round(total, 2, MidpointRounding.AwayFromZero) != document.Amount)
            throw new InvalidOperationException("Сумма позиций окончательного расчёта не совпадает с итогом заказа.");
        return AllocateAmounts(bases, document.Amount, "FullPayment");
    }

    private static List<object> BuildRefundItems(FiscalDocumentSnapshot document, string vatMode, string subjectType)
    {
        var returnedTotal = decimal.Round(document.ReturnItems.Sum(x => x.RefundAmount), 2, MidpointRounding.AwayFromZero);
        if (returnedTotal != document.Amount)
            throw new InvalidOperationException("Сумма возвращаемых позиций не совпадает с суммой возврата.");
        if (document.ReturnItems.Count == 0)
            throw new InvalidOperationException("Возврат без возвращаемых позиций нельзя автоматически фискализировать.");
        return document.ReturnItems.Select(item => (object)new Dictionary<string, object?>
        {
            ["type"] = "position",
            ["name"] = BuildItemName(item.Name, item.Modifiers),
            ["price"] = decimal.Round(item.GrossAmount / Math.Max(1, item.RefundedQuantity), 2, MidpointRounding.AwayFromZero),
            ["quantity"] = item.RefundedQuantity,
            ["amount"] = item.RefundAmount,
            ["infoDiscountAmount"] = item.DiscountAmount,
            ["paymentMethod"] = "fullPayment",
            ["paymentObject"] = MapSubject(subjectType),
            ["tax"] = new { type = MapVat(vatMode) }
        }).ToList();
    }

    private static List<LineBase> GetLineBases(FiscalDocumentSnapshot document, string vatMode, string subjectType)
    {
        var rawItemsTotal = document.Items.Sum(item => item.GrossLineTotal);
        var netItemsTotal = decimal.Round(Math.Max(0m, document.OrderSubtotal - document.OrderDiscountAmount),
            2, MidpointRounding.AwayFromZero);
        if (document.Items.Count > 0 && rawItemsTotal <= 0m && netItemsTotal > 0m)
            throw new InvalidOperationException("Невозможно распределить скидку по позициям заказа.");

        var lines = new List<LineBase>();
        decimal allocated = 0m;
        for (var index = 0; index < document.Items.Count; index++)
        {
            var item = document.Items[index];
            var amount = index == document.Items.Count - 1
                ? decimal.Round(netItemsTotal - allocated, 2, MidpointRounding.AwayFromZero)
                : rawItemsTotal <= 0m ? 0m
                : decimal.Round(netItemsTotal * item.GrossLineTotal / rawItemsTotal, 2, MidpointRounding.AwayFromZero);
            allocated += amount;
            lines.Add(new LineBase(BuildItemName(item.Name, item.Modifiers), item.Quantity,
                amount, MapSubject(subjectType), MapVat(vatMode)));
        }
        if (document.DeliveryAmount > 0m)
            lines.Add(new LineBase("Доставка", 1, document.DeliveryAmount, "service", MapVat(vatMode)));
        if (lines.Count == 0) throw new InvalidOperationException("Фискальный документ не содержит позиций.");
        return lines;
    }

    private static List<object> AllocateAmounts(IReadOnlyList<LineBase> bases, decimal total, string paymentMethod)
    {
        var baseTotal = bases.Sum(x => x.Amount);
        if (baseTotal <= 0m) throw new InvalidOperationException("Нулевая сумма позиций.");
        var allocated = new decimal[bases.Count];
        decimal allocatedTotal = 0m;
        for (var i = 0; i < bases.Count; i++)
        {
            allocated[i] = i == bases.Count - 1
                ? decimal.Round(total - allocatedTotal, 2, MidpointRounding.AwayFromZero)
                : decimal.Round(total * bases[i].Amount / baseTotal, 2, MidpointRounding.AwayFromZero);
            allocatedTotal += allocated[i];
        }

        return bases.Select((line, index) => (object)new Dictionary<string, object?>
        {
            ["type"] = "position",
            ["name"] = line.Name,
            ["price"] = decimal.Round(allocated[index] / line.Quantity, 2, MidpointRounding.AwayFromZero),
            ["quantity"] = line.Quantity,
            ["amount"] = allocated[index],
            ["paymentMethod"] = MapPaymentMethod(paymentMethod),
            ["paymentObject"] = line.Subject,
            ["tax"] = new { type = line.Vat }
        }).ToList();
    }

    private static string BuildItemName(string name, IReadOnlyList<FiscalModifierSnapshot> modifiers)
    {
        if (modifiers.Count == 0) return name;
        return name + " (" + string.Join(", ", modifiers.Select(x => x.Name)) + ")";
    }

    private static string MapTaxSystem(string value) => value switch
    {
        "osn" => "osn",
        "patent" => "patent",
        "usn_income" => "usnIncome",
        "usn_income_outcome" => "usnIncomeOutcome",
        "esn" => "esn",
        _ => throw new InvalidOperationException("Система налогообложения не поддерживается адаптером АТОЛ: " + value)
    };

    private static string MapVat(string value) => value switch
    {
        "none" or "vat0" or "vat5" or "vat7" or "vat10" or "vat20" or "vat22" => value,
        _ => throw new InvalidOperationException("Ставка НДС не выбрана или не поддерживается: " + value)
    };

    private static string MapSubject(string value) => value switch
    {
        "commodity" => "commodity",
        "product" => "product",
        "service" => "service",
        "job" => "job",
        _ => throw new InvalidOperationException("Предмет расчёта не выбран или не поддерживается: " + value)
    };

    private static string MapPaymentMethod(string value) => value switch
    {
        "FullPrepayment" => "fullPrepayment",
        "PartialPrepayment" => "partialPrepayment",
        "FullPayment" => "fullPayment",
        _ => throw new InvalidOperationException("Неизвестный признак способа расчёта: " + value)
    };

    private static string MapPaymentType(string value) => value switch
    {
        "Cash" => "cash",
        "Card" or "Transfer" => "electronically",
        "PrepaymentOffset" => "prepaid",
        _ => throw new InvalidOperationException("Неизвестный способ оплаты для АТОЛ: " + value)
    };

    private static string CreateStableUuid(string operationKey, string snapshotHash)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(operationKey + "|" + snapshotHash))[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes).ToString("D");
    }

    private static string? ReadString(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return GetString(doc.RootElement, property);
        }
        catch { return null; }
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var item in element.EnumerateObject())
            if (string.Equals(item.Name, property, StringComparison.OrdinalIgnoreCase))
                return item.Value.ValueKind == JsonValueKind.Null ? null : item.Value.ToString();
        return null;
    }

    private static FiscalProviderResult Unknown(string code, string message, string? payload = null) =>
        new(FiscalProviderResultKind.Unknown, code, message, ResponsePayload: payload);

    private static string Limit(string value) => value.Length > 3000 ? value[..3000] + "…" : value;

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }

    private sealed record LineBase(string Name, int Quantity, decimal Amount, string Subject, string Vat);
}
