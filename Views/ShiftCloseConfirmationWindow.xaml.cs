using System.Globalization;
using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class ShiftCloseConfirmationWindow : Window
{
    private readonly ShiftCloseSummary _summary;
    public decimal CountedCashAmount { get; private set; }

    public ShiftCloseConfirmationWindow(ShiftCloseSummary summary)
    {
        InitializeComponent();
        _summary = summary;
        OpeningCashText.Text = $"Начальный размен: {summary.OpeningCash:N2} ₽";
        CashReceivedText.Text = $"Получено наличными: {summary.CashReceived:N2} ₽";
        ChangeText.Text = $"Выдано сдачи: {summary.Change:N2} ₽";
        CashRefundsText.Text = $"Возвращено наличными: {summary.CashRefunds:N2} ₽";
        ExpectedCashText.Text = $"Ожидаемая наличность: {summary.ExpectedCash:N2} ₽";
        CardPaymentsText.Text = $"Оплаты картой: {summary.CardPayments:N2} ₽";
        TransferPaymentsText.Text = $"Оплаты переводом: {summary.TransferPayments:N2} ₽";
        CardRefundsText.Text = $"Возвраты картой: {summary.CardRefunds:N2} ₽";
        TransferRefundsText.Text = $"Возвраты переводом: {summary.TransferRefunds:N2} ₽";
        OperationCountText.Text = $"Операций: {summary.PaymentCount} платежей; {summary.RefundCount} возвратов";
        OperationsGrid.ItemsSource = summary.Operations;
    }

    private void CountedCashBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!TryReadCountedCash(out var amount) || amount < 0m)
        {
            VarianceText.Text = "Расхождение: введите неотрицательную сумму";
            return;
        }

        VarianceText.Text = $"Расхождение: {decimal.Round(amount - _summary.ExpectedCash, 2, MidpointRounding.AwayFromZero):N2} ₽";
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCountedCash(out var amount) || amount < 0m)
        {
            MessageBox.Show(this, "Введите корректную неотрицательную сумму фактической наличности.",
                "Закрытие смены", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CountedCashAmount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        DialogResult = true;
    }

    private bool TryReadCountedCash(out decimal amount) =>
        decimal.TryParse(CountedCashBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out amount) ||
        decimal.TryParse(CountedCashBox.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
