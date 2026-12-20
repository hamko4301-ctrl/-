using System.Text.Json;

namespace FeniksBagan.Data;

public sealed record AtolWebRequestsSmokeTestResult(bool Success, string Report);

/// <summary>Validates ATOL receipt mapping without connecting to or sending commands to a physical KKT.</summary>
public static class AtolWebRequestsFiscalProviderSmokeTest
{
    public static AtolWebRequestsSmokeTestResult Run()
    {
        var lines = new List<string>();
        try
        {
            var modifiers = Array.Empty<FiscalModifierSnapshot>();
            var items = new[]
            {
                new FiscalOrderLineSnapshot(1, "Пицца", 2, 100m, 0m, 200m, modifiers)
            };
            var common = new
            {
                Items = items,
                OrderSubtotal = 200m,
                OrderDiscountAmount = 20m,
                DeliveryAmount = 10m,
                OrderTotal = 190m
            };

            FiscalTaxAttributesSnapshot Attributes(string paymentMethod) =>
                new("Configured", "patent", "none", "commodity", paymentMethod, "Кассир", "", "ATOL-1");

            FiscalDocumentSnapshot Create(string type, decimal amount,
                IReadOnlyList<FiscalPaymentPartSnapshot>? payments = null,
                IReadOnlyList<FiscalRefundPartSnapshot>? refunds = null,
                IReadOnlyList<FiscalReturnLineSnapshot>? returnItems = null,
                string paymentMethod = "PartialPrepayment") =>
                new(1, type, 10, "SMOKE-10", DateTimeOffset.UtcNow, amount, "Pickup",
                    common.OrderSubtotal, common.OrderDiscountAmount, 10m, "Скидка",
                    common.DeliveryAmount, common.OrderTotal, common.Items,
                    payments ?? Array.Empty<FiscalPaymentPartSnapshot>(),
                    refunds ?? Array.Empty<FiscalRefundPartSnapshot>(),
                    returnItems ?? Array.Empty<FiscalReturnLineSnapshot>(),
                    Array.Empty<FiscalSourcePaymentSnapshot>(), 1, 1, "Кассир",
                    Array.Empty<long>(), null, null, null, Attributes(paymentMethod));

            using var prepaymentJson = JsonDocument.Parse(AtolWebRequestsFiscalProvider.BuildRequestPayload(
                Create("PaymentPrepayment", 50m, new[]
                {
                    new FiscalPaymentPartSnapshot("Cash", 50m, 50m, 50m, 0m)
                }), "ATOL-1", "11111111-1111-5111-8111-111111111111",
                "patent", "none", "commodity", "Кассир", "", "Адрес расчётов", "Место расчётов"));
            var prepaymentTask = prepaymentJson.RootElement.GetProperty("request")[0];
            var prepaymentItems = prepaymentTask.GetProperty("items");
            var prepaymentPayments = prepaymentTask.GetProperty("payments");
            var prepaymentAmount = prepaymentItems.EnumerateArray().Sum(x => x.GetProperty("amount").GetDecimal());
            var prepaymentPass = prepaymentTask.GetProperty("type").GetString() == "sell" &&
                prepaymentItems.GetArrayLength() == 2 &&
                prepaymentItems[0].GetProperty("paymentMethod").GetString() == "partialPrepayment" &&
                decimal.Round(prepaymentAmount, 2) == 50m &&
                prepaymentPayments[0].GetProperty("type").GetString() == "cash" &&
                prepaymentTask.GetProperty("total").GetDecimal() == 50m;
            lines.Add(prepaymentPass
                ? "PASS partial prepayment maps to sell / partialPrepayment and exact received amount"
                : "FAIL partial prepayment mapping");

            using var settlementJson = JsonDocument.Parse(AtolWebRequestsFiscalProvider.BuildRequestPayload(
                Create("PaymentBalance", 190m, new[]
                {
                    new FiscalPaymentPartSnapshot("PrepaymentOffset", 50m, 0m, 0m, 0m),
                    new FiscalPaymentPartSnapshot("Card", 140m, 0m, 0m, 0m)
                }, paymentMethod: "FullPayment"), "ATOL-1", "22222222-2222-5222-8222-222222222222",
                "patent", "none", "commodity", "Кассир", "", "Адрес расчётов", "Место расчётов"));
            var settlementTask = settlementJson.RootElement.GetProperty("request")[0];
            var settlementPayments = settlementTask.GetProperty("payments");
            bool hasPrepaymentOffset = false;
            bool hasCardPayment = false;
            foreach (var payment in settlementPayments.EnumerateArray())
            {
                var type = payment.GetProperty("type").GetString();
                var sum = payment.GetProperty("sum").GetDecimal();
                hasPrepaymentOffset |= type == "prepaid" && sum == 50m;
                hasCardPayment |= type == "electronically" && sum == 140m;
            }
            var settlementPass = settlementTask.GetProperty("type").GetString() == "sell" &&
                settlementTask.GetProperty("total").GetDecimal() == 190m &&
                settlementTask.GetProperty("items").EnumerateArray().Sum(x => x.GetProperty("amount").GetDecimal()) == 190m &&
                hasPrepaymentOffset && hasCardPayment &&
                settlementTask.GetProperty("items")[0].GetProperty("paymentMethod").GetString() == "fullPayment";
            lines.Add(settlementPass
                ? "PASS final settlement maps prepayment offset and new card payment"
                : "FAIL final settlement mapping");

            using var refundJson = JsonDocument.Parse(AtolWebRequestsFiscalProvider.BuildRequestPayload(
                Create("Refund", 80m, refunds: new[] { new FiscalRefundPartSnapshot("Card", 80m) },
                    returnItems: new[] { new FiscalReturnLineSnapshot(1, "Пицца", 2, 1, 100m, 20m, 80m, modifiers) }),
                "ATOL-1", "33333333-3333-5333-8333-333333333333",
                "patent", "none", "commodity", "Кассир", "", "Адрес расчётов", "Место расчётов"));
            var refundTask = refundJson.RootElement.GetProperty("request")[0];
            var refundPass = refundTask.GetProperty("type").GetString() == "sellReturn" &&
                refundTask.GetProperty("total").GetDecimal() == 80m &&
                refundTask.GetProperty("payments")[0].GetProperty("type").GetString() == "electronically" &&
                refundTask.GetProperty("items")[0].GetProperty("amount").GetDecimal() == 80m;
            lines.Add(refundPass
                ? "PASS refund maps sellReturn with item and card refund totals"
                : "FAIL refund mapping");

            var mismatchRejected = false;
            try
            {
                _ = AtolWebRequestsFiscalProvider.BuildRequestPayload(
                    Create("PaymentPrepayment", 50m, new[] { new FiscalPaymentPartSnapshot("Cash", 50m, 50m, 50m, 0m) }),
                    "WRONG-DEVICE", "44444444-4444-5444-8444-444444444444",
                    "patent", "none", "commodity", "Кассир", "", "Адрес расчётов", "Место расчётов");
            }
            catch (InvalidOperationException) { mismatchRejected = true; }
            lines.Add(mismatchRejected
                ? "PASS mismatched KKT device configuration is rejected before request"
                : "FAIL mismatched KKT device was not rejected");

            return new AtolWebRequestsSmokeTestResult(lines.All(x => x.StartsWith("PASS", StringComparison.Ordinal)),
                string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            lines.Add("FAIL: " + ex);
            return new AtolWebRequestsSmokeTestResult(false, string.Join(Environment.NewLine, lines));
        }
    }
}
