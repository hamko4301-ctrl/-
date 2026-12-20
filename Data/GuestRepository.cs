using Microsoft.Data.Sqlite;
using System.Globalization;
namespace FeniksBagan.Data;

public sealed record Guest(long Id, string FullName, string Phone, string BirthDate, string? Preferences);

public static class GuestRepository
{
    public static List<Guest> All()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,FullName,Phone,BirthDate,Preferences FROM Guests ORDER BY FullName";
        using var r = q.ExecuteReader();
        var result = new List<Guest>();
        while (r.Read())
            result.Add(new Guest(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4)));
        return result;
    }

    public static List<Guest> Search(string query)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT Id,FullName,Phone,BirthDate,Preferences FROM Guests
                          WHERE $q='' OR FullName LIKE $like OR Phone LIKE $like
                          ORDER BY FullName LIMIT 100";
        q.Parameters.AddWithValue("$q", query.Trim());
        q.Parameters.AddWithValue("$like", "%" + query.Trim() + "%");
        using var r = q.ExecuteReader();
        var result = new List<Guest>();
        while (r.Read())
            result.Add(new Guest(r.GetInt64(0), r.GetString(1), r.GetString(2),
                r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
        return result;
    }

    public static long Create(string fullName, string phone, DateTime birthDate, string? preferences)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"INSERT INTO Guests(FullName,Phone,BirthDate,Preferences)
                          VALUES($n,$p,$b,$pref); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$n", fullName.Trim());
        q.Parameters.AddWithValue("$p", phone.Trim());
        q.Parameters.AddWithValue("$b", birthDate.ToString("yyyy-MM-dd"));
        q.Parameters.AddWithValue("$pref", (object?)preferences ?? DBNull.Value);
        return (long)q.ExecuteScalar()!;
    }
}

public sealed record DraftOrder(long Id, long UserId, long? GuestId, string? PickupType,
    string? PickupDate, string? PickupTime, string Status);

public static class DraftRepository
{
    public static DraftOrder? GetActive(long userId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT Id,UserId,GuestId,PickupType,PickupDate,PickupTime,Status
                          FROM DraftOrders WHERE UserId=$u AND Status='Active' LIMIT 1";
        q.Parameters.AddWithValue("$u", userId);
        using var r = q.ExecuteReader();
        if (!r.Read()) return null;
        return ReadDraft(r);
    }

    public static DraftOrder? GetById(long userId, long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT Id,UserId,GuestId,PickupType,PickupDate,PickupTime,Status
                          FROM DraftOrders WHERE Id=$id AND UserId=$u AND Status='Active' LIMIT 1";
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        using var r = q.ExecuteReader();
        return r.Read() ? ReadDraft(r) : null;
    }

