using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed record PaymentWindowLine(string Name, string ModifierText, string PriceQuantityText, string LineTotalText);

public partial class PaymentWindow : Window
{
    private readonly AppUser _user;
    private readonly long _orderId;
    private readonly bool _isFinalSettlement;
    private bool _busy;
    private OrderPaymentSummary? _order;
    private TextBox? _activeAmount;

    public PaymentWindow(AppUser user, long orderId, bool isFinalSettlement = false)
    {
        InitializeComponent();
        _user = user;
        _orderId = orderId;
        _isFinalSettlement = isFinalSettlement;
        if (_isFinalSettlement)
        {
            PaymentTitle.Text = "ОКОНЧАТЕЛЬНЫЙ РАСЧЁТ ПРИ ВЫДАЧЕ";
            PaymentModeTitle.Text = "ПРИЁМ ОПЛАТЫ";
            PayModePanel.Visibility = Visibility.Collapsed;
            FullMode.IsChecked = true;
            RegisterButton.Content = "ПРИНЯТЬ ОПЛАТУ И ЗАВЕРШИТЬ РАСЧЁТ";
        }
        _activeAmount = CashAmount;
        ConfigureMode();
        RefreshData();
    }

    private static bool TryMoney(TextBox box, out decimal value)
    {
        return decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out value) ||
               decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private decimal Amount(TextBox box)
    {
        if (!TryMoney(box, out var value) || value < 0)
            throw new InvalidOperationException("Введите корректную неотрицательную сумму для каждого выбранного способа оплаты.");
        return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    }

    private void RefreshData()
    {
        _order = PaymentRepository.GetOrder(_user, _orderId);
        if (_order is null)
        {
            MessageBox.Show("Заказ не найден.", "Оплата");
            Close();
            return;
        }

        var details = OrderManagementRepository.Get(_user, _orderId);
        if (details is null)
        {
            MessageBox.Show("Не удалось загрузить состав заказа.", "Оплата");
            Close();
            return;
        }

        OrderTitle.Text = $"ЗАКАЗ № {_order.OrderNumber} · {_order.GuestName}";
        OrderInfo.Text = $"{(_order.PickupType == "Delivery" ? "Доставка" : "Самовывоз")} · Создан: {_order.CreatedAt}";
        PositionCountText.Text = $"Позиций: {details.Items.Sum(item => item.Quantity)}";
        ItemsList.ItemsSource = details.Items.Select(item => new PaymentWindowLine(
            item.Name,
            item.ModifierText,
            $"{(item.BasePrice + item.ModifiersTotal):0.00} ₽ × {item.Quantity}",
            $"{item.LineTotal:0.00} ₽")).ToList();

        TotalText.Text = $"{_order.Total:0.00} ₽";
        PaidText.Text = $"ФАКТИЧЕСКИ ПОЛУЧЕНО: {_order.Paid:0.00} ₽";
        RemainingText.Text = $"ОСТАЛОСЬ ПОЛУЧИТЬ: {_order.Remaining:0.00} ₽";
        var commitments = PaymentRepository.GetCommitmentSummary(_user, _orderId);
        CommittedText.Text = $"ОБЕЩАНО, НО НЕ ПОЛУЧЕНО: {commitments.Outstanding:0.00} ₽";

        CommitmentsList.ItemsSource = PaymentRepository.GetCommitmentHistory(_user, _orderId)
            .Select(item => $"{item.CreatedAt:dd.MM.yyyy HH:mm} · Обещано {item.Amount:0.00} ₽ · {item.CashierName}")
            .ToList();

        PaymentsList.ItemsSource = PaymentRepository.GetPaymentHistory(_user, _orderId)
            .Select(payment => payment.Method == "Cash"
                ? $"{payment.CreatedAt:dd.MM.yyyy HH:mm} · Наличные · зачтено {payment.CashAppliedAmount:0.00} ₽ · принято {payment.CashReceivedAmount:0.00} ₽ · сдача {payment.ChangeAmount:0.00} ₽ · {payment.CashierName}"
                : $"{payment.CreatedAt:dd.MM.yyyy HH:mm} · {payment.MethodDisplay} · {payment.Amount:0.00} ₽ · сдача 0.00 ₽ · {payment.CashierName}")
            .ToList();

        RegisterButton.IsEnabled = _order.Remaining > 0m && _order.PaymentStatus != "Refunded" && !_busy;
        UpdateTotals();
    }

