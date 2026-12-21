using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class TimeSlotOrdersWindow : Window
{
    private readonly AppUser _user;
    private readonly DateTime _date;
    private readonly string _time;
    private readonly HashSet<long> _expandedOrderIds = new();
    private readonly Dictionary<long, AppUser> _expandedAdminActors = new();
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
                var detailActor = _expandedAdminActors.TryGetValue(x.Id, out var authorizedActor) ? authorizedActor : _user;
                var d=OrderManagementRepository.Get(detailActor,x.Id);
                if(d is null) continue;
                var status = _user.Role == "Cook" ? x.StatusDisplay : x.PaymentStatus switch
                {
                    "Paid" => "ОПЛАЧЕН · " + x.StatusDisplay,
                    "PartiallyPaid" => "ЧАСТИЧНО ОПЛАЧЕН · " + x.StatusDisplay,
                    _ => "НЕ ОПЛАЧЕН · " + x.StatusDisplay
                };
                var detailType = d.PickupType == "Delivery" ? "ДОСТАВКА" : "САМОВЫВОЗ";
                var detailAddress = d.PickupType == "Delivery" ? d.DeliveryAddressDisplay : "Самовывоз";
                var detailItems = d.Items.Count == 0 ? "Состав заказа не найден." : string.Join(Environment.NewLine, d.Items.Select(item => item.Name + " × " + item.Quantity));
                var detailStatus = d.IsCancelled ? "Отменён" : d.HandoverStatus == "Issued" ? "Выдан" : d.CookingStatus == "Ready" ? "Готов" : "Готовится";
                var info = detailActor.Role == "Cook"
                    ? $"{x.PickupDisplay}  ·  Создан: {d.CreatedAt}"
                    : $"{d.Phone}  ·  {x.PickupDisplay}  ·  {d.Total:0.00} ₽  ·  Создан: {d.CreatedAt}";
                view.Add(new OrderRow(x.Id,x.Number,x.Guest,info,status,x.PaymentStatus,true,
                    detailType,detailAddress,detailItems,"СУММА ЗАКАЗА: " + d.Total.ToString("0.00") + " ₽","СТАТУС: " + detailStatus,_expandedOrderIds.Contains(x.Id)));
            }
            OrdersList.ItemsSource=view;
            StatusText.Text=$"Активных заказов: {view.Count}";
        }
        catch(Exception ex){MessageBox.Show("Не удалось загрузить заказы: "+ex.Message,"Заказы",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    private long Id(object sender)=>((FrameworkElement)sender).Tag is long id?id:0;
    private AppUser? RequestAdministrator()
    {
        var prompt = new AdminPasswordWindow { Owner = this };
        if (prompt.ShowDialog() != true || prompt.Administrator is null) return null;
        // Временное право администратора только для текущего действия;
        // в истории сохраняется фактический сотрудник.
        return new AppUser(_user.Id, _user.DisplayName, _user.Login, "Administrator", _user.IsTestMode);
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        var id = Id(sender);
        if (id <= 0) return;
        if (_expandedOrderIds.Contains(id))
        {
            _expandedOrderIds.Remove(id);
            _expandedAdminActors.Remove(id);
        }
        else
        {
            if (_user.Role == "Cook")
            {
                var admin = RequestAdministrator();
                if (admin is null) return;
                _expandedAdminActors[id] = admin;
            }
            _expandedOrderIds.Add(id);
        }
        LoadOrders();
    }
    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var id = Id(sender);
        if (id <= 0) return;

        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            StaysOpen = false
        };

        var clientItem = new MenuItem { Header = "Клиентский чек" };
        clientItem.Click += (_, _) => PrintOrder(id, "Client");
        var kitchenItem = new MenuItem { Header = "Чек на кухню" };
        kitchenItem.Click += (_, _) => PrintOrder(id, "Kitchen");

        menu.Items.Add(clientItem);
        menu.Items.Add(kitchenItem);
        menu.IsOpen = true;
    }

    private AppUser? RequestAuthenticatedAdministrator()
    {
        var prompt = new AdminPasswordWindow { Owner = this };
        return prompt.ShowDialog() == true ? prompt.Administrator : null;
    }

    private void PrintOrder(long orderId, string receiptType)
    {
        try
        {
            // Клиентский чек для повара требует подтверждения реальной учётной записи администратора.
            // Не подменяем роль текущего сотрудника: RoleAccess сверяет роль с базой данных.
            var actor = receiptType == "Client" && _user.Role == "Cook"
                ? RequestAuthenticatedAdministrator()
                : _user;
            if (actor is null) return;

            var result = ReceiptPrintingRepository.PrintOrder(actor, orderId, receiptType);
            MessageBox.Show(result.Message,
                result.Success ? "Печать чека" : "Ошибка печати",
                MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось отправить чек на печать. Заказ не изменён.\\n" + ex.Message,
                "Ошибка печати", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Edit_Click(object sender,RoutedEventArgs e)
    {
        var id=Id(sender);
        var actor = _user.Role == "Cook" ? RequestAdministrator() : _user;
        if (actor is null) return;
        try
        {
            var eligibility = OrderEditEligibilityService.Open(actor, id);
            if (!eligibility.IsAllowed || eligibility.Session is null)
            {
                MessageBox.Show(eligibility.Reason, "Редактирование запрещено", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadOrders();
                return;
            }

            new MenuWindow(eligibility.Session, actor) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть редактирование заказа: " + ex.Message, "Редактирование", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        LoadOrders();
    }
    private void Pay_Click(object sender,RoutedEventArgs e)
    {
        var actor = _user.Role == "Cook" ? RequestAdministrator() : _user;
        if (actor is null) return;
        var id=Id(sender);
        new PaymentWindow(actor,id){Owner=this}.ShowDialog();
        LoadOrders();
    }
    private void Issue_Click(object sender,RoutedEventArgs e)
    {
        var actor = _user.Role == "Cook" ? RequestAdministrator() : _user;
        if (actor is null) return;
        var id=Id(sender);
        if(MessageBox.Show("Подтвердить выдачу заказа? Если осталась сумма, сначала откроется окончательный расчёт. Заказ будет выдан после подтверждения фискального чека.",
            "Выдача",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try
        {
            var payment = PaymentRepository.GetOrder(actor, id);
            if (payment is null) throw new InvalidOperationException("Заказ не найден.");
            if (payment.Remaining > 0m)
            {
                var finalPayment = new PaymentWindow(actor, id, isFinalSettlement: true) { Owner = this };
                if (finalPayment.ShowDialog() != true) return;
            }
            OrderManagementRepository.MarkIssued(actor,id);
            LoadOrders();
        }
        catch(Exception ex)
        {
            MessageBox.Show(ex.Message,"Выдача запрещена",MessageBoxButton.OK,MessageBoxImage.Warning);
            LoadOrders();
        }
    }
    private void Delete_Click(object sender,RoutedEventArgs e)
    {
        var actor = _user.Role == "Cook" ? RequestAdministrator() : _user;
        if (actor is null) return;

        var id=Id(sender);
        if (id <= 0) return;

        try
        {
            var order=OrderManagementRepository.Get(actor,id);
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

            OrderManagementRepository.CancelOrder(actor,id,dialog.CancellationReason);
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