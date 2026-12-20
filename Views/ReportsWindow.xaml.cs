using System.Windows;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class ReportsWindow : Window
{
    private readonly AppUser _actor;
    public ReportsWindow(AppUser actor)
    {
        InitializeComponent(); _actor=actor;
        try { RoleAccess.Require(actor, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message, "Доступ запрещён"); Close(); return; }
        FromDate.SelectedDate=DateTime.Today; ToDate.SelectedDate=DateTime.Today;
        BuildReport();
    }
    private void BuildReport()
    {
        try
        {
            if(FromDate.SelectedDate is not DateTime from || ToDate.SelectedDate is not DateTime to)
                throw new InvalidOperationException("Укажите обе даты отчётного периода.");
            var r=ReportingRepository.Build(_actor,from,to); var t=r.Totals;
            GrossText.Text=$"{t.GrossPayments:N2} ₽"; RefundText.Text=$"{t.Refunds:N2} ₽";
            NetText.Text=$"{t.NetRevenue:N2} ₽"; OrdersText.Text=$"{t.Orders}  (оплачено: {t.FullyPaidOrders})";
            DiscountText.Text=$"{t.Discounts:N2} ₽"; AverageText.Text=$"{t.AverageCheck:N2} ₽";
            GuestsText.Text=t.UniqueGuests.ToString(); GuestSplitText.Text=$"{t.NewGuests} / {t.ReturningGuests}";
            HoursGrid.ItemsSource=r.Hours.Select(x=>new { Час=$"{x.Hour:00}:00", Заказов=x.Orders, Сумма=$"{x.Revenue:N2} ₽" }).ToList();
            DishesGrid.ItemsSource=r.Dishes.Select(x=>new { Блюдо=x.Name, Количество=x.Count, Сумма=$"{x.Amount:N2} ₽" }).ToList();
            ReturnsGrid.ItemsSource=r.DishReturns.Select(x=>new { Блюдо=x.Name, Количество=x.Count, Сумма=$"{x.Amount:N2} ₽" }).ToList();
            CashiersGrid.ItemsSource=r.Cashiers.Select(x=>new { Кассир=x.Name, Платежей=x.Count, Сумма=$"{x.Amount:N2} ₽" }).ToList();
            MethodsGrid.ItemsSource=r.PaymentMethods.Concat(r.RefundMethods).Select(x=>new { Способ=x.Name, Операций=x.Count, Сумма=$"{x.Amount:N2} ₽", Тип=x.Detail }).ToList();
            PayrollGrid.ItemsSource=r.Payroll.Select(x=>new { Повар=x.Cook, Смен=x.Shifts, Фиксированная=$"{x.Fixed:N2} ₽", Процент=$"{x.Percentage:N2} ₽", Всего=$"{x.Total:N2} ₽" }).ToList();
            StatusText.Text=$"Период: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}. Данные сформированы: {DateTime.Now:HH:mm:ss}";
        }
        catch(Exception ex){StatusText.Text=ex.Message; MessageBox.Show(ex.Message,"Не удалось сформировать отчёт",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void Build_Click(object sender,RoutedEventArgs e)=>BuildReport();
    private void Today_Click(object sender,RoutedEventArgs e){FromDate.SelectedDate=ToDate.SelectedDate=DateTime.Today;BuildReport();}
    private void Yesterday_Click(object sender,RoutedEventArgs e){FromDate.SelectedDate=ToDate.SelectedDate=DateTime.Today.AddDays(-1);BuildReport();}
    private void Week_Click(object sender,RoutedEventArgs e){FromDate.SelectedDate=DateTime.Today.AddDays(-6);ToDate.SelectedDate=DateTime.Today;BuildReport();}
    private void Month_Click(object sender,RoutedEventArgs e){FromDate.SelectedDate=DateTime.Today.AddDays(-29);ToDate.SelectedDate=DateTime.Today;BuildReport();}
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
}
