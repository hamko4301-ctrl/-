using System.Globalization;
using Microsoft.Data.Sqlite;
using FeniksBagan.Security;

namespace FeniksBagan.Data;

public sealed record StaffRow(long Id, string Name, string Role, bool IsActive, string Login);
public sealed record ShiftCookRow(long UserId, string Name, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, bool IsPrimary);
public sealed record ShiftSummary(long Id, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, string PrimaryCook,
    decimal GrossPaidRevenue, decimal Refunds, decimal NetRevenue, decimal FixedPayroll,
    decimal PercentagePayroll, decimal TotalPayroll, string Status);
public sealed record ShiftOperationRow(long Id, string OperationType, long OrderId, decimal Amount,
    string Method, decimal CashReceived, decimal Change, DateTimeOffset CreatedAt,
    long? UserId, string EmployeeName, string FiscalStatus);
public sealed record ShiftCloseSummary(long ShiftId, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt,
    decimal OpeningCash, decimal CashReceived, decimal Change, decimal CashRefunds,
    decimal ExpectedCash, decimal? CountedCashAmount, decimal? CashVarianceAmount,
    decimal CardPayments, decimal TransferPayments,
    decimal CardRefunds, decimal TransferRefunds, int PaymentCount, int RefundCount,
    IReadOnlyList<ShiftOperationRow> Operations);
public sealed record ShiftExpiryWarning(long ShiftId, DateTimeOffset ExpiresAt, bool IsExpired);

public static class StaffShiftRepository
{
    private static decimal Money(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    private static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    public static IReadOnlyList<StaffRow> GetStaff(AppUser actor)
    {
        RequireAdmin(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Role,IsActive,Login FROM Users WHERE Role IN ('Cashier','Cook') ORDER BY Role,DisplayName";
        using var r = q.ExecuteReader(); var rows = new List<StaffRow>();
        while (r.Read()) rows.Add(new StaffRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3) == 1, r.GetString(4)));
        return rows;
    }

