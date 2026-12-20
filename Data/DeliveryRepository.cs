using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record DeliveryVillage(long Id, string Name, decimal Tariff, bool IsActive);
public sealed record GuestDeliveryAddress(long Id, string Address, string Area, long? VillageId, string? VillageName, bool IsDefault)
{
    public string DisplayAddress => Address;
}
public sealed record DraftDelivery(string? Area, long? VillageId, string? VillageName, string? Address, decimal Fee)
{
    public bool IsComplete => (Area is "Town" or "Village") && !string.IsNullOrWhiteSpace(Address)
        && (Area != "Village" || VillageId.HasValue);
    public string AreaDisplay => Area == "Village" ? $"Деревня: {VillageName}" : "По Багану";
}

/// <summary>Тарифы и адреса доставки. Все денежные значения хранятся в SQLite как decimal-текст.</summary>
public static class DeliveryRepository
{
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static decimal ReadMoney(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    public static decimal TownTariff()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT TownTariff FROM DeliverySettings WHERE Id=1";
        var value = q.ExecuteScalar();
        return value is null or DBNull ? 0m : ReadMoney(Convert.ToString(value, CultureInfo.InvariantCulture)!);
    }

    public static void SetTownTariff(AppUser actor, decimal tariff)
    {
        RequireAdministrator(actor);
        ValidateTariff(tariff);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE DeliverySettings SET TownTariff=$fee WHERE Id=1";
        q.Parameters.AddWithValue("$fee", Money(tariff)); q.ExecuteNonQuery();
    }

