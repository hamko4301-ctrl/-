using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed class RefundItemRow
{
    public long OrderItemId { get; set; }
    public string Name { get; set; } = "";
    public int SoldQuantity { get; set; }
    public int RefundedQuantity { get; set; }
    public int Quantity { get; set; } = 1;
    public bool IsSelected { get; set; }
}

public partial class RefundWindow : Window
{
    private readonly AppUser _user;
    private readonly long _orderId;
    private RefundSummary _summary = null!;
    private bool _busy;
    private string? _activeRefundKey;
    public RefundWindow(AppUser user, long orderId)
    {
        InitializeComponent(); _user = user; _orderId = orderId; LoadData();
    }
    private void LoadData()
    {
        _summary = RefundRepository.GetSummary(_user, _orderId);
        OrderText.Text = $"Заказ {_summary.OrderNumber}";
        TotalsText.Text = $"Оплачено: {_summary.Paid:N2} ₽     Возвращено: {_summary.Refunded:N2} ₽";
        AvailableText.Text = $"Доступно к возврату: {_summary.Refundable:N2} ₽";
        var methodBalances = RefundRepository.GetRefundableMethodBalances(_user, _orderId);
        var transferOption = MethodBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string?)x.Tag == "Transfer");
        if (transferOption is not null)
        {
            transferOption.Visibility = methodBalances.TryGetValue("Transfer", out var transferAvailable) && transferAvailable > 0m
                ? Visibility.Visible : Visibility.Collapsed;
            if (transferOption.Visibility == Visibility.Collapsed && ReferenceEquals(MethodBox.SelectedItem, transferOption))
                MethodBox.SelectedIndex = 0;
        }
        if (TransferSplitBox is not null)
            TransferSplitBox.Visibility = methodBalances.TryGetValue("Transfer", out var transferSplitAvailable) && transferSplitAvailable > 0m
                ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.ItemsSource = _summary.History.Select(x =>
            $"{x.CreatedAt:dd.MM.yyyy HH:mm} · {x.Amount:N2} ₽ · {MethodName(x.Method)} · {x.CashierName} · {x.Reason}").ToArray();
        ItemsGrid.ItemsSource = RefundRepository.GetRefundableItems(_user, _orderId).Where(x => x.AvailableQuantity > 0)
            .Select(x => new RefundItemRow { OrderItemId=x.OrderItemId, Name=x.Name, SoldQuantity=x.SoldQuantity, RefundedQuantity=x.RefundedQuantity, Quantity=1 }).ToList();
    }
    private static string MethodName(string m) => m switch { "Cash" => "Наличные", "Card" => "Карта", "Transfer" => "Перевод", "Mixed" => "Смешанный", _ => m };
    private void Method_Changed(object sender, SelectionChangedEventArgs e)
    { if (SplitPanel is not null) SplitPanel.Visibility = ((MethodBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Mixed") ? Visibility.Visible : Visibility.Collapsed; }
    private void Full_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.ItemsSource is not IEnumerable<RefundItemRow> rows) return;
        foreach (var row in rows)
        {
            row.IsSelected = row.SoldQuantity > row.RefundedQuantity;
            row.Quantity = row.SoldQuantity - row.RefundedQuantity;
        }
        ItemsGrid.Items.Refresh();
        UpdateSelectedAmount();
    }

    private void ItemsGrid_CurrentCellChanged(object? sender, EventArgs e) => UpdateSelectedAmount();

    private void UpdateSelectedAmount()
    {
        if (ItemsGrid.ItemsSource is not IEnumerable<RefundItemRow> rows) return;
        var selected = rows.Where(x => x.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            AmountBox.Clear();
            return;
        }

        try
        {
            var amount = RefundRepository.CalculateItemRefundAmount(_user, _orderId,
                selected.Select(x => new RefundItemRequest(x.OrderItemId, x.Quantity)).ToArray());
            AmountBox.Text = amount.ToString("0.00", CultureInfo.InvariantCulture);
        }
        catch
        {
            AmountBox.Clear();
        }
    }
    private void Refund_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selectedItems = (ItemsGrid.ItemsSource as IEnumerable<RefundItemRow>)?.Where(x => x.IsSelected).ToArray() ?? Array.Empty<RefundItemRow>();
        if (selectedItems.Length == 0)
        {
            MessageBox.Show("Для фискального возврата обязательно выберите блюдо и количество. Возврат только по сумме недоступен.", "Возврат",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        decimal amount = 0m;
        var method = (MethodBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cash";
        IReadOnlyList<RefundSplitEntry>? splits = null;
        if (method == "Mixed")
        {
            var parts = new List<RefundSplitEntry>();
            foreach (var pair in new[] { ("Cash", CashSplitBox.Text), ("Card", CardSplitBox.Text), ("Transfer", TransferSplitBox.Visibility == Visibility.Visible ? TransferSplitBox.Text : string.Empty) })
            {
                if (string.IsNullOrWhiteSpace(pair.Item2)) continue;
                if (!decimal.TryParse(pair.Item2.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var part) || part < 0m)
                { MessageBox.Show("Проверьте суммы частей смешанного возврата.", "Возврат"); return; }
                if (part > 0m) parts.Add(new RefundSplitEntry(pair.Item1, part));
            }
            splits = parts;
        }
        decimal confirmationAmount;
        try
        {
            confirmationAmount = RefundRepository.CalculateItemRefundAmount(_user, _orderId,
                selectedItems.Select(x => new RefundItemRequest(x.OrderItemId, x.Quantity)).ToArray());
            amount = confirmationAmount;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Не удалось рассчитать возврат", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (method == "Mixed" && (splits is null || splits.Count < 2 ||
            decimal.Round(splits.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero) != confirmationAmount))
        {
            MessageBox.Show("Суммы частей смешанного возврата должны точно равняться рассчитанной сумме.", "Смешанный возврат",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (confirmationAmount <= 0m)
        {
            MessageBox.Show("Сумма возврата должна быть больше нуля.", "Возврат", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"Оформить возврат {confirmationAmount:N2} ₽? Операция будет записана в историю.", "Подтверждение возврата", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        _busy = true;
        var actionButton = sender as Button;
        if (actionButton != null) actionButton.IsEnabled = false;
        try
        {
            _activeRefundKey ??= Guid.NewGuid().ToString("N");
            var key = _activeRefundKey;
            var result = RefundRepository.CreateItemRefund(_user, _orderId,
                selectedItems.Select(x => new RefundItemRequest(x.OrderItemId, x.Quantity)).ToArray(),
                method, key, ReasonBox.Text, splits);
            var print = ReceiptPrintingRepository.PrintRefund(_user, _orderId, result.RefundId);
            var fiscalStatus=FiscalRepository.GetUserStatusText("fiscal:refund:"+key);
            MessageBox.Show($"Финансовый возврат сохранён. Остаток доступной суммы: {result.RefundableRemaining:N2} ₽\n\n{fiscalStatus}\n\n{print.Message}", "Возврат", MessageBoxButton.OK, print.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            LoadData(); AmountBox.Clear();
            _activeRefundKey = null;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Не удалось оформить возврат", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            if (actionButton != null) actionButton.IsEnabled = true;
        }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
