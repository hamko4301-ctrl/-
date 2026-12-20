namespace FeniksBagan.Data;

public enum FiscalShiftReconciliationState
{
    BothClosed,
    SynchronizedOpen,
    AtolOpenInternalClosed,
    AtolClosedInternalOpen,
    AtolStateUnknown
}

public sealed record AtolShiftStatus(bool IsAvailable, bool? IsOpen, string ProviderName,
    string? DeviceIdentity = null, string? ShiftNumber = null, string? OpenDocumentNumber = null,
    string? OpenFiscalSign = null, DateTimeOffset? OpenedAt = null, string? Error = null);

public sealed record FiscalShiftCommandResult(bool Confirmed, AtolShiftStatus Status,
    string? DocumentNumber = null, string? FiscalSign = null, string? Error = null);

/// <summary>Hardware boundary for ATOL shift reports. Ambiguous responses must remain unknown.</summary>
public interface IFiscalShiftProvider
{
    AtolShiftStatus GetShiftStatus();
    FiscalShiftCommandResult OpenShift();
    FiscalShiftCommandResult CloseShift();
}

public interface IFiscalConfigurationValidator
{
    void ValidateConfiguration(FiscalTaxAttributesSnapshot attributes);
}

public static class FiscalShiftReconciliation
{
    public static FiscalShiftReconciliationState Evaluate(bool internalShiftOpen, AtolShiftStatus atol)
    {
        ArgumentNullException.ThrowIfNull(atol);
        if (!atol.IsAvailable || atol.IsOpen is null) return FiscalShiftReconciliationState.AtolStateUnknown;
        return (internalShiftOpen, atol.IsOpen.Value) switch
        {
            (false, false) => FiscalShiftReconciliationState.BothClosed,
            (true, true) => FiscalShiftReconciliationState.SynchronizedOpen,
            (false, true) => FiscalShiftReconciliationState.AtolOpenInternalClosed,
            (true, false) => FiscalShiftReconciliationState.AtolClosedInternalOpen
        };
    }

    public static string GetUserMessage(FiscalShiftReconciliationState state) => state switch
    {
        FiscalShiftReconciliationState.BothClosed => "Обе смены закрыты. Можно открыть общую смену.",
        FiscalShiftReconciliationState.SynchronizedOpen => "Смена FeniksBagan связана с открытой сменой АТОЛ.",
        FiscalShiftReconciliationState.AtolOpenInternalClosed => "АТОЛ сообщает об открытой смене, но внутренняя смена закрыта. Требуется восстановление; повторное открытие запрещено.",
        FiscalShiftReconciliationState.AtolClosedInternalOpen => "АТОЛ сообщает о закрытой смене, но внутренняя смена открыта. Требуется сверка; новые финансовые операции запрещены.",
        _ => "Состояние АТОЛ не подтверждено. Операции со сменой и финансовые операции запрещены до восстановления связи."
    };
}