    private void ConfigureMode()
    {
        if (CashAmount is null || MethodSelectionPanel is null) return;
        var commitmentMode = !_isFinalSettlement && PartialMode.IsChecked == true;
        MethodSelectionPanel.Visibility = commitmentMode ? Visibility.Collapsed : Visibility.Visible;
        CardAmountPanel.Visibility = commitmentMode ? Visibility.Collapsed : Visibility.Visible;
        CashAmountLabel.Text = commitmentMode ? "ОБЕЩАННАЯ СУММА" : "НАЛИЧНЫЕ";
        if (commitmentMode)
        {
            CashAmount.IsEnabled = true;
            CardAmount.IsEnabled = false;
            _activeAmount = CashAmount;
            PaymentModeTitle.Text = "ФИКСАЦИЯ ОБЕЩАННОЙ СУММЫ";
            RegisterButton.Content = "ЗАФИКСИРОВАТЬ СУММУ БЕЗ ОПЛАТЫ";
        }
        else
        {
            CashAmount.IsEnabled = CashCheck.IsChecked == true;
            CardAmount.IsEnabled = CardCheck.IsChecked == true;
            PaymentModeTitle.Text = _isFinalSettlement ? "ПРИЁМ ОПЛАТЫ" : "ПРИЁМ ПОЛНОЙ ОПЛАТЫ";
            RegisterButton.Content = _isFinalSettlement ? "ПРИНЯТЬ ОПЛАТУ И ЗАВЕРШИТЬ РАСЧЁТ" : "ПРИНЯТЬ ПОЛНУЮ ОПЛАТУ";
        }
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        ConfigureMode();
        UpdateTotals();
    }

    private void Method_Changed(object sender, RoutedEventArgs e)
    {
        if (CashAmount is null) return;

        if (PartialMode.IsChecked != true)
        {
            CashAmount.IsEnabled = CashCheck.IsChecked == true;
            CardAmount.IsEnabled = CardCheck.IsChecked == true;
        }

        if (CashAmount.IsEnabled && _activeAmount is null) _activeAmount = CashAmount;
        else if (CardAmount.IsEnabled && _activeAmount is null) _activeAmount = CardAmount;

        UpdateTotals();
    }

