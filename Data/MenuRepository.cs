using Microsoft.Data.Sqlite;
namespace FeniksBagan.Data;

public sealed record MenuCategory(long Id, string Name, string Icon = "", string? PhotoPath = null)
{ public string DisplayName => string.IsNullOrWhiteSpace(Icon) ? Name : $"{Icon}  {Name}"; }
public sealed record MenuDish(long Id, long CategoryId, string Name, decimal Price, string Weight, string? PhotoPath = null);
public sealed record MenuModifier(long Id, string Name, decimal Price);
public sealed record BasketLine(long Id, string Name, decimal BasePrice, string Weight, int Quantity,
    decimal ModifiersTotal, string ModifierSummary, string? PhotoPath = null)
{
    public decimal LineTotal => decimal.Round((BasePrice + ModifiersTotal) * Quantity, 2, MidpointRounding.AwayFromZero);
}

public static class MenuRepository
{
    public static List<MenuCategory> Categories()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT Id,Name,Icon,PhotoPath FROM MenuCategories WHERE IsActive=1 ORDER BY SortOrder,Name";
        using var r = q.ExecuteReader(); var a = new List<MenuCategory>();
        while (r.Read()) a.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        return a;
    }

    public static void SwapCategoryOrder(long firstId, long secondId)
    {
        if (firstId == secondId) return;
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        int? firstOrder = null, secondOrder = null;
        using (var read = c.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT Id,SortOrder FROM MenuCategories WHERE Id IN ($first,$second)";
            read.Parameters.AddWithValue("$first", firstId);
            read.Parameters.AddWithValue("$second", secondId);
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetInt64(0) == firstId) firstOrder = reader.GetInt32(1);
                else if (reader.GetInt64(0) == secondId) secondOrder = reader.GetInt32(1);
            }
        }
        if (!firstOrder.HasValue || !secondOrder.HasValue)
            throw new InvalidOperationException("Не удалось изменить порядок категорий: категория не найдена.");
        using (var update = c.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = "UPDATE MenuCategories SET SortOrder=CASE Id WHEN $first THEN $secondOrder WHEN $second THEN $firstOrder END WHERE Id IN ($first,$second)";
            update.Parameters.AddWithValue("$first", firstId);
            update.Parameters.AddWithValue("$second", secondId);
            update.Parameters.AddWithValue("$firstOrder", firstOrder.Value);
            update.Parameters.AddWithValue("$secondOrder", secondOrder.Value);
            update.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static List<MenuDish> Dishes(long categoryId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,CategoryId,Name,Price,Weight,PhotoPath FROM MenuDishes WHERE CategoryId=$c AND IsActive=1 ORDER BY Name";
        q.Parameters.AddWithValue("$c", categoryId);
        using var r = q.ExecuteReader(); var a = new List<MenuDish>();
        while (r.Read()) a.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2),
            decimal.Parse(r.GetString(3), System.Globalization.CultureInfo.InvariantCulture), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
        return a;
    }

    public static List<MenuModifier> Modifiers(long dishId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT m.Id,m.Name,m.Price FROM Modifiers m
                          JOIN DishModifiers dm ON dm.ModifierId=m.Id WHERE dm.DishId=$d AND m.IsActive=1 ORDER BY m.Name";
        q.Parameters.AddWithValue("$d", dishId);
        using var r = q.ExecuteReader(); var a = new List<MenuModifier>();
        while (r.Read()) a.Add(new(r.GetInt64(0), r.GetString(1),
            decimal.Parse(r.GetString(2), System.Globalization.CultureInfo.InvariantCulture)));
        return a;
    }

    public static long AddCategory(AppUser user, string name)
    {
        RequireAdministrator(user);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "INSERT INTO MenuCategories(Name) VALUES($n); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$n", name.Trim()); return (long)q.ExecuteScalar()!;
    }

    public static long AddDish(AppUser user, long categoryId, string name, decimal price, string weight, string? photoPath = null)
    {
        RequireAdministrator(user);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"INSERT INTO MenuDishes(CategoryId,Name,Price,Weight,PhotoPath) VALUES($c,$n,$p,$w,$photo);
                          SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$c", categoryId); q.Parameters.AddWithValue("$n", name.Trim());
        q.Parameters.AddWithValue("$p", price.ToString(System.Globalization.CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$w", weight.Trim()); q.Parameters.AddWithValue("$photo", (object?)photoPath ?? DBNull.Value); return (long)q.ExecuteScalar()!;
    }

    public static void AddModifier(AppUser user, long dishId, string name, decimal price)
    {
        RequireAdministrator(user);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Название модификатора обязательно.");
        if (price < 0) throw new ArgumentOutOfRangeException(nameof(price), "Цена не может быть отрицательной.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "INSERT INTO Modifiers(Name,Price) VALUES($n,$p) ON CONFLICT(Name) DO NOTHING";
        q.Parameters.AddWithValue("$n", name.Trim());
        q.Parameters.AddWithValue("$p", price.ToString(System.Globalization.CultureInfo.InvariantCulture)); q.ExecuteNonQuery();
        q.Parameters.Clear(); q.CommandText = "INSERT OR IGNORE INTO DishModifiers(DishId,ModifierId) SELECT $d,Id FROM Modifiers WHERE Name=$n";
        q.Parameters.AddWithValue("$d", dishId); q.Parameters.AddWithValue("$n", name.Trim()); q.ExecuteNonQuery(); tx.Commit();
    }

    public static void AddBasketItem(long draftId, MenuDish dish, IReadOnlyList<MenuModifier> modifiers)
    {
        if (modifiers.Select(x => x.Id).Distinct().Count() != modifiers.Count)
            throw new ArgumentException("Один модификатор нельзя выбрать несколько раз.", nameof(modifiers));
        if (dish.Price < 0) throw new ArgumentOutOfRangeException(nameof(dish), "Цена блюда не может быть отрицательной.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using (var validation = c.CreateCommand())
        {
            validation.Transaction = tx;
            validation.CommandText = @"SELECT EXISTS(
                SELECT 1 FROM MenuDishes d JOIN MenuCategories c ON c.Id=d.CategoryId
                WHERE d.Id=$dish AND d.IsActive=1 AND c.IsActive=1)
                AND EXISTS(SELECT 1 FROM DraftOrders WHERE Id=$draft AND Status='Active')";
            validation.Parameters.AddWithValue("$dish", dish.Id);
            validation.Parameters.AddWithValue("$draft", draftId);
            if (Convert.ToInt64(validation.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Блюдо больше недоступно в меню.");
        }
        var allowedModifierIds = new HashSet<long>();
        using (var allowed = c.CreateCommand())
        {
            allowed.Transaction = tx;
            allowed.CommandText = "SELECT m.Id FROM Modifiers m JOIN DishModifiers dm ON dm.ModifierId=m.Id WHERE dm.DishId=$dish AND m.IsActive=1";
            allowed.Parameters.AddWithValue("$dish", dish.Id);
            using var reader = allowed.ExecuteReader();
            while (reader.Read()) allowedModifierIds.Add(reader.GetInt64(0));
        }
        if (modifiers.Any(m => !allowedModifierIds.Contains(m.Id)))
            throw new InvalidOperationException("Выбран модификатор, который не назначен этому блюду.");
        long? match = null;
        using (var find = c.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT Id FROM DraftItems WHERE DraftOrderId=$d AND DishId=$dish";
            find.Parameters.AddWithValue("$d", draftId); find.Parameters.AddWithValue("$dish", dish.Id);
            using var r = find.ExecuteReader();
            var candidates = new List<long>(); while (r.Read()) candidates.Add(r.GetInt64(0)); r.Close();
            foreach (var candidate in candidates)
            {
                using var mq = c.CreateCommand(); mq.Transaction = tx;
                mq.CommandText = "SELECT ModifierId FROM DraftItemModifiers WHERE DraftItemId=$i ORDER BY ModifierId";
                mq.Parameters.AddWithValue("$i", candidate);
                using var mr = mq.ExecuteReader();
                var ids = new List<long>(); while (mr.Read()) ids.Add(mr.GetInt64(0));
                if (ids.SequenceEqual(modifiers.Select(x => x.Id).OrderBy(x => x))) { match = candidate; break; }
            }
        }
        using var q = c.CreateCommand(); q.Transaction = tx;
        if (match.HasValue)
        {
            q.CommandText = "UPDATE DraftItems SET Quantity=Quantity+1 WHERE Id=$id";
            q.Parameters.AddWithValue("$id", match.Value); q.ExecuteNonQuery();
        }
        else
        {
            q.CommandText = @"INSERT INTO DraftItems(DraftOrderId,DishId,DishName,BasePrice,Weight,PhotoPath)
                              VALUES($d,$dish,$n,$p,$w,$photo); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$d", draftId); q.Parameters.AddWithValue("$dish", dish.Id);
            q.Parameters.AddWithValue("$n", dish.Name);
            q.Parameters.AddWithValue("$p", dish.Price.ToString(System.Globalization.CultureInfo.InvariantCulture));
            q.Parameters.AddWithValue("$w", dish.Weight); q.Parameters.AddWithValue("$photo", (object?)dish.PhotoPath ?? DBNull.Value); var itemId = (long)q.ExecuteScalar()!;
            foreach (var m in modifiers)
            {
                q.Parameters.Clear(); q.CommandText = @"INSERT INTO DraftItemModifiers(DraftItemId,ModifierId,ModifierName,Price)
                    VALUES($i,$m,$n,$p)";
                q.Parameters.AddWithValue("$i", itemId); q.Parameters.AddWithValue("$m", m.Id);
                q.Parameters.AddWithValue("$n", m.Name);
                q.Parameters.AddWithValue("$p", m.Price.ToString(System.Globalization.CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    public static List<BasketLine> Basket(long draftId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"SELECT i.Id,i.DishName,i.BasePrice,i.Weight,i.Quantity,
            COALESCE((SELECT group_concat(x.Price,'|') FROM DraftItemModifiers x WHERE x.DraftItemId=i.Id),''),
            COALESCE((SELECT group_concat(x.ModifierName || ' +' || x.Price,'; ') FROM DraftItemModifiers x WHERE x.DraftItemId=i.Id),''),
            i.PhotoPath
            FROM DraftItems i WHERE i.DraftOrderId=$d ORDER BY i.Id";
        q.Parameters.AddWithValue("$d", draftId);
        using var r = q.ExecuteReader(); var a = new List<BasketLine>();
        while (r.Read())
        {
            var modifierTotal = r.GetString(5).Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Sum(x => decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture));
            a.Add(new(r.GetInt64(0), r.GetString(1),
                decimal.Parse(r.GetString(2), System.Globalization.CultureInfo.InvariantCulture),
                r.GetString(3), r.GetInt32(4), modifierTotal, r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7)));
        }
        return a;
    }

    public static void ChangeQuantity(long lineId, int delta)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE DraftItems SET Quantity=Quantity+$d WHERE Id=$i AND Quantity+$d>0";
        q.Parameters.AddWithValue("$d", delta); q.Parameters.AddWithValue("$i", lineId); q.ExecuteNonQuery();
    }

    public static void RemoveLine(long lineId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "DELETE FROM DraftItems WHERE Id=$i";
        q.Parameters.AddWithValue("$i", lineId); q.ExecuteNonQuery();
    }


    public static List<MenuModifier> AllModifiers(bool includeInactive = false)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,Name,Price FROM Modifiers " +
            (includeInactive ? "" : "WHERE IsActive=1 ") + "ORDER BY Name";
        using var r = q.ExecuteReader(); var result = new List<MenuModifier>();
        while (r.Read()) result.Add(new(r.GetInt64(0), r.GetString(1),
            decimal.Parse(r.GetString(2), System.Globalization.CultureInfo.InvariantCulture)));
        return result;
    }

    public static void UpdateCategory(AppUser user, long id, string name, string icon, string? photoPath)
    {
        RequireAdministrator(user);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Название категории обязательно.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE MenuCategories SET Name=$n,Icon=$i,PhotoPath=$p WHERE Id=$id AND IsActive=1";
        q.Parameters.AddWithValue("$n", name.Trim()); q.Parameters.AddWithValue("$i", icon.Trim());
        q.Parameters.AddWithValue("$p", (object?)photoPath ?? DBNull.Value); q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Категория не найдена.");
    }

    public static void DeactivateCategory(AppUser user, long id, string password)
    {
        RequireAdministrator(user);
        if (!UserRepository.VerifyAdministratorPassword(user.Id, password))
            throw new UnauthorizedAccessException("Неверный пароль администратора.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using var check = c.CreateCommand(); check.Transaction = tx;
        check.CommandText = "SELECT COUNT(*) FROM MenuDishes WHERE CategoryId=$id AND IsActive=1";
        check.Parameters.AddWithValue("$id", id);
        if (Convert.ToInt64(check.ExecuteScalar()) != 0)
            throw new InvalidOperationException("Сначала перенесите или удалите активные блюда этой категории.");
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "UPDATE MenuCategories SET IsActive=0 WHERE Id=$id AND IsActive=1";
        q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Категория не найдена.");
        tx.Commit();
    }

    public static void UpdateDish(AppUser user, long id, long categoryId, string name,
        decimal price, string weight, string? photoPath)
    {
        RequireAdministrator(user);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Название блюда обязательно.");
        if (price < 0) throw new ArgumentOutOfRangeException(nameof(price), "Цена не может быть отрицательной.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = @"UPDATE MenuDishes SET CategoryId=$c,Name=$n,Price=$p,Weight=$w,PhotoPath=$photo
                          WHERE Id=$id AND IsActive=1 AND EXISTS(SELECT 1 FROM MenuCategories WHERE Id=$c AND IsActive=1)";
        q.Parameters.AddWithValue("$c", categoryId); q.Parameters.AddWithValue("$n", name.Trim());
        q.Parameters.AddWithValue("$p", price.ToString(System.Globalization.CultureInfo.InvariantCulture));
        q.Parameters.AddWithValue("$w", weight.Trim()); q.Parameters.AddWithValue("$photo", (object?)photoPath ?? DBNull.Value);
        q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Не удалось обновить блюдо или категория неактивна.");
    }

    public static void DeactivateDish(AppUser user, long id, string password)
    {
        RequireAdministrator(user);
        if (!UserRepository.VerifyAdministratorPassword(user.Id, password))
            throw new UnauthorizedAccessException("Неверный пароль администратора.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE MenuDishes SET IsActive=0 WHERE Id=$id AND IsActive=1";
        q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Блюдо не найдено.");
    }

    public static long SaveModifier(AppUser user, long? id, string name, decimal price)
    {
        RequireAdministrator(user);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Название модификатора обязательно.");
        if (price < 0) throw new ArgumentOutOfRangeException(nameof(price), "Цена не может быть отрицательной.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = id.HasValue
            ? "UPDATE Modifiers SET Name=$n,Price=$p WHERE Id=$id AND IsActive=1"
            : "INSERT INTO Modifiers(Name,Price) VALUES($n,$p); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$n", name.Trim());
        q.Parameters.AddWithValue("$p", price.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (id.HasValue)
        {
            q.Parameters.AddWithValue("$id", id.Value);
            if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Модификатор не найден.");
            return id.Value;
        }
        return (long)q.ExecuteScalar()!;
    }

    public static void SetDishModifiers(AppUser user, long dishId, IReadOnlyCollection<long> modifierIds)
    {
        RequireAdministrator(user);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var tx = c.BeginTransaction();
        using (var clear = c.CreateCommand())
        {
            clear.Transaction = tx; clear.CommandText = "DELETE FROM DishModifiers WHERE DishId=$d";
            clear.Parameters.AddWithValue("$d", dishId); clear.ExecuteNonQuery();
        }
        foreach (var modifierId in modifierIds.Distinct())
        {
            using var q = c.CreateCommand(); q.Transaction = tx;
            q.CommandText = @"INSERT INTO DishModifiers(DishId,ModifierId)
                SELECT $d,Id FROM Modifiers WHERE Id=$m AND IsActive=1";
            q.Parameters.AddWithValue("$d", dishId); q.Parameters.AddWithValue("$m", modifierId);
            if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Один из модификаторов недоступен.");
        }
        tx.Commit();
    }

    public static List<long> DishModifierIds(long dishId)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT ModifierId FROM DishModifiers WHERE DishId=$d ORDER BY ModifierId";
        q.Parameters.AddWithValue("$d", dishId);
        using var r = q.ExecuteReader(); var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    public static void DeactivateModifier(AppUser user, long id, string password)
    {
        RequireAdministrator(user);
        if (!UserRepository.VerifyAdministratorPassword(user.Id, password))
            throw new UnauthorizedAccessException("Неверный пароль администратора.");
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "UPDATE Modifiers SET IsActive=0 WHERE Id=$id AND IsActive=1";
        q.Parameters.AddWithValue("$id", id);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Модификатор не найден.");
    }

    private static void RequireAdministrator(AppUser user) => RoleAccess.Require(user, "Administrator");
}