    public static List<DeliveryVillage> Villages(bool includeInactive = false)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = $"SELECT Id,Name,Tariff,IsActive FROM DeliveryVillages {(includeInactive ? "" : "WHERE IsActive=1")} ORDER BY Name";
        using var r = q.ExecuteReader(); var rows = new List<DeliveryVillage>();
        while (r.Read()) rows.Add(new DeliveryVillage(r.GetInt64(0), r.GetString(1), ReadMoney(r.GetString(2)), r.GetInt64(3) == 1));
        return rows;
    }

    public static void SaveVillage(AppUser actor, long? id, string name, decimal tariff)
    {
        RequireAdministrator(actor); ValidateTariff(tariff);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Укажите название деревни.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        if (id.HasValue)
        {
            q.CommandText = "UPDATE DeliveryVillages SET Name=$name,Tariff=$fee,IsActive=1 WHERE Id=$id";
            q.Parameters.AddWithValue("$id", id.Value);
        }
        else q.CommandText = "INSERT INTO DeliveryVillages(Name,Tariff) VALUES($name,$fee)";
        q.Parameters.AddWithValue("$name", name.Trim()); q.Parameters.AddWithValue("$fee", Money(tariff)); q.ExecuteNonQuery();
    }

    public static void DeactivateVillage(AppUser actor, long id)
    {
        RequireAdministrator(actor);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "UPDATE DeliveryVillages SET IsActive=0 WHERE Id=$id";
        q.Parameters.AddWithValue("$id", id); q.ExecuteNonQuery();
    }

    public static List<GuestDeliveryAddress> GuestAddresses(long guestId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT a.Id,a.Address,COALESCE(a.DeliveryArea,'Town'),a.VillageId,v.Name,a.IsDefault
            FROM GuestAddresses a LEFT JOIN DeliveryVillages v ON v.Id=a.VillageId
            WHERE a.GuestId=$guest ORDER BY a.IsDefault DESC,a.Id DESC";
        q.Parameters.AddWithValue("$guest", guestId); using var r = q.ExecuteReader();
        var rows = new List<GuestDeliveryAddress>();
        while (r.Read()) rows.Add(new GuestDeliveryAddress(r.GetInt64(0), r.GetString(1), r.GetString(2),
            r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5) == 1));
        return rows;
    }

    public static DraftDelivery? GetDraftDelivery(long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT d.DeliveryArea,d.DeliveryVillageId,v.Name,d.DeliveryAddress,d.DeliveryFee
            FROM DraftOrders d LEFT JOIN DeliveryVillages v ON v.Id=d.DeliveryVillageId
            WHERE d.Id=$id AND d.Status='Active'";
        q.Parameters.AddWithValue("$id", draftId); using var r = q.ExecuteReader();
        if (!r.Read()) return null;
        return new DraftDelivery(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetInt64(1),
            r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), ReadMoney(r.GetString(4)));
    }

    public static decimal Quote(string area, long? villageId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        return Quote(c, null, area, villageId);
    }

    internal static decimal Quote(SqliteConnection connection, SqliteTransaction? transaction, string area, long? villageId)
    {
        if (area == "Town")
        {
            using var town = connection.CreateCommand();
            if (transaction is not null) town.Transaction = transaction;
            town.CommandText = "SELECT TownTariff FROM DeliverySettings WHERE Id=1";
            var townValue = town.ExecuteScalar();
            return townValue is null or DBNull ? 0m : ReadMoney(Convert.ToString(townValue, CultureInfo.InvariantCulture)!);
        }
        if (area != "Village" || !villageId.HasValue) throw new ArgumentException("Выберите деревню.");
        using var c = connection.CreateCommand();
        if (transaction is not null) c.Transaction = transaction;
        c.CommandText = "SELECT Tariff FROM DeliveryVillages WHERE Id=$id AND IsActive=1";
        c.Parameters.AddWithValue("$id", villageId.Value); var value = c.ExecuteScalar();
        if (value is null or DBNull) throw new InvalidOperationException("Деревня не найдена или больше не обслуживается.");
        return ReadMoney(Convert.ToString(value, CultureInfo.InvariantCulture)!);
    }

    public static void SaveDraftDelivery(AppUser actor, long draftId, long guestId, string area, long? villageId,
        string address, decimal fee, bool saveForGuest, long? existingAddressId = null)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier");
        if (area is not ("Town" or "Village")) throw new ArgumentException("Неизвестный тип доставки.");
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("Укажите улицу и дом.");
        ValidateTariff(fee);
        if (area == "Village" && !villageId.HasValue) throw new ArgumentException("Выберите деревню.");
        if (area == "Town" && villageId.HasValue) throw new ArgumentException("Для доставки по Багану деревня не выбирается.");
        _ = Quote(area, villageId); // Проверяем существование и активность выбранной зоны независимо от UI.

        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using (var update = c.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = @"UPDATE DraftOrders SET DeliveryArea=$area,DeliveryVillageId=$village,
                DeliveryAddress=$address,DeliveryFee=$fee,UpdatedAt=$now
                WHERE Id=$id AND GuestId=$guest AND Status='Active' AND PickupType='Delivery'";
            update.Parameters.AddWithValue("$area", area);
            update.Parameters.AddWithValue("$village", (object?)villageId ?? DBNull.Value);
            update.Parameters.AddWithValue("$address", address.Trim()); update.Parameters.AddWithValue("$fee", Money(fee));
            update.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToString("O"));
            update.Parameters.AddWithValue("$id", draftId); update.Parameters.AddWithValue("$guest", guestId);
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Черновик не найден, неактивен или не относится к выбранному гостю.");
        }
        if (saveForGuest)
        {
            if (existingAddressId.HasValue)
            {
                using var check = c.CreateCommand(); check.Transaction = tx;
                check.CommandText = "SELECT EXISTS(SELECT 1 FROM GuestAddresses WHERE Id=$id AND GuestId=$guest)";
                check.Parameters.AddWithValue("$id", existingAddressId.Value); check.Parameters.AddWithValue("$guest", guestId);
                if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
                {
                    using var scope = c.CreateCommand(); scope.Transaction = tx;
                    scope.CommandText = "SELECT DeliveryArea,VillageId FROM GuestAddresses WHERE Id=$id AND GuestId=$guest";
                    scope.Parameters.AddWithValue("$id", existingAddressId.Value); scope.Parameters.AddWithValue("$guest", guestId);
                    using var scopeReader = scope.ExecuteReader();
                    var sameScope = scopeReader.Read()
                        && string.Equals(scopeReader.IsDBNull(0) ? "Town" : scopeReader.GetString(0), area, StringComparison.Ordinal)
                        && (scopeReader.IsDBNull(1) ? (long?)null : scopeReader.GetInt64(1)) == villageId;
                    scopeReader.Close();
                    if (sameScope)
                    {
                        using var update = c.CreateCommand(); update.Transaction = tx;
                        update.CommandText = "UPDATE GuestAddresses SET Address=$address WHERE Id=$id AND GuestId=$guest";
                        update.Parameters.AddWithValue("$address", address.Trim()); update.Parameters.AddWithValue("$id", existingAddressId.Value);
                        update.Parameters.AddWithValue("$guest", guestId); update.ExecuteNonQuery();
                    }
                    else InsertAddress(c, tx, guestId, address, area, villageId);
                }
                else InsertAddress(c, tx, guestId, address, area, villageId);
            }
            else InsertAddress(c, tx, guestId, address, area, villageId);
        }
        tx.Commit();
    }

    private static void InsertAddress(SqliteConnection c, SqliteTransaction tx, long guestId, string address, string area, long? villageId)
    {
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "INSERT INTO GuestAddresses(GuestId,Address,IsDefault,DeliveryArea,VillageId) VALUES($guest,$address,0,$area,$village)";
        q.Parameters.AddWithValue("$guest", guestId); q.Parameters.AddWithValue("$address", address.Trim());
        q.Parameters.AddWithValue("$area", area); q.Parameters.AddWithValue("$village", (object?)villageId ?? DBNull.Value); q.ExecuteNonQuery();
    }

    private static void ValidateTariff(decimal tariff)
    {
        if (tariff < 0m || tariff > 1_000_000m || decimal.Round(tariff, 2) != tariff)
            throw new ArgumentOutOfRangeException(nameof(tariff), "Тариф должен быть от 0 до 1 000 000 рублей с точностью до копеек.");
    }

    private static void RequireAdministrator(AppUser actor) => RoleAccess.Require(actor, "Administrator");
}
