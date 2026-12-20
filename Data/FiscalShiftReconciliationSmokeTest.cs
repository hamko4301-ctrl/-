namespace FeniksBagan.Data;

public sealed record FiscalShiftReconciliationSmokeTestResult(bool Success, string Report);

public static class FiscalShiftReconciliationSmokeTest
{
    public static FiscalShiftReconciliationSmokeTestResult Run()
    {
        var lines = new List<string>();
        var cases = new (string Name, bool InternalOpen, AtolShiftStatus Atol, FiscalShiftReconciliationState Expected)[]
        {
            ("Both closed", false, new(true, false, "ATOL"), FiscalShiftReconciliationState.BothClosed),
            ("Both open", true, new(true, true, "ATOL", ShiftNumber: "12"), FiscalShiftReconciliationState.SynchronizedOpen),
            ("ATOL open only", false, new(true, true, "ATOL"), FiscalShiftReconciliationState.AtolOpenInternalClosed),
            ("Internal open only", true, new(true, false, "ATOL"), FiscalShiftReconciliationState.AtolClosedInternalOpen),
            ("Device unavailable", false, new(false, null, "ATOL", Error: "offline"), FiscalShiftReconciliationState.AtolStateUnknown),
            ("Ambiguous status", true, new(true, null, "ATOL"), FiscalShiftReconciliationState.AtolStateUnknown)
        };
        bool success = true;
        foreach (var item in cases)
        {
            var actual = FiscalShiftReconciliation.Evaluate(item.InternalOpen, item.Atol);
            var passed = actual == item.Expected; success &= passed;
            lines.Add($"{item.Name}: {(passed ? "PASS" : "FAIL")} (expected {item.Expected}, got {actual})");
        }
        return new FiscalShiftReconciliationSmokeTestResult(success, string.Join(Environment.NewLine, lines));
    }
}