using System.Text.Json;
using FeniksBagan.Data;

namespace FeniksBagan.Data;

public static class AtolNativeFiscalProviderSmokeTest
{
    public static (bool Success, string Report) Run()
    {
        var report = new List<string>();
        try
        {
            var operationKey = "fiscal:payment:native-smoke";
            var snapshotHash = new string('a', 64);
            var marker = AtolNativeFiscalProvider.CreateOperationMarker(operationKey, snapshotHash);
            if (marker.Length != 32 || !marker.StartsWith("FB", StringComparison.Ordinal))
                throw new InvalidOperationException("Маркер операции имеет неверный формат.");
            if (marker != AtolNativeFiscalProvider.CreateOperationMarker(operationKey, snapshotHash))
                throw new InvalidOperationException("Маркер операции не является стабильным.");

            var envelope = JsonSerializer.Serialize(new
            {
                deviceID = "ATOL77F-USB",
                uuid = "00000000-0000-4000-8000-000000000001",
                request = new[]
                {
                    new
                    {
                        type = "sell",
                        items = new[]
                        {
                            new { type = "position", name = "Тестовое блюдо 1", price = 100m, quantity = 1, amount = 100m, additionalAttribute = "ORIGINAL-ATTRIBUTE", additionalAttributePrint = true },
                            new { type = "position", name = "Тестовое блюдо 2", price = 50m, quantity = 2, amount = 100m, additionalAttribute = (string?)null, additionalAttributePrint = false }
                        },
                        payments = new[] { new { type = "cash", sum = 200m } },
                        total = 200m
                    }
                }
            });

            var nativeTask = AtolNativeFiscalProvider.BuildNativeTask(envelope, marker);
            using var json = JsonDocument.Parse(nativeTask);
            var root = json.RootElement;
            if (root.GetProperty("type").GetString() != "sell")
                throw new InvalidOperationException("Не сохранён тип фискального задания.");
            if (root.TryGetProperty("deviceID", out _) || root.TryGetProperty("uuid", out _) || root.TryGetProperty("request", out _))
                throw new InvalidOperationException("В Native API передаётся HTTP-конверт вместо одного JSON-задания.");
            var items = root.GetProperty("items").EnumerateArray().ToArray();
            if (items.Length != 2)
                throw new InvalidOperationException("Количество товарных позиций изменилось.");
            if (items[0].GetProperty("additionalAttribute").GetString() != "ORIGINAL-ATTRIBUTE" ||
                !items[0].GetProperty("additionalAttributePrint").GetBoolean())
                throw new InvalidOperationException("Существующий реквизит позиции был изменён.");
            if (items[1].GetProperty("additionalAttribute").GetString() != marker ||
                items[1].GetProperty("additionalAttributePrint").GetBoolean())
                throw new InvalidOperationException("Маркер 1191 не добавлен в свободную позицию как непечатаемый реквизит.");
            if (marker == AtolNativeFiscalProvider.CreateOperationMarker(operationKey + ":different", snapshotHash))
                throw new InvalidOperationException("Разные операции получили одинаковый маркер.");

            report.Add("PASS: стабильный уникальный маркер операции.");
            report.Add("PASS: HTTP-конверт преобразован в локальное JSON-задание Native API.");
            report.Add("PASS: маркер 1191 добавлен в свободную позицию, существующий реквизит сохранён.");
            report.Add("PASS: тест не обращается к физической ККТ и не создаёт фискальные документы.");
            return (true, string.Join(Environment.NewLine, report));
        }
        catch (Exception ex)
        {
            report.Add("FAIL: " + ex);
            return (false, string.Join(Environment.NewLine, report));
        }
    }
}