    public static long CreateNew(long userId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using (var check = c.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = "SELECT COUNT(*) FROM DraftOrders WHERE UserId=$u AND Status='Active'";
            check.Parameters.AddWithValue("$u", userId);
            if (Convert.ToInt64(check.ExecuteScalar()) != 0)
                throw new InvalidOperationException("У пользователя уже есть активный черновик.");
        }

        try
        {
            using var insert = c.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = @"INSERT INTO DraftOrders(UserId,PickupDate,CreatedAt,UpdatedAt)
                                   VALUES($u,$pickupDate,$d,$d); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$u", userId);
            var now = DateTimeOffset.Now;
            insert.Parameters.AddWithValue("$pickupDate", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$d", now.ToString("O", CultureInfo.InvariantCulture));
            var id = Convert.ToInt64(insert.ExecuteScalar());
            tx.Commit();
            return id;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("У пользователя уже есть активный черновик.", ex);
        }
    }

    public static long ReplaceActive(long userId, long oldDraftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();

        using (var check = c.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = @"SELECT EXISTS(
                SELECT 1 FROM DraftOrders d
                WHERE d.Id=$id AND d.UserId=$u AND d.Status='Active')";
            check.Parameters.AddWithValue("$id", oldDraftId);
            check.Parameters.AddWithValue("$u", userId);
            if (Convert.ToInt64(check.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Черновик не найден или принадлежит другому сотруднику.");
        }

        using (var finalized = c.CreateCommand())
        {
            finalized.Transaction = tx;
            finalized.CommandText = "SELECT EXISTS(SELECT 1 FROM FinalizedDrafts WHERE DraftId=$id AND UserId=$u)";
            finalized.Parameters.AddWithValue("$id", oldDraftId);
            finalized.Parameters.AddWithValue("$u", userId);
            if (Convert.ToInt64(finalized.ExecuteScalar()) != 0)
                throw new InvalidOperationException("Финализированный черновик нельзя удалить.");
        }

        using (var delete = c.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM DraftOrders WHERE Id=$id AND UserId=$u AND Status='Active'";
            delete.Parameters.AddWithValue("$id", oldDraftId);
            delete.Parameters.AddWithValue("$u", userId);
            if (delete.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Не удалось удалить старый черновик.");
        }

        using var insert = c.CreateCommand();
        insert.Transaction = tx;
        var now = DateTimeOffset.Now.ToString("O");
        insert.CommandText = @"INSERT INTO DraftOrders(UserId,PickupDate,CreatedAt,UpdatedAt)
                               VALUES($u,$pickupDate,$d,$d); SELECT last_insert_rowid();";
        insert.Parameters.AddWithValue("$u", userId);
        insert.Parameters.AddWithValue("$pickupDate", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue("$d", now);
        var newId = Convert.ToInt64(insert.ExecuteScalar());
        tx.Commit();
        return newId;
    }

    private static DraftOrder ReadDraft(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2),
        r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6));

    public static void Update(long userId, long draftId, long? guestId, string? pickupType, DateTime? pickupDate, string? pickupTime)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"UPDATE DraftOrders SET GuestId=$g,PickupType=$p,PickupDate=$date,PickupTime=$t,
                          DeliveryArea=CASE WHEN $p='Delivery' AND (GuestId=$g OR GuestId IS NULL) THEN DeliveryArea ELSE NULL END,
                          DeliveryVillageId=CASE WHEN $p='Delivery' AND (GuestId=$g OR GuestId IS NULL) THEN DeliveryVillageId ELSE NULL END,
                          DeliveryAddress=CASE WHEN $p='Delivery' AND (GuestId=$g OR GuestId IS NULL) THEN DeliveryAddress ELSE NULL END,
                          DeliveryFee=CASE WHEN $p='Delivery' AND (GuestId=$g OR GuestId IS NULL) THEN DeliveryFee ELSE '0' END,
                          UpdatedAt=$d WHERE Id=$id AND UserId=$u AND Status='Active'";
        q.Parameters.AddWithValue("$g", (object?)guestId ?? DBNull.Value);
        q.Parameters.AddWithValue("$p", (object?)pickupType ?? DBNull.Value);
        q.Parameters.AddWithValue("$date", pickupDate.HasValue ? pickupDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
        q.Parameters.AddWithValue("$t", (object?)pickupTime ?? DBNull.Value);
        q.Parameters.AddWithValue("$d", DateTimeOffset.Now.ToString("O"));
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        q.ExecuteNonQuery();
    }


    public static long? GetGuestId(long userId, long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT GuestId FROM DraftOrders WHERE Id=$id AND UserId=$u AND Status='Active'";
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        var value = q.ExecuteScalar();
        return value == null || value == DBNull.Value ? null : Convert.ToInt64(value);
    }

    public static void SaveDiscountSnapshot(long userId, long draftId, decimal subtotal, LoyaltyDiscount discount)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"UPDATE DraftOrders SET SubtotalAmount=$subtotal, DiscountAmount=$amount,
            DiscountPercent=$percent, DiscountDetails=$details, Rolling30Spend=$spend, UpdatedAt=$updated
            WHERE Id=$id AND UserId=$u AND Status='Active'";
        q.Parameters.AddWithValue("$subtotal", LoyaltyDiscount.Money(subtotal));
        q.Parameters.AddWithValue("$amount", LoyaltyDiscount.Money(discount.Amount));
        q.Parameters.AddWithValue("$percent", LoyaltyDiscount.Money(discount.TotalPercent));
        q.Parameters.AddWithValue("$details", discount.Details);
        q.Parameters.AddWithValue("$spend", LoyaltyDiscount.Money(discount.Rolling30Spend));
        q.Parameters.AddWithValue("$updated", DateTimeOffset.Now.ToString("O"));
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        q.ExecuteNonQuery();
    }

    public static string GetComment(long userId, long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Comment FROM DraftOrders WHERE Id=$id AND UserId=$u AND Status='Active'";
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        var value = q.ExecuteScalar();
        return value is null or DBNull ? string.Empty : Convert.ToString(value) ?? string.Empty;
    }

    public static void UpdateComment(long userId, long draftId, string? comment)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE DraftOrders SET Comment=$comment,UpdatedAt=$updated WHERE Id=$id AND UserId=$u AND Status='Active'";
        q.Parameters.AddWithValue("$comment", (object?)(comment?.Trim()) ?? DBNull.Value);
        q.Parameters.AddWithValue("$updated", DateTimeOffset.Now.ToString("O"));
        q.Parameters.AddWithValue("$id", draftId);
        q.Parameters.AddWithValue("$u", userId);
        q.ExecuteNonQuery();
    }