    private void Amount_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) _activeAmount = box;
    }

    private void Amount_TextChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void Key_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Content is not string key) return;

        var target = _activeAmount is { IsEnabled: true }
            ? _activeAmount
            : CashAmount.IsEnabled ? CashAmount
            : CardAmount.IsEnabled ? CardAmount
            : null;

        if (target is null)
        {
            MessageBox.Show("Сначала выберите способ оплаты.", "Ввод суммы", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var current = target.Text ?? "0";
        if (key == "ВСЯ СУММА")
        {
            var otherAmount = ReferenceEquals(target, CashAmount)
                ? (CardCheck.IsChecked == true && TryMoney(CardAmount, out var cardValue) ? cardValue : 0m)
                : (CashCheck.IsChecked == true && TryMoney(CashAmount, out var cashValue) ? cashValue : 0m);
            var amountToFill = Math.Max(0m, (_order?.Remaining ?? 0m) - otherAmount);
            target.Text = amountToFill.ToString("0.00", CultureInfo.CurrentCulture);
        }
        else if (key == "⌫")
            target.Text = current.Length <= 1 ? "0" : current[..^1];
        else
            target.Text = current == "0" ? key : current + key;

        target.CaretIndex = (target.Text ?? string.Empty).Length;
        target.Focus();
        _activeAmount = target;
    }

    private void UpdateTotals()
    {
        if (_order is null || EnteredText is null) return;

        decimal cash = PartialMode.IsChecked == true && !_isFinalSettlement
            ? (TryMoney(CashAmount, out var promisedValue) ? promisedValue : 0m)
            : (CashCheck.IsChecked == true && TryMoney(CashAmount, out var cashValue) ? cashValue : 0m);
        decimal card = PartialMode.IsChecked == true && !_isFinalSettlement
            ? 0m
            : (CardCheck.IsChecked == true && TryMoney(CardAmount, out var cardValue) ? cardValue : 0m);
        var entered = cash + card;
        EnteredLabel.Text = PartialMode.IsChecked == true && !_isFinalSettlement ? "ОБЕЩАНО" : "ВВЕДЕНО";
        var remaining = _order.Remaining;

        EnteredText.Text = $"{entered:0.00} ₽";
        NeedText.Text = $"{remaining:0.00} ₽";

        var difference = entered - remaining;
        if (difference > 0m && cash > 0m && card <= remaining)
        {
            BalanceLabel.Text = "СДАЧА";
            BalanceText.Text = $"{difference:0.00} ₽";
            BalanceText.Foreground = System.Windows.Media.Brushes.LightGreen;
        }
        else if (difference > 0m)
        {
            BalanceLabel.Text = "ПРЕВЫШЕНИЕ";
            BalanceText.Text = $"{difference:0.00} ₽";
            BalanceText.Foreground = System.Windows.Media.Brushes.OrangeRed;
        }
        else
        {
            BalanceLabel.Text = "ОСТАЛОСЬ";
            BalanceText.Text = $"{Math.Max(0m, remaining - entered):0.00} ₽";
            BalanceText.Foreground = System.Windows.Media.Brushes.White;
        }

        RegisterButton.IsEnabled = remaining > 0m && _order.PaymentStatus != "Refunded" && !_busy &&
            (PartialMode.IsChecked == true && !_isFinalSettlement
                ? entered > 0m && entered <= remaining
                : (CashCheck.IsChecked == true || CardCheck.IsChecked == true) && entered > 0m);
    }

    private void Register_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _order is null) return;

        try
        {
            if (!_isFinalSettlement && PartialMode.IsChecked == true)
            {
                var promised = Amount(CashAmount);
                if (promised <= 0m) throw new InvalidOperationException("Укажите обещанную сумму больше нуля.");
                if (promised > _order.Remaining)
                    throw new InvalidOperationException($"Обещанная сумма не может превышать остаток заказа ({_order.Remaining:0.00} ₽).");

                _busy = true;
                RegisterButton.IsEnabled = false;
                var commitment = PaymentRepository.RegisterCommitment(_user, _orderId, promised, Guid.NewGuid().ToString("N"));
                FeedbackText.Text = $"Зафиксировано обещание на {promised:0.00} ₽. Деньги не получены, платёж и фискальный чек не создавались.";
                RefreshData();
                CashAmount.Text = "0";
                return;
            }

            var selected = new List<(string Method, decimal Amount)>();
            if (CashCheck.IsChecked == true) selected.Add(("Cash", Amount(CashAmount)));
            if (CardCheck.IsChecked == true) selected.Add(("Card", Amount(CardAmount)));

            if (selected.Count == 0) throw new InvalidOperationException("Выберите хотя бы один способ оплаты.");
            if (selected.Any(item => item.Amount <= 0m))
                throw new InvalidOperationException("Для каждого выбранного способа укажите сумму больше нуля.");

            var entered = selected.Sum(item => item.Amount);
            var remaining = _order.Remaining;
            if (FullMode.IsChecked == true && entered < remaining)
                throw new InvalidOperationException($"Для полной оплаты не хватает {(remaining - entered):0.00} ₽.");
            if (_isFinalSettlement && entered < remaining)
                throw new InvalidOperationException($"Для окончательного расчёта при выдаче необходимо внести не менее {remaining:0.00} ₽ с учётом сдачи.");

            var cashPart = selected.FirstOrDefault(item => item.Method == "Cash").Amount;
            var nonCashEntered = selected.Where(item => item.Method != "Cash").Sum(item => item.Amount);
            var payments = new List<PaymentPart>();

            if (entered > remaining)
            {
                if (cashPart <= 0m)
                    throw new InvalidOperationException("Сдача возможна только при внесении наличных.");
                if (nonCashEntered > remaining)
                    throw new InvalidOperationException("Сумма карты или перевода не может превышать остаток заказа.");

                var cashToRegister = decimal.Round(remaining - nonCashEntered, 2, MidpointRounding.AwayFromZero);
                if (cashToRegister < 0m || cashToRegister > cashPart)
                    throw new InvalidOperationException("Некорректная разбивка смешанной оплаты.");

                var change = decimal.Round(cashPart - cashToRegister, 2, MidpointRounding.AwayFromZero);
                if (change > 0m && MessageBox.Show($"Внесено наличных сверх остатка. Сдача: {change:0.00} ₽. Подтвердить выдачу сдачи?",
                    "Подтверждение сдачи", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                foreach (var item in selected)
                {
                    if (item.Method == "Cash")
                    {
                        if (cashToRegister > 0m)
                            payments.Add(new PaymentPart("Cash", cashToRegister, cashPart, cashToRegister, change));
                    }
                    else if (item.Amount > 0m)
                    {
                        payments.Add(new PaymentPart(item.Method, item.Amount, 0m, 0m, 0m));
                    }
                }
            }
            else
            {
                foreach (var item in selected)
                {
                    payments.Add(item.Method == "Cash"
                        ? new PaymentPart("Cash", item.Amount, item.Amount, item.Amount, 0m)
                        : new PaymentPart(item.Method, item.Amount, 0m, 0m, 0m));
                }
            }

            if (payments.Sum(item => item.Amount) > remaining)
                throw new InvalidOperationException("Сумма платежей не может превышать остаток заказа.");

            _busy = true;
            RegisterButton.IsEnabled = false;
            var batchKey = Guid.NewGuid().ToString("N");
            PaymentRepository.RegisterMixedPayment(_user, _orderId, payments, batchKey, _isFinalSettlement);

            var fiscalKey = _isFinalSettlement ? "fiscal:balance:" + _orderId.ToString(CultureInfo.InvariantCulture) : "fiscal:payment:" + batchKey;
            var fiscalStatus = _user.IsTestMode
                ? "Тестовый режим: платёж сохранён без фискализации."
                : FiscalRepository.GetUserStatusText(fiscalKey);
            var fiscalState = FiscalRepository.GetOperationStatusByKey(fiscalKey);
            var fiscalConfirmed = _user.IsTestMode || fiscalState is "Confirmed" or "ManuallyConfirmed";

            var latest = PaymentRepository.GetOrder(_user, _orderId);
            var fullyPaid = latest?.Remaining == 0m;
            FeedbackText.Text = (fullyPaid ? "Заказ полностью оплачен. " : "Платёж зарегистрирован. ") + fiscalStatus;

            // Гостевой чек печатается только по явному подтверждению кассира.
            var printClientReceipt = new ClientReceiptPromptWindow { Owner = this }.ShowDialog() == true;
            if (printClientReceipt)
            {
                var receipt = ReceiptPrintingRepository.PrintOrder(_user, _orderId, "Client");
                MessageBox.Show(this, receipt.Message, "Гостевой чек", MessageBoxButton.OK,
                    receipt.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }

            if (fullyPaid && (!_isFinalSettlement || fiscalConfirmed))
            {
                RefreshData();
                DialogResult = true;
                return;
            }

            RefreshData();
            CashCheck.IsChecked = CardCheck.IsChecked = false;
            CashAmount.Text = CardAmount.Text = "0";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось зарегистрировать оплату.\n\n" + ex.Message,
                "Оплата", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            if (IsLoaded) UpdateTotals();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}