using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class OrderDetailsWindow : Window
{
    private readonly AppUser _user;
    private readonly long _orderId;
    public OrderDetailsWindow(AppUser user,long orderId)
    {
        InitializeComponent(); _user=user; _orderId=orderId; LoadDetails();
    }
    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var eligibility = OrderEditEligibilityService.Open(_user, _orderId);
            if (!eligibility.IsAllowed || eligibility.Session is null)
            {
                MessageBox.Show(eligibility.Reason, "Редактирование запрещено", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            new MenuWindow(eligibility.Session, _user) { Owner = this }.ShowDialog();
            LoadDetails();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть редактирование заказа: " + ex.Message, "Редактирование", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void LoadDetails()
    {
        try
        {
            var o=OrderManagementRepository.Get(_user,_orderId);
            if(o is null){MessageBox.Show("Заказ не найден."); Close(); return;}
            TitleText.Text=$"ЗАКАЗ № {o.Number}"; GuestText.Text=o.Guest; PhoneText.Text=o.Phone;
            PickupText.Text=o.PickupDisplay; AddressText.Text=o.DeliveryAddress??"Самовывоз";
            CreatedText.Text=$"Создан: {o.CreatedAt}"; PickupTimeText.Text=$"Выдача: {o.PickupDate} · {o.PickupTime}";
            IssuedText.Text=o.IssuedAt is null?"Не выдан":$"Выдан: {o.IssuedAt}";
            CookingText.Text=$"Приготовление: {o.CookingDisplay}"; HandoverText.Text=o.IsCancelled?$"Отменён: {o.CancellationReason}" : $"Выдача: {o.HandoverDisplay}";
            ItemsList.ItemsSource=o.Items;
            var canSeePayments=_user.Role is "Administrator" or "Cashier";
            FinancialPanel.Visibility=canSeePayments?Visibility.Visible:Visibility.Collapsed;
            PrintHistoryPanel.Visibility=canSeePayments?Visibility.Visible:Visibility.Collapsed;
            if(canSeePayments) PrintHistoryList.ItemsSource=ReceiptPrintingRepository.GetHistory(_user,_orderId);
            CommentText.Text=string.IsNullOrWhiteSpace(o.Comment)?"Нет комментария":o.Comment;
            SubtotalText.Text=$"Стоимость блюд: {o.Subtotal:0.00} ₽"; DiscountText.Text=$"Скидка: −{o.Discount:0.00} ₽";
            DeliveryText.Text=$"Доставка: {o.DeliveryFee:0.00} ₽"; TotalText.Text=$"ИТОГО: {o.Total:0.00} ₽";
            PaymentsPanel.Visibility=canSeePayments?Visibility.Visible:Visibility.Collapsed;
            RefundButton.Visibility=canSeePayments && !o.IsCancelled?Visibility.Visible:Visibility.Collapsed;
            if(canSeePayments)
            {
                var payments=PaymentRepository.GetPaymentHistory(_user,_orderId); PaymentsList.ItemsSource=payments;
                var balance=PaymentRepository.GetOrder(_user,_orderId);
                PaidText.Text=$"Оплачено за вычетом возвратов: {(balance?.Paid ?? 0m):0.00} ₽";
                RemainingText.Text=$"Остаток: {(balance?.Remaining ?? o.Total):0.00} ₽";
            }
            KitchenPrintButton.Visibility=(_user.Role is "Administrator" or "Cashier" or "Cook")?Visibility.Visible:Visibility.Collapsed;
            ClientPrintButton.Visibility=(_user.Role is "Administrator" or "Cashier" or "Cook")?Visibility.Visible:Visibility.Collapsed;
            ReadyButton.Visibility=(_user.Role is "Administrator" or "Cook") && !o.IsCancelled && o.HandoverStatus!="Issued" && o.CookingStatus!="Ready"?Visibility.Visible:Visibility.Collapsed;
            IssueButton.Visibility=(_user.Role is "Administrator" or "Cashier") && !o.IsCancelled && o.HandoverStatus!="Issued"?Visibility.Visible:Visibility.Collapsed;
            RefundButton.Visibility=canSeePayments && !o.IsCancelled ? Visibility.Visible : Visibility.Collapsed;
            RestoreButton.Visibility=_user.Role=="Administrator" && !o.IsCancelled && o.HandoverStatus=="Issued"?Visibility.Visible:Visibility.Collapsed;
            EditButton.Visibility = _user.Role is "Administrator" or "Cashier" && !o.IsCancelled && o.HandoverStatus != "Issued"
                ? Visibility.Visible : Visibility.Collapsed;
        }
        catch(Exception ex){MessageBox.Show("Не удалось открыть карточку заказа: "+ex.Message,"Ошибка",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    private void Refund_Click(object sender,RoutedEventArgs e)
    {
        try { new RefundWindow(_user,_orderId) { Owner=this }.ShowDialog(); LoadDetails(); }
        catch(Exception ex) { MessageBox.Show(ex.Message,"Возврат",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
    private void Ready_Click(object sender,RoutedEventArgs e){try{OrderManagementRepository.MarkReady(_user,_orderId);LoadDetails();}catch(Exception ex){MessageBox.Show(ex.Message,"Статус заказа");}}
    private void Issue_Click(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show("Подтвердить выдачу заказа? При наличии остатка сначала будет выполнен окончательный расчёт. После подтверждения чеков заказ попадёт в архив.",
            "Выдача заказа",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try
        {
            var payment = PaymentRepository.GetOrder(_user, _orderId);
            if (payment is null) throw new InvalidOperationException("Заказ не найден.");
            if (payment.Remaining > 0m)
            {
                var finalPayment = new PaymentWindow(_user, _orderId, isFinalSettlement: true) { Owner = this };
                if (finalPayment.ShowDialog() != true) return;
            }
            OrderManagementRepository.MarkIssued(_user,_orderId);
            LoadDetails();
        }
        catch(Exception ex)
        {
            MessageBox.Show(ex.Message,"Выдача запрещена",MessageBoxButton.OK,MessageBoxImage.Warning);
            LoadDetails();
        }
    }
    private void Restore_Click(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show("Вернуть заказ в активные? Номер сохранится, статусы приготовления и выдачи будут сброшены.","Возврат из архива",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try{OrderManagementRepository.RestoreFromArchive(_user,_orderId);LoadDetails();}catch(Exception ex){MessageBox.Show(ex.Message,"Ошибка");}
    }
    private void PrintKitchen_Click(object sender,RoutedEventArgs e){ShowPrint(ReceiptPrintingRepository.PrintOrder(_user,_orderId,"Kitchen")); RefreshPrintHistory();}
    private void PrintClient_Click(object sender,RoutedEventArgs e)
    {
        // A cook may print a guest copy at any order status after authenticating an administrator.
        var actor = _user;
        if (_user.Role == "Cook")
        {
            var prompt = new AdminPasswordWindow { Owner = this };
            if (prompt.ShowDialog() != true || prompt.Administrator is null) return;
            actor = prompt.Administrator;
        }
        ShowPrint(ReceiptPrintingRepository.PrintOrder(actor,_orderId,"Client"));
        if (actor.Role is "Administrator" or "Cashier") PrintHistoryList.ItemsSource=ReceiptPrintingRepository.GetHistory(actor,_orderId);
    }
    private void PrintPayment_Click(object sender,RoutedEventArgs e)
    {
        if(sender is Button { Tag: long paymentId }) { ShowPrint(ReceiptPrintingRepository.PrintPayment(_user,_orderId,paymentId)); RefreshPrintHistory(); }
    }
    private void RefreshPrintHistory(){if(_user.Role is "Administrator" or "Cashier") PrintHistoryList.ItemsSource=ReceiptPrintingRepository.GetHistory(_user,_orderId);}
    private void ShowPrint(ReceiptPrintResult result)=>MessageBox.Show(result.Message,"Печать чека",MessageBoxButton.OK,result.Success?MessageBoxImage.Information:MessageBoxImage.Warning);
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
}
