using System.Globalization;
using System.Windows;
using System.Windows.Input;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed record OrderConfirmationItem(string Name, string Modifiers, int Quantity, decimal LineTotal)
{
    public string QuantityText => $"Количество: {Quantity}";
    public string LineTotalText => $"{LineTotal:0.00} ₽";
}

public sealed record OrderConfirmationSummary(string? OrderNumber, string GuestName, string? GuestPhone,
    string PickupType, string? PickupDate, string? PickupTime, string? DeliveryAddress,
    IReadOnlyList<OrderConfirmationItem> Items, decimal Subtotal, decimal Discount,
    string? DiscountDetails, decimal DeliveryFee, decimal Total, string? Comment, bool IsEditing = false);

public partial class OrderConfirmationWindow : Window
{
    private bool _confirmed;

    public OrderConfirmationWindow(OrderConfirmationSummary summary)
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(180)
            });
        };
        Fill(summary);
    }

    private void Fill(OrderConfirmationSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.OrderNumber))
            OrderNumberText.Visibility = Visibility.Collapsed;
        else
            OrderNumberText.Text = $"Заказ № {summary.OrderNumber}";

        if (string.IsNullOrWhiteSpace(summary.GuestName))
            GuestNameText.Visibility = Visibility.Collapsed;
        else
            GuestNameText.Text = summary.GuestName;

        if (string.IsNullOrWhiteSpace(summary.GuestPhone))
            GuestPhoneText.Visibility = Visibility.Collapsed;
        else
            GuestPhoneText.Text = summary.GuestPhone;

        PickupTypeText.Text = summary.PickupType == "Delivery" ? "Доставка" : "Самовывоз";

        var dateText = FormatPickupDate(summary.PickupDate);
        var hasTime = !string.IsNullOrWhiteSpace(summary.PickupTime);
        if (!string.IsNullOrWhiteSpace(dateText) && hasTime)
            PickupDateTimeText.Text = $"{dateText} · {summary.PickupTime}";
        else if (!string.IsNullOrWhiteSpace(dateText))
            PickupDateTimeText.Text = dateText;
        else if (hasTime)
            PickupDateTimeText.Text = summary.PickupTime;
        else
            PickupDateTimeText.Visibility = Visibility.Collapsed;

        if (summary.PickupType == "Delivery" && !string.IsNullOrWhiteSpace(summary.DeliveryAddress))
            DeliveryAddressText.Text = summary.DeliveryAddress;
        else
            DeliveryAddressText.Visibility = Visibility.Collapsed;

        ItemsList.ItemsSource = summary.Items;
        var quantity = summary.Items.Sum(x => x.Quantity);
        PositionCountText.Text = quantity > 0
            ? $"Позиций в заказе: {quantity}"
            : "Позиции отсутствуют";

        SubtotalText.Text = $"{summary.Subtotal:0.00} ₽";

        if (summary.Discount > 0)
        {
            DiscountLabelText.Text = string.IsNullOrWhiteSpace(summary.DiscountDetails)
                ? "Скидка"
                : $"Скидка · {summary.DiscountDetails}";
            DiscountText.Text = $"−{summary.Discount:0.00} ₽";
        }
        else
        {
            DiscountLabelText.Visibility = Visibility.Collapsed;
            DiscountText.Visibility = Visibility.Collapsed;
        }

        if (summary.PickupType == "Delivery" && summary.DeliveryFee > 0)
        {
            DeliveryLabelText.Text = "Доставка";
            DeliveryFeeText.Text = $"{summary.DeliveryFee:0.00} ₽";
        }
        else
        {
            DeliveryLabelText.Visibility = Visibility.Collapsed;
            DeliveryFeeText.Visibility = Visibility.Collapsed;
        }

        TotalText.Text = $"{summary.Total:0.00} ₽";

        if (string.IsNullOrWhiteSpace(summary.Comment))
            CommentPanel.Visibility = Visibility.Collapsed;
        else
            CommentText.Text = summary.Comment.Trim();
    }

    private static string? FormatPickupDate(string? pickupDate)
    {
        if (DateTime.TryParseExact(pickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return date.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture);
        return string.IsNullOrWhiteSpace(pickupDate) ? null : pickupDate;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_confirmed) return;
        _confirmed = true;
        ConfirmButton.IsEnabled = false;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        DialogResult = false;
    }
}