    public static void CreateStaff(AppUser actor, string name, string role, string pin)
    {
        RequireAdmin(actor);
        name = name.Trim();
        if (name.Length < 2) throw new ArgumentException("Укажите имя сотрудника.");
        if (role is not ("Cashier" or "Cook")) throw new ArgumentException("Допустимы только роли кассира и повара.");
        if (pin.Length != 4 || pin.Any(ch => ch < '0' || ch > '9')) throw new ArgumentException("PIN должен состоять ровно из четырёх цифр.");
        if (role == "Cashier")
        {
            using var checkConnection = new SqliteConnection(Database.ConnectionString); checkConnection.Open();
            using var existing = checkConnection.CreateCommand();
            existing.CommandText = "SELECT CredentialSalt,CredentialHash FROM Users WHERE Role='Cashier'";
            using var reader = existing.ExecuteReader();
            while (reader.Read())
                if (PasswordHasher.Verify(pin, reader.GetString(0), reader.GetString(1)))
                    throw new InvalidOperationException("Этот PIN уже назначен другому кассиру. Выберите другой PIN.");
        }
        var (salt, hash) = PasswordHasher.Hash(pin);
        string login = $"{role.ToLowerInvariant()}_{Guid.NewGuid():N}";
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,IsActive,CreatedAt) VALUES($n,$l,$r,$s,$h,1,$d)";
        q.Parameters.AddWithValue("$n", name); q.Parameters.AddWithValue("$l", login); q.Parameters.AddWithValue("$r", role);
        q.Parameters.AddWithValue("$s", salt); q.Parameters.AddWithValue("$h", hash); q.Parameters.AddWithValue("$d", Stamp(DateTimeOffset.Now));
        q.ExecuteNonQuery();
    }

    public static void SetStaffActive(AppUser actor, long staffId, bool active)
    {
        RequireAdmin(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"UPDATE Users SET IsActive=$active WHERE Id=$id AND Role IN ('Cashier','Cook')
AND ($active=1 OR NOT EXISTS(SELECT 1 FROM ShiftCookAssignments a JOIN Shifts s ON s.Id=a.ShiftId WHERE a.CookUserId=Users.Id AND s.Status='Open' AND a.EndedAt IS NULL))";
        q.Parameters.AddWithValue("$active", active ? 1 : 0); q.Parameters.AddWithValue("$id", staffId);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Сотрудник не найден или участвует в открытой смене.");
    }

    public static IReadOnlyList<StaffRow> GetActiveCashiers()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Role,IsActive,Login FROM Users WHERE Role='Cashier' AND IsActive=1 ORDER BY DisplayName";
        using var r = q.ExecuteReader(); var rows = new List<StaffRow>();
        while (r.Read()) rows.Add(new StaffRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3) == 1, r.GetString(4)));
        return rows;
    }

    public static bool AuthenticateCashierByPin(long cashierId, string pin, out AppUser? user)
    {
        user = null;
        if (cashierId <= 0 || pin.Length != 4 || pin.Any(ch => ch < '0' || ch > '9')) return false;
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Login,Role,CredentialSalt,CredentialHash FROM Users WHERE Id=$id AND Role='Cashier' AND IsActive=1";
        q.Parameters.AddWithValue("$id", cashierId);
        using var r = q.ExecuteReader();
        if (r.Read() && PasswordHasher.Verify(pin, r.GetString(4), r.GetString(5)))
        { user = new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)); return true; }
        return false;
    }

    public static bool AuthenticateCashierByPin(string pin, out AppUser? user)
    {
        user = null;
        if (pin.Length != 4 || pin.Any(ch => ch < '0' || ch > '9')) return false;
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Login,Role,CredentialSalt,CredentialHash FROM Users WHERE Role='Cashier' AND IsActive=1";
        using var r = q.ExecuteReader();
        while (r.Read())
            if (PasswordHasher.Verify(pin, r.GetString(4), r.GetString(5)))
            { user = new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)); return true; }
        return false;
    }

    public static long? GetOpenShiftId()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT Id FROM Shifts WHERE Status='Open' LIMIT 1";
        var value = q.ExecuteScalar(); return value is null || value is DBNull ? null : Convert.ToInt64(value);
    }

    public static (bool IsOpen, bool IsExpired, DateTimeOffset? ExpiresAt) GetDashboardShiftStatus()
    {
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT ExpiresAt,OpenedAt FROM Shifts WHERE Status='Open' ORDER BY Id DESC LIMIT 1";
        using var r = q.ExecuteReader();
        if (!r.Read()) return (false, false, null);
        var opened = DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture);
        var expires = r.IsDBNull(0) ? opened.AddHours(20) : DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture);
        return (true, DateTimeOffset.Now >= expires, expires);
    }

    public static void OpenShift(AppUser actor, long primaryCookId, decimal openingCash, bool zeroCashConfirmed)
    {
        RequireAdmin(actor);
        if (openingCash < 0m) throw new InvalidOperationException("Размен не может быть отрицательным.");
        if (openingCash == 0m && !zeroCashConfirmed)
            throw new InvalidOperationException("Открытие смены с нулевым разменом требует явного подтверждения.");
        openingCash = decimal.Round(openingCash, 2, MidpointRounding.AwayFromZero);
        FiscalOperationCoordinator.ValidateProviderShiftForOpening();

        using var c = new SqliteConnection(Database.ConnectionString); c.Open(); using var tx = c.BeginTransaction(deferred: false);
        using (var openShift = c.CreateCommand())
        {
            openShift.Transaction = tx;
            openShift.CommandText = "SELECT COUNT(*) FROM Shifts WHERE Status='Open'";
            if (Convert.ToInt64(openShift.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("Предыдущая смена ещё открыта. Сначала закройте её.");
        }
        using (var check = c.CreateCommand())
        {
            check.Transaction = tx; check.CommandText = "SELECT COUNT(*) FROM Users WHERE Id=$id AND Role='Cook' AND IsActive=1";
            check.Parameters.AddWithValue("$id", primaryCookId);
            if (Convert.ToInt64(check.ExecuteScalar()) != 1) throw new InvalidOperationException("Основной повар не найден или отключён.");
        }
        var now = DateTimeOffset.Now;
        using (var insert = c.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = @"INSERT INTO Shifts(OpenedAt,OpenedByUserId,PrimaryCookUserId,Status,OpeningCashAmount,ExpiresAt)
VALUES($at,$by,$cook,'Open',$opening,$expires)";
            insert.Parameters.AddWithValue("$at", Stamp(now));
            insert.Parameters.AddWithValue("$by", actor.Id);
            insert.Parameters.AddWithValue("$cook", primaryCookId);
            insert.Parameters.AddWithValue("$opening", openingCash.ToString("0.00", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$expires", Stamp(now.AddHours(20)));
            insert.ExecuteNonQuery();
        }
        long shiftId;
        using (var id = c.CreateCommand()) { id.Transaction = tx; id.CommandText = "SELECT last_insert_rowid()"; shiftId = Convert.ToInt64(id.ExecuteScalar()); }
        using (var assign = c.CreateCommand())
        {
            assign.Transaction = tx;
            assign.CommandText = "INSERT INTO ShiftCookAssignments(ShiftId,CookUserId,StartedAt,IsPrimary) VALUES($s,$c,$at,1)";
            assign.Parameters.AddWithValue("$s", shiftId); assign.Parameters.AddWithValue("$c", primaryCookId); assign.Parameters.AddWithValue("$at", Stamp(now)); assign.ExecuteNonQuery();
        }
        tx.Commit();
        FiscalOperationCoordinator.EnsureProviderShiftOpen(shiftId);
    }

    public static long GetFinancialShiftId(SqliteConnection c, SqliteTransaction? tx)
    {
        using var q = c.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT Id,OpenedAt,ExpiresAt FROM Shifts WHERE Status='Open' LIMIT 1";
        using var r = q.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("Нет открытой кассовой смены. Откройте смену перед финансовой операцией.");
        var id = r.GetInt64(0);
        var opened = DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture);
        var expires = r.IsDBNull(2) ? opened.AddHours(20) : DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture);
        r.Close();
        var now = DateTimeOffset.Now;
        if (now >= expires)
            throw new InvalidOperationException("Смена просрочена более чем на 20 часов. Новые платежи и возвраты запрещены. Закройте смену.");
        return id;
    }

    public static ShiftExpiryWarning? TryMarkShiftExpiryWarning(DateTimeOffset now)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction(deferred: false);
        long shiftId = 0;
        DateTimeOffset expiresAt;
        bool hasOpenShift;
        bool alreadyWarned;
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT Id,OpenedAt,ExpiresAt,WarningDisplayedAt FROM Shifts WHERE Status='Open' LIMIT 1";
            using var r = q.ExecuteReader();
            hasOpenShift = r.Read();
            alreadyWarned = !hasOpenShift || !r.IsDBNull(3);
            if (hasOpenShift)
            {
                shiftId = r.GetInt64(0);
                var openedAt = DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture);
                expiresAt = r.IsDBNull(2) ? openedAt.AddHours(20) : DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture);
            }
            else expiresAt = default;
        }

        if (!hasOpenShift || alreadyWarned)
        {
            tx.Commit();
            return null;
        }

        if (now < expiresAt.AddHours(-2))
        {
            tx.Commit();
            return null;
        }

        using (var mark = c.CreateCommand())
        {
            mark.Transaction = tx;
            mark.CommandText = "UPDATE Shifts SET WarningDisplayedAt=$now WHERE Id=$id AND Status='Open' AND WarningDisplayedAt IS NULL";
            mark.Parameters.AddWithValue("$now", Stamp(now));
            mark.Parameters.AddWithValue("$id", shiftId);
            if (mark.ExecuteNonQuery() != 1)
            {
                tx.Commit();
                return null;
            }
        }

        tx.Commit();
        return new ShiftExpiryWarning(shiftId, expiresAt, now >= expiresAt);
    }

    public static void AddAdditionalCook(AppUser actor, long cookId)
    {
        RequireAdmin(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open(); using var tx = c.BeginTransaction();
        long shiftId;
        using (var q = c.CreateCommand()) { q.Transaction = tx; q.CommandText = "SELECT Id FROM Shifts WHERE Status='Open'"; var v=q.ExecuteScalar(); if(v is null) throw new InvalidOperationException("Нет открытой смены."); shiftId=Convert.ToInt64(v); }
        using (var check = c.CreateCommand())
        {
            check.Transaction=tx; check.CommandText="SELECT COUNT(*) FROM Users WHERE Id=$id AND Role='Cook' AND IsActive=1"; check.Parameters.AddWithValue("$id",cookId);
            if(Convert.ToInt64(check.ExecuteScalar())!=1) throw new InvalidOperationException("Повар не найден или отключён.");
        }
        using (var active = c.CreateCommand())
        {
            active.Transaction=tx; active.CommandText="SELECT COUNT(*) FROM ShiftCookAssignments WHERE ShiftId=$s AND CookUserId=$c AND EndedAt IS NULL";
            active.Parameters.AddWithValue("$s",shiftId); active.Parameters.AddWithValue("$c",cookId);
            if(Convert.ToInt64(active.ExecuteScalar())>0) throw new InvalidOperationException("Этот повар уже участвует в смене.");
        }
        using (var q=c.CreateCommand())
        {
            q.Transaction=tx; q.CommandText="INSERT INTO ShiftCookAssignments(ShiftId,CookUserId,StartedAt,IsPrimary) VALUES($s,$c,$at,0)";
            q.Parameters.AddWithValue("$s",shiftId); q.Parameters.AddWithValue("$c",cookId); q.Parameters.AddWithValue("$at",Stamp(DateTimeOffset.Now)); q.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static void EndAdditionalCook(AppUser actor, long cookId)
    {
        RequireAdmin(actor);
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var q=c.CreateCommand();
        q.CommandText=@"UPDATE ShiftCookAssignments SET EndedAt=$at WHERE Id=(SELECT a.Id FROM ShiftCookAssignments a JOIN Shifts s ON s.Id=a.ShiftId WHERE s.Status='Open' AND a.CookUserId=$c AND a.IsPrimary=0 AND a.EndedAt IS NULL ORDER BY a.StartedAt DESC LIMIT 1)";
        q.Parameters.AddWithValue("$at",Stamp(DateTimeOffset.Now)); q.Parameters.AddWithValue("$c",cookId);
        if(q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Активное участие дополнительного повара не найдено.");
    }

    public static IReadOnlyList<ShiftCookRow> GetActiveShiftCooks(AppUser actor)
    {
        RequireAdmin(actor);
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var q=c.CreateCommand();
        q.CommandText=@"SELECT a.CookUserId,u.DisplayName,a.StartedAt,a.EndedAt,a.IsPrimary FROM ShiftCookAssignments a JOIN Shifts s ON s.Id=a.ShiftId JOIN Users u ON u.Id=a.CookUserId WHERE s.Status='Open' ORDER BY a.IsPrimary DESC,a.StartedAt";
        using var r=q.ExecuteReader(); var list=new List<ShiftCookRow>();
        while(r.Read()) list.Add(new ShiftCookRow(r.GetInt64(0),r.GetString(1),DateTimeOffset.Parse(r.GetString(2),CultureInfo.InvariantCulture),r.IsDBNull(3)?null:DateTimeOffset.Parse(r.GetString(3),CultureInfo.InvariantCulture),r.GetInt64(4)==1));
        return list;
    }

    public static ShiftSummary? GetLatestShift(AppUser actor)
    {
        RequireAdmin(actor);
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var q=c.CreateCommand();
        q.CommandText=@"SELECT s.Id,s.OpenedAt,s.ClosedAt,u.DisplayName,s.GrossPaidRevenue,s.RefundsAmount,s.NetRevenue,s.FixedPayroll,s.PercentagePayroll,s.TotalPayroll,s.Status FROM Shifts s JOIN Users u ON u.Id=s.PrimaryCookUserId ORDER BY s.Id DESC LIMIT 1";
        using var r=q.ExecuteReader(); if(!r.Read()) return null;
        return new ShiftSummary(r.GetInt64(0),DateTimeOffset.Parse(r.GetString(1),CultureInfo.InvariantCulture),r.IsDBNull(2)?null:DateTimeOffset.Parse(r.GetString(2),CultureInfo.InvariantCulture),r.GetString(3),Money(r.GetString(4)),Money(r.GetString(5)),Money(r.GetString(6)),Money(r.GetString(7)),Money(r.GetString(8)),Money(r.GetString(9)),r.GetString(10));
    }

    public static ShiftSummary CloseShift(AppUser actor, decimal countedCash, ShiftCloseSummary preview)
    {
        RequireAdmin(actor);
        ArgumentNullException.ThrowIfNull(preview);
        if (countedCash < 0m) throw new ArgumentOutOfRangeException(nameof(countedCash), "Фактическая наличность не может быть отрицательной.");
        countedCash = decimal.Round(countedCash, 2, MidpointRounding.AwayFromZero);

        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var tx=c.BeginTransaction(deferred: false);
        var shiftId = preview.ShiftId;
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT COUNT(*) FROM Shifts WHERE Status='Open'";
            var openCount = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (openCount != 1)
                throw new InvalidOperationException("Нельзя закрыть смену: должна быть ровно одна открытая общая смена.");
        }
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT Status FROM Shifts WHERE Id=$id";
            q.Parameters.AddWithValue("$id", shiftId);
            var status = q.ExecuteScalar() as string;
            if (status != "Open")
                throw new InvalidOperationException("Смена из расчётной сводки уже закрыта или больше не является текущей. Обновите сводку.");
        }
        using (var pendingFiscal = c.CreateCommand())
        {
            pendingFiscal.Transaction = tx;
            pendingFiscal.CommandText = @"SELECT COUNT(*) FROM FiscalOperations
 WHERE ShiftId=$shift AND Status IN ('Created','Sending','AwaitingResult','Unknown','ManualReview')";
            pendingFiscal.Parameters.AddWithValue("$shift", shiftId);
            if (Convert.ToInt64(pendingFiscal.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException("Нельзя закрыть смену: есть фискальные операции без подтверждённого результата. Сначала завершите или сверьте их.");
        }
        var currentPreview = ReadShiftCloseSummary(c, tx, shiftId);
        if (!SameCloseSnapshot(preview, currentPreview))
            throw new InvalidOperationException("Финансовые операции изменились после пересчёта. Обновите сводку и пересчитайте наличность.");

        var start=currentPreview.OpenedAt; var end=DateTimeOffset.Now;
        decimal gross=SumForShift(c,tx,"Payments",shiftId,"Amount","IsVoided=0");
        decimal refunds=SumForShift(c,tx,"Refunds",shiftId,"Amount",null);
        decimal net=Math.Max(0m,gross-refunds);
        using var cooksCmd=c.CreateCommand(); cooksCmd.Transaction=tx;
        cooksCmd.CommandText="SELECT Id,CookUserId,StartedAt,EndedAt FROM ShiftCookAssignments WHERE ShiftId=$s"; cooksCmd.Parameters.AddWithValue("$s",shiftId);
        var cooks=new List<(long Assignment,long User,DateTimeOffset Start,DateTimeOffset End)>();
        using(var cr=cooksCmd.ExecuteReader()) while(cr.Read())
        {
            var cs=DateTimeOffset.Parse(cr.GetString(2),CultureInfo.InvariantCulture); var ce=cr.IsDBNull(3)?end:DateTimeOffset.Parse(cr.GetString(3),CultureInfo.InvariantCulture);
            if(ce>end) ce=end; if(cs<end && ce>start) cooks.Add((cr.GetInt64(0),cr.GetInt64(1),cs<start?start:cs,ce));
        }
        if(cooks.Count==0) throw new InvalidOperationException("В смене нет назначенных поваров.");
        FiscalOperationCoordinator.CloseProviderShift(shiftId);
        var durations=cooks.Select(x=>Math.Max(0d,(x.End-x.Start).TotalSeconds)).ToArray(); var totalSeconds=durations.Sum();
        decimal percentPool=Math.Round(net*0.07m,2,MidpointRounding.AwayFromZero); decimal allocated=0m;
        var shares=new List<(long Assignment,decimal Amount)>();
        for(int i=0;i<cooks.Count;i++)
        {
            decimal share=i==cooks.Count-1?percentPool-allocated:(totalSeconds<=0?0m:Math.Round(percentPool*(decimal)(durations[i]/totalSeconds),2,MidpointRounding.AwayFromZero));
            allocated+=share; shares.Add((cooks[i].Assignment,share));
        }
        decimal fixedPay=1000m*cooks.Select(x=>x.User).Distinct().Count();
        foreach(var share in shares)
        {
            using var upd=c.CreateCommand(); upd.Transaction=tx;
            upd.CommandText="UPDATE ShiftCookAssignments SET EndedAt=COALESCE(EndedAt,$at) WHERE Id=$id";
            upd.Parameters.AddWithValue("$at",Stamp(end)); upd.Parameters.AddWithValue("$id",share.Assignment); upd.ExecuteNonQuery();
        }
        var fixedPerCook = 1000m;
        var payrollByCook = new Dictionary<long,(long Seconds,decimal Percent)>();
        for (int i=0;i<cooks.Count;i++)
        {
            long userId=cooks[i].User;
            var current=payrollByCook.TryGetValue(userId,out var prior)?prior:(0L,0m);
            payrollByCook[userId]=(current.Item1+(long)durations[i],current.Item2+shares[i].Amount);
        }
        foreach(var item in payrollByCook)
        {
            using var pay=c.CreateCommand(); pay.Transaction=tx;
            pay.CommandText="INSERT INTO ShiftCookPayroll(ShiftId,CookUserId,WorkedSeconds,FixedAmount,PercentageAmount,TotalAmount) VALUES($s,$u,$sec,$fixed,$percent,$total)";
            decimal fixedAmount=fixedPerCook;
            pay.Parameters.AddWithValue("$s",shiftId); pay.Parameters.AddWithValue("$u",item.Key); pay.Parameters.AddWithValue("$sec",item.Value.Seconds);
            pay.Parameters.AddWithValue("$fixed",fixedAmount.ToString(CultureInfo.InvariantCulture));
            pay.Parameters.AddWithValue("$percent",item.Value.Percent.ToString(CultureInfo.InvariantCulture));
            pay.Parameters.AddWithValue("$total",(fixedAmount+item.Value.Percent).ToString(CultureInfo.InvariantCulture)); pay.ExecuteNonQuery();
        }
        using(var update=c.CreateCommand())
        {
            update.Transaction=tx;
            update.CommandText=@"UPDATE Shifts SET ClosedAt=$end,ClosedByUserId=$by,Status='Closed',GrossPaidRevenue=$gross,RefundsAmount=$refunds,NetRevenue=$net,FixedPayroll=$fixed,PercentagePayroll=$percent,TotalPayroll=$total,
ExpectedCashAmount=$expected,CountedCashAmount=$counted,CashVarianceAmount=$variance WHERE Id=$id AND Status='Open'";
            update.Parameters.AddWithValue("$end",Stamp(end)); update.Parameters.AddWithValue("$by",actor.Id); update.Parameters.AddWithValue("$gross",gross.ToString(CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$refunds",refunds.ToString(CultureInfo.InvariantCulture)); update.Parameters.AddWithValue("$net",net.ToString(CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$fixed",fixedPay.ToString(CultureInfo.InvariantCulture)); update.Parameters.AddWithValue("$percent",percentPool.ToString(CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$total",(fixedPay+percentPool).ToString(CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$expected",currentPreview.ExpectedCash.ToString("0.00", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$counted",countedCash.ToString("0.00", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$variance",(countedCash-currentPreview.ExpectedCash).ToString("0.00", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$id",shiftId);
            if(update.ExecuteNonQuery()!=1) throw new InvalidOperationException("Смена уже закрыта другим окном.");
        }
        string primaryCookName;
        using (var cookName = c.CreateCommand())
        {
            cookName.Transaction = tx;
            cookName.CommandText = "SELECT u.DisplayName FROM Shifts s JOIN Users u ON u.Id=s.PrimaryCookUserId WHERE s.Id=$id";
            cookName.Parameters.AddWithValue("$id", shiftId);
            primaryCookName = Convert.ToString(cookName.ExecuteScalar(), CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException("Не удалось определить основного повара закрытой смены.");
        }
        tx.Commit();
        return new ShiftSummary(shiftId, start, end, primaryCookName, gross, refunds, net,
            fixedPay, percentPool, fixedPay + percentPool, "Closed");
    }

    public static ShiftCloseSummary GetShiftCloseSummary(AppUser actor, long shiftId)
    {
        RequireAdmin(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction(deferred: true);
        var summary = ReadShiftCloseSummary(c, tx, shiftId);
        tx.Commit();
        return summary;
    }

    private static ShiftCloseSummary ReadShiftCloseSummary(SqliteConnection c, SqliteTransaction tx, long shiftId)
    {
        decimal openingCash = 0m, cashReceived = 0m, change = 0m, cardPayments = 0m,
            transferPayments = 0m, cashRefunds = 0m, cardRefunds = 0m, transferRefunds = 0m;
        DateTimeOffset opened; DateTimeOffset? closed = null;
        decimal? storedExpectedCash = null, countedCash = null, cashVariance = null;
        using (var shift = c.CreateCommand())
        {
            shift.Transaction = tx;
            shift.CommandText = "SELECT OpenedAt,ClosedAt,COALESCE(OpeningCashAmount,'0'),ExpectedCashAmount,CountedCashAmount,CashVarianceAmount FROM Shifts WHERE Id=$id";
            shift.Parameters.AddWithValue("$id", shiftId);
            using var r = shift.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Смена не найдена.");
            opened = DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture);
            closed = r.IsDBNull(1) ? null : DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture);
            openingCash = Money(r.GetString(2));
            storedExpectedCash = r.IsDBNull(3) ? null : Money(r.GetString(3));
            countedCash = r.IsDBNull(4) ? null : Money(r.GetString(4));
            cashVariance = r.IsDBNull(5) ? null : Money(r.GetString(5));
        }

        using (var p = c.CreateCommand())
        {
            p.Transaction = tx;
            p.CommandText = @"SELECT COUNT(*),
COALESCE(SUM(CASE WHEN Method='Cash' THEN CAST(COALESCE(CashReceivedAmount,'0') AS NUMERIC) ELSE 0 END),0),
COALESCE(SUM(CASE WHEN Method='Cash' THEN CAST(COALESCE(ChangeAmount,'0') AS NUMERIC) ELSE 0 END),0),
COALESCE(SUM(CASE WHEN Method='Card' THEN CAST(Amount AS NUMERIC) ELSE 0 END),0),
COALESCE(SUM(CASE WHEN Method='Transfer' THEN CAST(Amount AS NUMERIC) ELSE 0 END),0)
FROM Payments WHERE ShiftId=$shift AND IsVoided=0";
            p.Parameters.AddWithValue("$shift", shiftId);
            using var r = p.ExecuteReader(); r.Read();
            var count = r.GetInt32(0);
            cashReceived = Dec(r.GetValue(1)); change = Dec(r.GetValue(2)); cardPayments = Dec(r.GetValue(3)); transferPayments = Dec(r.GetValue(4));
        }
        using (var rr = c.CreateCommand())
        {
            rr.Transaction = tx;
            rr.CommandText = @"SELECT COUNT(*),
COALESCE(SUM(CASE WHEN rs.Method='Cash' THEN CAST(rs.Amount AS NUMERIC)
 ELSE CASE WHEN rs.Id IS NULL AND r.Method='Cash' THEN CAST(r.Amount AS NUMERIC) ELSE 0 END END),0),
COALESCE(SUM(CASE WHEN rs.Method='Card' THEN CAST(rs.Amount AS NUMERIC)
 ELSE CASE WHEN rs.Id IS NULL AND r.Method='Card' THEN CAST(r.Amount AS NUMERIC) ELSE 0 END END),0),
COALESCE(SUM(CASE WHEN rs.Method='Transfer' THEN CAST(rs.Amount AS NUMERIC)
 ELSE CASE WHEN rs.Id IS NULL AND r.Method='Transfer' THEN CAST(r.Amount AS NUMERIC) ELSE 0 END END),0)
FROM Refunds r LEFT JOIN RefundSplits rs ON rs.RefundId=r.Id WHERE r.ShiftId=$shift";
            rr.Parameters.AddWithValue("$shift", shiftId);
            using var r = rr.ExecuteReader(); r.Read();
            cashRefunds = Dec(r.GetValue(1)); cardRefunds = Dec(r.GetValue(2)); transferRefunds = Dec(r.GetValue(3));
        }

        var operations = new List<ShiftOperationRow>();
        using (var op = c.CreateCommand())
        {
            op.Transaction = tx;
            op.CommandText = @"SELECT p.Id,'Payment',p.OrderId,p.Method,p.Amount,p.CashReceivedAmount,p.ChangeAmount,p.CreatedAt,p.CreatedByUserId,
COALESCE(u.DisplayName,''),COALESCE(f.Status,'NotCreated')
FROM Payments p LEFT JOIN Users u ON u.Id=p.CreatedByUserId
LEFT JOIN FiscalOperationPayments fp ON fp.PaymentId=p.Id LEFT JOIN FiscalOperations f ON f.Id=fp.FiscalOperationId
WHERE p.ShiftId=$shift AND p.IsVoided=0
UNION ALL
SELECT r.Id,'Refund',r.OrderId,r.Method,r.Amount,'0','0',r.CreatedAt,r.CreatedByUserId,
COALESCE(u.DisplayName,''),COALESCE(f.Status,'NotCreated')
FROM Refunds r LEFT JOIN Users u ON u.Id=r.CreatedByUserId
LEFT JOIN FiscalOperations f ON f.RefundId=r.Id
WHERE r.ShiftId=$shift
 ORDER BY 8 DESC,1 DESC";
            op.Parameters.AddWithValue("$shift", shiftId);
            using var r = op.ExecuteReader();
            while (r.Read())
            {
                operations.Add(new ShiftOperationRow(r.GetInt64(0), r.GetString(1),
                    r.GetInt64(2), Money(r.GetString(4)), r.GetString(3),
                    r.IsDBNull(5) ? 0m : Money(r.GetString(5)), r.IsDBNull(6) ? 0m : Money(r.GetString(6)),
                    DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture), r.IsDBNull(8) ? null : r.GetInt64(8),
                    r.GetString(9), r.GetString(10)));
            }
        }

        using var countPayment = c.CreateCommand(); countPayment.Transaction = tx; countPayment.CommandText = "SELECT COUNT(*) FROM Payments WHERE ShiftId=$shift AND IsVoided=0"; countPayment.Parameters.AddWithValue("$shift", shiftId);
        var paymentCount = Convert.ToInt32(countPayment.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var countRefund = c.CreateCommand(); countRefund.Transaction = tx; countRefund.CommandText = "SELECT COUNT(*) FROM Refunds WHERE ShiftId=$shift"; countRefund.Parameters.AddWithValue("$shift", shiftId);
        var refundCount = Convert.ToInt32(countRefund.ExecuteScalar(), CultureInfo.InvariantCulture);
        var calculatedExpectedCash = decimal.Round(openingCash + cashReceived - change - cashRefunds, 2, MidpointRounding.AwayFromZero);
        var expectedCash = storedExpectedCash ?? calculatedExpectedCash;
        return new ShiftCloseSummary(shiftId, opened, closed, openingCash, cashReceived, change, cashRefunds,
            expectedCash, countedCash, cashVariance, cardPayments, transferPayments, cardRefunds, transferRefunds,
            paymentCount, refundCount, operations);
    }

    private static bool SameCloseSnapshot(ShiftCloseSummary left, ShiftCloseSummary right) =>
        left.ShiftId == right.ShiftId && left.OpenedAt == right.OpenedAt && left.ClosedAt == right.ClosedAt &&
        left.OpeningCash == right.OpeningCash && left.CashReceived == right.CashReceived && left.Change == right.Change &&
        left.CashRefunds == right.CashRefunds && left.ExpectedCash == right.ExpectedCash &&
        left.CardPayments == right.CardPayments && left.TransferPayments == right.TransferPayments &&
        left.CardRefunds == right.CardRefunds && left.TransferRefunds == right.TransferRefunds &&
        left.PaymentCount == right.PaymentCount && left.RefundCount == right.RefundCount &&
        left.Operations.SequenceEqual(right.Operations);

    private static decimal Dec(object value) => decimal.Round(Convert.ToDecimal(value, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);

    public static IReadOnlyList<string> GetCookPayrollLines(AppUser actor, long shiftId)
    {
        RequireAdmin(actor);
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var q=c.CreateCommand();
        q.CommandText=@"SELECT u.DisplayName,p.WorkedSeconds,p.FixedAmount,p.PercentageAmount,p.TotalAmount
FROM ShiftCookPayroll p JOIN Users u ON u.Id=p.CookUserId WHERE p.ShiftId=$s ORDER BY u.DisplayName";
        q.Parameters.AddWithValue("$s",shiftId); using var r=q.ExecuteReader(); var lines=new List<string>();
        while(r.Read()) lines.Add($"{r.GetString(0)} — {TimeSpan.FromSeconds(r.GetInt64(1)).ToString(@"hh\:mm")}, фикс. {Money(r.GetString(2)):N2} ₽, 7% {Money(r.GetString(3)):N2} ₽, всего {Money(r.GetString(4)):N2} ₽");
        return lines;
    }

    private static decimal SumForShift(SqliteConnection c, SqliteTransaction tx, string table, long shiftId,
        string amount, string? where)
    {
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText=$"SELECT COALESCE(SUM(CAST({amount} AS NUMERIC)),0) FROM {table} WHERE ShiftId=$shift"+
            (where is null ? "" : $" AND {where}");
        q.Parameters.AddWithValue("$shift",shiftId);
        return Convert.ToDecimal(q.ExecuteScalar(),CultureInfo.InvariantCulture);
    }

    private static decimal SumByTime(SqliteConnection c,SqliteTransaction tx,string table,string amount,string dateColumn,DateTimeOffset start,DateTimeOffset end,string? where)
    {
        using var q=c.CreateCommand(); q.Transaction=tx;
        q.CommandText=$"SELECT COALESCE(SUM(CAST({amount} AS NUMERIC)),0) FROM {table} WHERE {dateColumn}>=$start AND {dateColumn}<=$end"+(where is null?"":$" AND {where}");
        q.Parameters.AddWithValue("$start",Stamp(start)); q.Parameters.AddWithValue("$end",Stamp(end)); return Convert.ToDecimal(q.ExecuteScalar(),CultureInfo.InvariantCulture);
    }

    private static void RequireAdmin(AppUser actor) => RoleAccess.Require(actor, "Administrator");
}
