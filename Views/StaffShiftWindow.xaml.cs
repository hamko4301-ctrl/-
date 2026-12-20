using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public sealed record StaffGridItem(long Id,string Name,string Role,bool IsActive,string Login)
{
    public string ActiveText => IsActive ? "Активен" : "Отключён";
}
public sealed record CookGridItem(long Id,string Name,string StartedText,string EndedText,string TypeText);

public partial class StaffShiftWindow : Window
{
    private readonly AppUser _actor;
    public StaffShiftWindow(AppUser actor)
    {
        InitializeComponent(); _actor=actor;
        try { RoleAccess.Require(actor, "Administrator"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(ex.Message); Close(); return; }
        RefreshAll();
    }

    private void RefreshAll()
    {
        StaffGrid.ItemsSource=StaffShiftRepository.GetStaff(_actor).Select(x=>new StaffGridItem(x.Id,x.Name,x.Role,x.IsActive,x.Login)).ToList();
        var cooks=StaffShiftRepository.GetStaff(_actor).Where(x=>x.Role=="Cook"&&x.IsActive).ToList();
        PrimaryCookBox.ItemsSource=cooks;
        ShiftCooksGrid.ItemsSource=StaffShiftRepository.GetActiveShiftCooks(_actor).Select(x=>new CookGridItem(x.UserId,x.Name,x.StartedAt.ToLocalTime().ToString("dd.MM HH:mm"),x.EndedAt?.ToLocalTime().ToString("dd.MM HH:mm")??"В смене",x.IsPrimary?"Основной":"Дополнительный")).ToList();
        bool open=StaffShiftRepository.GetOpenShiftId()!=null;
        if(open)
        {
            var shiftId=StaffShiftRepository.GetOpenShiftId();
            if(shiftId.HasValue)
            {
                try
                {
                    var summary=StaffShiftRepository.GetShiftCloseSummary(_actor,shiftId.Value);
                    var expires=summary.OpenedAt.AddHours(20);
                    var remaining=expires-DateTimeOffset.Now;
                    ShiftStatusText.Text=$"Смена открыта. Размен: {summary.OpeningCash:N2} ₽. {(remaining>TimeSpan.Zero?$"До истечения: {remaining.TotalHours:N1} ч.":"Смена просрочена; новые платежи и возвраты запрещены.")}";
                }
                catch
                {
                    ShiftStatusText.Text="Смена открыта. Участие поваров фиксируется по времени.";
                }
            }
        }
        else ShiftStatusText.Text="Смена не открыта.";
        if(!open) PayrollText.Text="";
    }

    private void CreateStaff_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var role=(RoleBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()??"Cashier";
            StaffShiftRepository.CreateStaff(_actor,NameBox.Text,role,PinBox.Password);
            NameBox.Clear(); PinBox.Clear(); RefreshAll(); MessageBox.Show("Сотрудник создан.","Персонал");
        }
        catch(Exception ex){MessageBox.Show(ex.Message,"Не удалось создать сотрудника",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void ToggleStaff_Click(object sender,RoutedEventArgs e)
    {
        if(StaffGrid.SelectedItem is not StaffGridItem staff){MessageBox.Show("Выберите сотрудника.");return;}
        try{StaffShiftRepository.SetStaffActive(_actor,staff.Id,!staff.IsActive);RefreshAll();}
        catch(Exception ex){MessageBox.Show(ex.Message,"Ошибка");}
    }
    private void OpenShift_Click(object sender,RoutedEventArgs e)
    {
        if(PrimaryCookBox.SelectedValue is not long id){MessageBox.Show("Выберите основного повара.");return;}
        if(!decimal.TryParse(OpeningCashBox.Text,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.CurrentCulture,out var openingCash) &&
           !decimal.TryParse(OpeningCashBox.Text,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out openingCash))
        { MessageBox.Show("Введите корректную сумму размена."); return; }
        if(openingCash==0m && MessageBox.Show("Вы указали нулевой начальный размен. Подтвердить открытие смены без наличности?",
            "Подтверждение нулевого размена",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try{StaffShiftRepository.OpenShift(_actor,id,openingCash,openingCash==0m);RefreshAll();}
        catch(Exception ex){MessageBox.Show(ex.Message,"Не удалось открыть смену",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void AddCook_Click(object sender,RoutedEventArgs e)
    {
        if(PrimaryCookBox.SelectedValue is not long id){MessageBox.Show("Выберите повара в списке.");return;}
        try{StaffShiftRepository.AddAdditionalCook(_actor,id);RefreshAll();}
        catch(Exception ex){MessageBox.Show(ex.Message,"Не удалось добавить повара",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void EndCook_Click(object sender,RoutedEventArgs e)
    {
        if(ShiftCooksGrid.SelectedItem is not CookGridItem cook){MessageBox.Show("Выберите дополнительного повара.");return;}
        try{StaffShiftRepository.EndAdditionalCook(_actor,cook.Id);RefreshAll();}
        catch(Exception ex){MessageBox.Show(ex.Message,"Не удалось завершить участие",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void CloseShift_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var shiftId=StaffShiftRepository.GetOpenShiftId();
            if(!shiftId.HasValue)throw new InvalidOperationException("Нет открытой смены.");
            var preview=StaffShiftRepository.GetShiftCloseSummary(_actor,shiftId.Value);
            var confirmation=new ShiftCloseConfirmationWindow(preview){Owner=this};
            if(confirmation.ShowDialog()!=true)return;
            var s=StaffShiftRepository.CloseShift(_actor,confirmation.CountedCashAmount,preview); RefreshAll();
            var cookLines=StaffShiftRepository.GetCookPayrollLines(_actor,s.Id);
            var cash=StaffShiftRepository.GetShiftCloseSummary(_actor,s.Id);
            PayrollText.Text=$"Смена №{s.Id} закрыта\nРазмен: {cash.OpeningCash:N2} ₽\nПринята наличность: {cash.CashReceived:N2} ₽\nСдача: {cash.Change:N2} ₽\nНаличные возвраты: {cash.CashRefunds:N2} ₽\nОжидаемая наличность: {cash.ExpectedCash:N2} ₽\nФактически пересчитано: {cash.CountedCashAmount:N2} ₽\nРасхождение: {cash.CashVarianceAmount:N2} ₽\nКарты: {cash.CardPayments:N2} ₽\nПереводы: {cash.TransferPayments:N2} ₽\nВозвраты картой: {cash.CardRefunds:N2} ₽\nВозвраты переводом: {cash.TransferRefunds:N2} ₽\nПлатежей: {cash.PaymentCount}; возвратов: {cash.RefundCount}\nОплаченная выручка: {s.GrossPaidRevenue:N2} ₽\nВозвраты: {s.Refunds:N2} ₽\nЧистая выручка: {s.NetRevenue:N2} ₽\nФиксированная часть: {s.FixedPayroll:N2} ₽\nПроцентная часть: {s.PercentagePayroll:N2} ₽\nВсего зарплата: {s.TotalPayroll:N2} ₽\n\nНачисления поварам:\n"+string.Join("\n",cookLines);
        }
        catch(Exception ex){RefreshAll();MessageBox.Show(ex.Message,"Нельзя закрыть смену",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
}
