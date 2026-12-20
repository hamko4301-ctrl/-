using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class TimeSlotOrdersWindow : Window
{
    private readonly AppUser _user;
    private readonly DateTime _date;
    private readonly string _time;
    private readonly HashSet<long> _expandedOrderIds = new();
    private sealed record OrderRow(long Id,string Number,string Guest,string Info,string Status,string PaymentStatus,bool CanCancel,string DetailType,string DetailAddress,string DetailItems,string DetailTotal,string DetailStatus,bool IsExpanded);
    public TimeSlotOrdersWindow(AppUser user, DateTime date, string time)
    {
        InitializeComponent(); _user=user; _date=date.Date; _time=time;
        HeaderText.Text=$"ЗАКАЗЫ · {_time}";
        SubtitleText.Text=$"{_date:dddd, dd MMMM yyyy} · Активные заказы";
        LoadOrders();
    }
    private void LoadOrders()
    {
        try
        {
            var rows=ScheduleRepository.GetOrders(_user,_date)
                .Where(x=>string.Equals(x.PickupTime,_time,StringComparison.OrdinalIgnoreCase) ||
                  (TimeSpan.TryParse(x.PickupTime,out var t)&&TimeSpan.TryParse(_time,out var target)&&t==target)).ToList();
            var view=new List<OrderRow>();
            foreach(var x in rows)
            {
                var d=OrderManagementRepository.Get(_user,x.Id);
                if(d is null) continue;
                var status=x.PaymentStatus switch {"Paid"=>"ОПЛАЧЕН · "+x.StatusDisplay,"PartiallyPaid"=>"ЧАСТИЧНО ОПЛАЧЕН · "+x.StatusDisplay,_=>"НЕ ОПЛАЧЕН · "+x.StatusDisplay};
                var detailType = d.PickupType == "Delivery" ? "ДОСТАВКА" : "САМОВЫВОЗ";
                var detailAddress = d.PickupType == "Delivery" ? (string.IsNullOrWhiteSpace(d.DeliveryAddress) ? "Адрес не указан" : d.DeliveryAddress) : "Самовывоз";
                var detailItems = d.Items.Count == 0 ? "Состав заказа не найден." : string.Join(Environment.NewLine, d.Items.Select(item => item.Name + " × " + item.Quantity));
                var detailStatus = d.IsCancelled ? "Отменён" : d.HandoverStatus == "Issued" ? "Выдан" : d.CookingStatus == "Ready" ? "Готов" : "Готовится";
                view.Add(new OrderRow(x.Id,x.Number,x.Guest,
                    $"{d.Phone}  ·  {x.PickupDisplay}  ·  {d.Total:0.00} ₽  ·  Создан: {d.CreatedAt}",status,x.PaymentStatus,_user.Role is "Administrator" or "Cashier",
                    detailType,detailAddress,detailItems,"СУММА ЗАКАЗА: " + d.Total.ToString("0.00") + " ₽","СТАТУС: " + detailStatus,_expandedOrderIds.Contains(x.Id)));
            }
            OrdersList.ItemsSource=view;
            StatusText.Text=$"Активных заказов: {view.Count}";
        }
        catch(Exception ex){MessageBox.Show("Не удалось загрузить заказы: "+ex.Message,"Заказы",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    private long Id(object sender)=>((FrameworkElement)sender).Tag is long id?id:0;
    private void Details_Click(object sender, RoutedEventArgs e)
    {
        var id = Id(sender);
        if (id <= 0) return;
        if (!_expandedOrderIds.Add(id)) _expandedOrderIds.Remove(id);
        LoadOrders();
    }
    private void Edit_Click(object sender,RoutedEventArgs e)
    {
        var id=Id(sender);
        try
        {
            var eligibility = OrderEditEligibilityService.Open(_user, id);
            if (!eligibility.IsAllowed || eligibility.Session is null)
            {
                MessageBox.Show(eligibility.Reason, "Редактирование запрещено", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadOrders();
                return;
            }

            new MenuWindow(eligibility.Session, _user) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть редактирование заказа: " + ex.Message, "Редактирование", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        LoadOrders();
    }
    private void Pay_Click(object sender,RoutedEventArgs e)
    {
        if(_user.Role=="Cook") return;
        var id=Id(sender);
        new PaymentWindow(_user,id){Owner=this}.ShowDialog();
        LoadOrders();
    }
    private void Issue_Click(object sender,RoutedEventArgs e)
    {
        if(_user.Role=="Cook") return;
        var id=Id(sender);
        if(MessageBox.Show("Подтвердить выдачу полностью оплаченного заказа?","Выдача",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try{OrderManagementRepository.MarkIssued(_user,id);LoadOrders();}
        catch(Exception ex){MessageBox.Show(ex.Message,"Выдача запрещена",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void Delete_Click(object sender,RoutedEventArgs e)
    {
        if (_user.Role == "Cook")
        {
            MessageBox.Show("Повар не может отменять заказы.", "Отмена запрещена", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var id=Id(sender);
        if (id <= 0) return;

        try
        {
            var order=OrderManagementRepository.Get(_user,id);
            if(order is null)
            {
                MessageBox.Show("Заказ не найден.", "Отмена заказа", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if(order.IsCancelled)
            {
                MessageBox.Show("Заказ уже отменён.", "Отмена заказа", MessageBoxButton.OK, MessageBoxImage.Information);
                LoadOrders();
                return;
            }
            if(order.HandoverStatus=="Issued")
            {
                MessageBox.Show("Выданный заказ отменить нельзя.", "Отмена запрещена", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dialog=new CancelOrderWindow(order.Number,order.Guest,order.PickupDisplay,
                order.PickupDate,order.PickupTime,order.Total) { Owner=this };
            if(dialog.ShowDialog()!=true) return;

            OrderManagementRepository.CancelOrder(_user,id,dialog.CancellationReason);
            new NotificationToast("Заказ отменён", $"Заказ № {order.Number} отменён. Причина сохранена в истории.").Show();
            LoadOrders();
        }
        catch(Exception ex)
        {
            MessageBox.Show(ex.Message,"Отмена запрещена",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
}