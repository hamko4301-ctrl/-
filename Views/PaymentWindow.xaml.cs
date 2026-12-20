using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class PaymentWindow : Window
{
    private readonly AppUser _user;
    private readonly long _orderId;
    private bool _busy;
    private OrderPaymentSummary? _order;
    public PaymentWindow(AppUser user,long orderId)
    {
        InitializeComponent(); _user=user; _orderId=orderId;
        RefreshData();
    }
    private static bool TryMoney(TextBox box,out decimal value)
    {
        return decimal.TryParse(box.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out value) ||
               decimal.TryParse(box.Text,NumberStyles.Number,CultureInfo.InvariantCulture,out value);
    }
    private decimal Amount(TextBox box)
    {
        if(!TryMoney(box,out var v)||v<0) throw new InvalidOperationException("Введите корректную неотрицательную сумму для каждого выбранного способа оплаты.");
        return decimal.Round(v,2,MidpointRounding.AwayFromZero);
    }
    private void RefreshData()
    {
        _order=PaymentRepository.GetOrder(_user,_orderId);
        if(_order is null){MessageBox.Show("Заказ не найден.","Оплата");Close();return;}
        OrderTitle.Text=$"ЗАКАЗ № {_order.OrderNumber} · {_order.GuestName}";
        OrderInfo.Text=$"{(_order.PickupType=="Delivery"?"Доставка":"Самовывоз")} · Создан: {_order.CreatedAt}";
        TotalText.Text=$"{_order.Total:0.00} ₽"; PaidText.Text=$"{_order.Paid:0.00} ₽"; RemainingText.Text=$"{_order.Remaining:0.00} ₽";
        PaymentsList.ItemsSource=PaymentRepository.GetPaymentHistory(_user,_orderId)
            .Select(p=>p.Method=="Cash"
                ?$"{p.CreatedAt:dd.MM.yyyy HH:mm} · Наличные · зачтено {p.CashAppliedAmount:0.00} ₽ · принято {p.CashReceivedAmount:0.00} ₽ · сдача {p.ChangeAmount:0.00} ₽ · {p.CashierName}"
                :$"{p.CreatedAt:dd.MM.yyyy HH:mm} · {p.MethodDisplay} · {p.Amount:0.00} ₽ · сдача 0.00 ₽ · {p.CashierName}").ToList();
        NeedText.Text=$"{_order.Remaining:0.00} ₽";
        RegisterButton.IsEnabled=_order.Remaining>0m&&_order.PaymentStatus!="Refunded"&&!_busy;
        UpdateTotals();
    }
    private void Mode_Changed(object sender,RoutedEventArgs e)=>UpdateTotals();
    private void Method_Changed(object sender,RoutedEventArgs e)
    {
        if(CashAmount is null)return;
        CashAmount.IsEnabled=CashCheck.IsChecked==true;
        TransferAmount.IsEnabled=TransferCheck.IsChecked==true;
        CardAmount.IsEnabled=CardCheck.IsChecked==true;
        UpdateTotals();
    }
    private void UpdateTotals()
    {
        if(_order is null||EnteredText is null)return;
        decimal total=0;
        if(TryMoney(CashAmount,out var a)) total+=CashCheck.IsChecked==true?a:0;
        if(TryMoney(TransferAmount,out var b)) total+=TransferCheck.IsChecked==true?b:0;
        if(TryMoney(CardAmount,out var c)) total+=CardCheck.IsChecked==true?c:0;
        EnteredText.Text=$"{total:0.00} ₽";
        var rem=_order.Remaining;
        NeedText.Text=$"{Math.Max(0m,rem):0.00} ₽";
        var change=total-rem;
        var cashEntered=CashCheck.IsChecked==true&&TryMoney(CashAmount,out var cashValue)?cashValue:0m;
        if(change>0)
            ChangeText.Text=cashEntered>0
                ?$"СДАЧА НАЛИЧНЫМИ: {change:0.00} ₽ · потребуется подтверждение выдачи сдачи."
                :"СДАЧА НЕ ПОЛАГАЕТСЯ ДЛЯ ОПЛАТЫ БЕЗ НАЛИЧНЫХ.";
        else
            ChangeText.Text=PartialMode.IsChecked==true?"Частичная сумма может быть любой.":"Введите сумму, покрывающую остаток заказа.";
    }
    private void Register_Click(object sender,RoutedEventArgs e)
    {
        if(_busy||_order is null)return;
        try
        {
            var selected=new List<(string Method,decimal Amount)>();
            if(CashCheck.IsChecked==true)selected.Add(("Cash",Amount(CashAmount)));
            if(TransferCheck.IsChecked==true)selected.Add(("Transfer",Amount(TransferAmount)));
            if(CardCheck.IsChecked==true)selected.Add(("Card",Amount(CardAmount)));
            if(selected.Count==0)throw new InvalidOperationException("Выберите хотя бы один способ оплаты.");
            if(selected.Any(x=>x.Amount<=0m))throw new InvalidOperationException("Для каждого выбранного способа укажите сумму больше нуля.");
            var entered=selected.Sum(x=>x.Amount);
            var remaining=_order.Remaining;
            if(FullMode.IsChecked==true && entered<remaining)
                throw new InvalidOperationException($"Для полной оплаты не хватает {(remaining-entered):0.00} ₽.");

            var cashPart=selected.FirstOrDefault(x=>x.Method=="Cash").Amount;
            var nonCashEntered=selected.Where(x=>x.Method!="Cash").Sum(x=>x.Amount);
            var payments=new List<PaymentPart>();

            if(entered>remaining)
            {
                if(cashPart<=0m)
                    throw new InvalidOperationException("Сдача возможна только при внесении наличных.");
                if(nonCashEntered>remaining)
                    throw new InvalidOperationException("Сумма карты или перевода не может превышать остаток заказа.");

                var cashToRegister=decimal.Round(remaining-nonCashEntered,2,MidpointRounding.AwayFromZero);
                if(cashToRegister<0m || cashToRegister>cashPart)
                    throw new InvalidOperationException("Некорректная разбивка смешанной оплаты.");
                var change=decimal.Round(cashPart-cashToRegister,2,MidpointRounding.AwayFromZero);
                if(change>0m && MessageBox.Show($"Внесено наличных сверх остатка. Сдача: {change:0.00} ₽. Подтвердить выдачу сдачи?","Подтверждение сдачи",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)
                    return;

                foreach(var item in selected)
                {
                    if(item.Method=="Cash")
                    {
                        if(cashToRegister>0m)
                            payments.Add(new PaymentPart("Cash",cashToRegister,cashPart,cashToRegister,change));
                    }
                    else if(item.Amount>0m)
                    {
                        payments.Add(new PaymentPart(item.Method,item.Amount,0m,0m,0m));
                    }
                }
            }
            else
            {
                foreach(var item in selected)
                {
                    if(item.Method=="Cash")
                        payments.Add(new PaymentPart("Cash",item.Amount,item.Amount,item.Amount,0m));
                    else
                        payments.Add(new PaymentPart(item.Method,item.Amount,0m,0m,0m));
                }
            }

            if(payments.Sum(x=>x.Amount)>remaining)
                throw new InvalidOperationException("Сумма платежей не может превышать остаток заказа.");

            _busy=true;RegisterButton.IsEnabled=false;
            var batchKey=Guid.NewGuid().ToString("N");
            var batchResult=PaymentRepository.RegisterMixedPayment(_user,_orderId,payments,batchKey);
            var fiscalStatus = _user.IsTestMode
                ? "Тестовый режим: платёж сохранён без фискализации."
                : FiscalRepository.GetUserStatusText("fiscal:payment:"+batchKey);
            var latest=PaymentRepository.GetOrder(_user,_orderId);
            if(latest?.Remaining==0m)
            {
                var receipt=ReceiptPrintingRepository.PrintOrder(_user,_orderId,"Client");
                FeedbackText.Text="Заказ полностью оплачен. "+fiscalStatus;
                MessageBox.Show(this,(_user.IsTestMode ? "Тестовая оплата сохранена." : "Финансовая оплата сохранена.")+"\n\n"+fiscalStatus+"\n\n"+receipt.Message,
                    "Оплата",MessageBoxButton.OK,receipt.Success?MessageBoxImage.Information:MessageBoxImage.Warning);
                RefreshData();
                DialogResult=true;
                return;
            }
            FeedbackText.Text="Частичная оплата зарегистрирована. "+fiscalStatus;
            RefreshData();
            CashCheck.IsChecked=TransferCheck.IsChecked=CardCheck.IsChecked=false;
            CashAmount.Text=TransferAmount.Text=CardAmount.Text="0";
        }
        catch(Exception ex){MessageBox.Show("Не удалось зарегистрировать оплату.\n\n"+ex.Message,"Оплата",MessageBoxButton.OK,MessageBoxImage.Warning);}
        finally{_busy=false;if(IsLoaded)RegisterButton.IsEnabled=_order is {Remaining:>0m}&&_order.PaymentStatus!="Refunded";}
    }
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
}