    public static void Delete(long userId, long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();

        using (var finalized = c.CreateCommand())
        {
            finalized.Transaction = tx;
            finalized.CommandText = "SELECT EXISTS(SELECT 1 FROM FinalizedDrafts WHERE DraftId=$id AND UserId=$u)";
            finalized.Parameters.AddWithValue("$id", draftId);
            finalized.Parameters.AddWithValue("$u", userId);
            if (Convert.ToInt64(finalized.ExecuteScalar()) != 0)
                throw new InvalidOperationException("Финализированный черновик нельзя удалить.");
        }

        using var delete = c.CreateCommand();
        delete.Transaction = tx;
        delete.CommandText = "DELETE FROM DraftOrders WHERE Id=$id AND UserId=$u AND Status='Active'";
        delete.Parameters.AddWithValue("$id", draftId);
        delete.Parameters.AddWithValue("$u", userId);
        if (delete.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Черновик не найден, уже финализирован или принадлежит другому сотруднику.");

        tx.Commit();
    }
}

public sealed record GuestAddress(long Id, string Address, bool IsDefault);
public sealed record GuestOrder(long Id, string OrderNumber, string CreatedAt, string PickupType, string PaymentStatus, string TotalAmount, string CookingStatus, string HandoverStatus, bool IsCancelled)
{
    public string StatusDisplay => IsCancelled ? "Отменён" : HandoverStatus == "Issued" ? "Выдан" :
        CookingStatus switch { "New" => "Новый", "Ready" => "Готов", "InProgress" or "Preparing" => "Готовится", _ => "Готовится" };
}
public sealed record GuestStats(int OrdersCount, decimal TotalSpent, decimal AverageCheck);

public static class GuestManagementRepository
{
    public static void Update(long id, string name, string phone, DateTime birthDate, string? preferences)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE Guests SET FullName=$n,Phone=$p,BirthDate=$b,Preferences=$x WHERE Id=$id";
        q.Parameters.AddWithValue("$n", name.Trim()); q.Parameters.AddWithValue("$p", phone.Trim());
        q.Parameters.AddWithValue("$b", birthDate.ToString("yyyy-MM-dd")); q.Parameters.AddWithValue("$x", (object?)preferences ?? DBNull.Value); q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }
    public static List<GuestAddress> Addresses(long id)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,Address,IsDefault FROM GuestAddresses WHERE GuestId=$id ORDER BY IsDefault DESC,Id DESC"; q.Parameters.AddWithValue("$id", id);
        using var r=q.ExecuteReader(); var a=new List<GuestAddress>(); while(r.Read()) a.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt32(2)!=0)); return a;
    }
    public static void AddAddress(long guestId,string address)
    {
        using var c=new SqliteConnection(Database.ConnectionString);c.Open();using var q=c.CreateCommand();q.CommandText="INSERT INTO GuestAddresses(GuestId,Address,IsDefault) VALUES($g,$a,CASE WHEN NOT EXISTS(SELECT 1 FROM GuestAddresses WHERE GuestId=$g) THEN 1 ELSE 0 END)";q.Parameters.AddWithValue("$g",guestId);q.Parameters.AddWithValue("$a",address.Trim());q.ExecuteNonQuery();
    }
    public static void DeleteAddress(long id){using var c=new SqliteConnection(Database.ConnectionString);c.Open();using var q=c.CreateCommand();q.CommandText="DELETE FROM GuestAddresses WHERE Id=$id";q.Parameters.AddWithValue("$id",id);q.ExecuteNonQuery();}
    public static List<GuestOrder> Orders(long guestId)
    {
        using var c=new SqliteConnection(Database.ConnectionString);c.Open();using var q=c.CreateCommand();q.CommandText="SELECT Id,OrderNumber,CreatedAt,PickupType,PaymentStatus,TotalAmount,CookingStatus,HandoverStatus,IsCancelled FROM Orders WHERE GuestId=$g ORDER BY datetime(CreatedAt) DESC";q.Parameters.AddWithValue("$g",guestId);using var r=q.ExecuteReader();var a=new List<GuestOrder>();while(r.Read())a.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.GetInt64(8)!=0));return a;
    }
    public static GuestStats Stats(long guestId)
    {
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();

        var orderIds = new List<long>();
        using (var orders = connection.CreateCommand())
        {
            orders.CommandText = "SELECT Id FROM Orders WHERE GuestId=$guest AND IsCancelled=0 ORDER BY Id";
            orders.Parameters.AddWithValue("$guest", guestId);
            using var reader = orders.ExecuteReader();
            while (reader.Read()) orderIds.Add(reader.GetInt64(0));
        }

        decimal totalSpent = 0m;
        var paidOrderCount = 0;
        foreach (var orderId in orderIds)
        {
            var paid = SumMoney(connection,
                "SELECT Amount FROM Payments WHERE OrderId=$order AND IsVoided=0", orderId);
            var refunded = SumMoney(connection,
                "SELECT Amount FROM Refunds WHERE OrderId=$order", orderId);
            var net = decimal.Round(Math.Max(0m, paid - refunded), 2, MidpointRounding.AwayFromZero);
            if (net <= 0m) continue;
            totalSpent += net;
            paidOrderCount++;
        }

        totalSpent = decimal.Round(totalSpent, 2, MidpointRounding.AwayFromZero);
        var average = paidOrderCount == 0 ? 0m
            : decimal.Round(totalSpent / paidOrderCount, 2, MidpointRounding.AwayFromZero);
        return new GuestStats(orderIds.Count, totalSpent, average);
    }

    private static decimal SumMoney(SqliteConnection connection, string sql, long orderId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$order", orderId);
        using var reader = command.ExecuteReader();
        decimal total = 0m;
        while (reader.Read())
            total += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        return decimal.Round(total, 2, MidpointRounding.AwayFromZero);
    }
    public static void Merge(long keepId,long duplicateId)
    {
        if(keepId==duplicateId) throw new InvalidOperationException("Выберите две разные карточки.");
        using var c=new SqliteConnection(Database.ConnectionString);c.Open();using var tx=c.BeginTransaction();
        using(var q=c.CreateCommand()){q.Transaction=tx;q.CommandText="UPDATE Orders SET GuestId=$k WHERE GuestId=$d; UPDATE DraftOrders SET GuestId=$k WHERE GuestId=$d; INSERT INTO GuestAddresses(GuestId,Address,IsDefault) SELECT $k,Address,0 FROM GuestAddresses WHERE GuestId=$d; DELETE FROM GuestAddresses WHERE GuestId=$d; DELETE FROM Guests WHERE Id=$d";q.Parameters.AddWithValue("$k",keepId);q.Parameters.AddWithValue("$d",duplicateId);q.ExecuteNonQuery();}tx.Commit();
    }
}
