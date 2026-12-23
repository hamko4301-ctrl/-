using System.Data;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record ExistingOrderUpdateResult(
    bool Succeeded,
    long OrderId,
    decimal Subtotal,
    decimal Discount,
    decimal DeliveryFee,
    decimal Total,
    string Message,
    IReadOnlyList<string> Errors)
{
    public static ExistingOrderUpdateResult Failure(long orderId, string message) =>
        new(false, orderId, 0m, 0m, 0m, 0m, message, new[] { message });
}

public static class ExistingOrderUpdateRepository
{
    private sealed record CanonicalItem(
        long ExistingId,
        long DishId,
        string Name,
        decimal Price,
        string Weight,
        string? PhotoPath,
        int Quantity,
        IReadOnlyList<OrderEditModifierSnapshot> Modifiers,
        decimal ModifiersTotal,
        decimal LineTotal);

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static decimal ReadMoney(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    public static ExistingOrderUpdateResult Update(OrderEditSession session, AppUser actor)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(actor);
        RoleAccess.Require(actor, "Administrator", "Cashier");

        try
        {
            session.EnsureOpen();
            if (session.OpenedByUserId != actor.Id)
                return ExistingOrderUpdateResult.Failure(session.OrderId, "Сессия редактирования принадлежит другому пользователю.");

            using var connection = new SqliteConnection(Database.ConnectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);

            var current = OrderEditEligibilityService.LoadSnapshot(connection, transaction, session.OrderId);
            if (!string.Equals(current.ExpectedVersion, session.ExpectedVersion, StringComparison.Ordinal))
                return ExistingOrderUpdateResult.Failure(session.OrderId, "Исходное состояние заказа изменилось. Сохранение отклонено, откройте редактирование заново.");

            var eligibility = OrderEditEligibilityService.Evaluate(current);
            if (!eligibility.IsAllowed)
                return ExistingOrderUpdateResult.Failure(session.OrderId, eligibility.Reason);

            var values = session.EditableValues;
            var guest = ReadGuest(connection, transaction, values.GuestId);
            var items = ValidateItems(connection, transaction, current, values.Items);
            var delivery = ValidateDelivery(connection, transaction, values);
            var subtotal = decimal.Round(items.Sum(x => x.LineTotal), 2, MidpointRounding.AwayFromZero);
            var discount = LoyaltyRepository.CalculateWithinTransaction(connection, transaction, values.GuestId, subtotal, DateTime.Now);
            var total = decimal.Round(Math.Max(0m, subtotal - discount.Amount) + delivery.Fee, 2, MidpointRounding.AwayFromZero);
            if (total < current.TotalCommitments)
                throw new InvalidOperationException($"Новая сумма заказа ({total:0.00} ₽) меньше суммы брони ({current.TotalCommitments:0.00} ₽). Уменьшить заказ нельзя, пока бронь не будет скорректирована отдельно.");

            UpdateOrder(connection, transaction, session.OrderId, values, guest, discount, subtotal, total, delivery);
            ReplaceItems(connection, transaction, session.OrderId, items);

            transaction.Commit();
            session.Complete();
            return new ExistingOrderUpdateResult(true, session.OrderId, subtotal, discount.Amount, delivery.Fee, total,
                "Изменения существующего заказа сохранены.", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            return ExistingOrderUpdateResult.Failure(session.OrderId, "Изменения заказа не сохранены. Выполнена полная отмена операции: " + ex.Message);
        }
    }

    private static (long Id, string Name, string Phone, string BirthDate) ReadGuest(
        SqliteConnection connection, SqliteTransaction transaction, long guestId)
    {
        if (guestId <= 0) throw new ArgumentOutOfRangeException(nameof(guestId), "Гость не выбран.");
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT Id,FullName,Phone,BirthDate FROM Guests WHERE Id=$id";
        command.Parameters.AddWithValue("$id", guestId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Карточка выбранного гостя не найдена.");
        return (reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
    }

    private static List<CanonicalItem> ValidateItems(
        SqliteConnection connection, SqliteTransaction transaction, OrderEditSnapshot current,
        IReadOnlyList<OrderEditItemSnapshot> requested)
    {
        if (requested is null || requested.Count == 0) throw new InvalidOperationException("Нельзя сохранить пустой заказ.");
        var currentIds = current.Items.Select(x => x.Id).ToHashSet();
        var requestedIds = new HashSet<long>();
        var result = new List<CanonicalItem>(requested.Count);

        foreach (var item in requested)
        {
            if (item.Id == 0 || !requestedIds.Add(item.Id))
                throw new InvalidOperationException("Состав заказа содержит повторяющуюся или некорректную строку.");
            if (item.Id > 0 && !currentIds.Contains(item.Id))
                throw new InvalidOperationException("Строка заказа принадлежит другому заказу или уже удалена.");
            if (item.DishId <= 0 || item.Quantity <= 0 || item.Quantity > 10000)
                throw new InvalidOperationException("Некорректное блюдо или количество.");

            using var dish = connection.CreateCommand(); dish.Transaction = transaction;
            dish.CommandText = @"SELECT d.Name,d.Price,d.Weight,d.PhotoPath
                FROM MenuDishes d JOIN MenuCategories c ON c.Id=d.CategoryId
                WHERE d.Id=$id AND d.IsActive=1 AND c.IsActive=1";
            dish.Parameters.AddWithValue("$id", item.DishId);
            using var dishReader = dish.ExecuteReader();
            if (!dishReader.Read()) throw new InvalidOperationException("Выбранное блюдо больше недоступно в меню.");
            var name = dishReader.GetString(0);
            var price = ReadMoney(dishReader.GetString(1));
            var weight = dishReader.GetString(2);
            var photo = dishReader.IsDBNull(3) ? null : dishReader.GetString(3);
            dishReader.Close();

            if (!string.Equals(item.Name, name, StringComparison.Ordinal) || item.BasePrice != price ||
                !string.Equals(item.Weight, weight, StringComparison.Ordinal) ||
                !string.Equals(item.PhotoPath, photo, StringComparison.Ordinal))
                throw new InvalidOperationException("Данные блюда устарели. Откройте редактирование заново.");

            var modifiers = ValidateModifiers(connection, transaction, item.DishId, item.Modifiers);
            var modifiersTotal = decimal.Round(modifiers.Sum(x => x.Price), 2, MidpointRounding.AwayFromZero);
            var lineTotal = decimal.Round((price + modifiersTotal) * item.Quantity, 2, MidpointRounding.AwayFromZero);
            result.Add(new CanonicalItem(item.Id > 0 ? item.Id : 0, item.DishId, name, price, weight, photo, item.Quantity, modifiers, modifiersTotal, lineTotal));
        }

        return result;
    }

    private static IReadOnlyList<OrderEditModifierSnapshot> ValidateModifiers(
        SqliteConnection connection, SqliteTransaction transaction, long dishId,
        IReadOnlyList<OrderEditModifierSnapshot> requested)
    {
        var ids = requested.Select(x => x.ModifierId).ToArray();
        if (ids.Any(x => x <= 0) || ids.Distinct().Count() != ids.Length)
            throw new InvalidOperationException("Модификаторы блюда содержат повторения или некорректные идентификаторы.");
        var result = new List<OrderEditModifierSnapshot>(requested.Count);
        foreach (var modifier in requested)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = @"SELECT m.Name,m.Price FROM Modifiers m
                JOIN DishModifiers dm ON dm.ModifierId=m.Id
                WHERE dm.DishId=$dish AND m.Id=$modifier AND m.IsActive=1";
            command.Parameters.AddWithValue("$dish", dishId); command.Parameters.AddWithValue("$modifier", modifier.ModifierId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Выбранный модификатор больше недоступен для блюда.");
            var name = reader.GetString(0); var price = ReadMoney(reader.GetString(1));
            if (!string.Equals(modifier.Name, name, StringComparison.Ordinal) || modifier.Price != price)
                throw new InvalidOperationException("Данные модификатора устарели. Откройте редактирование заново.");
            result.Add(new OrderEditModifierSnapshot(modifier.ModifierId, name, price));
        }
        return result;
    }

    private static (string? Area, long? VillageId, string? VillageName, string? Address, decimal Fee) ValidateDelivery(
        SqliteConnection connection, SqliteTransaction transaction, OrderEditValues values)
    {
        if (!DateTime.TryParseExact(values.PickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidOperationException("Дата выдачи заполнена некорректно.");
        if (string.IsNullOrWhiteSpace(values.PickupTime)) throw new InvalidOperationException("Время выдачи не указано.");
        if (values.PickupType == "Pickup") return (null, null, null, null, 0m);
        if (values.PickupType != "Delivery") throw new InvalidOperationException("Неизвестный способ получения.");
        if (string.IsNullOrWhiteSpace(values.DeliveryArea) || string.IsNullOrWhiteSpace(values.DeliveryAddress))
            throw new InvalidOperationException("Для доставки необходимо указать зону и адрес.");
        if (values.DeliveryArea is not ("Town" or "Village")) throw new InvalidOperationException("Неизвестная зона доставки.");
        if (values.DeliveryArea == "Village" && !values.DeliveryVillageId.HasValue)
            throw new InvalidOperationException("Для доставки в деревню необходимо выбрать населённый пункт.");
        if (values.DeliveryArea == "Town" && values.DeliveryVillageId.HasValue)
            throw new InvalidOperationException("Для доставки по Багану населённый пункт не выбирается.");
        var fee = DeliveryRepository.Quote(connection, transaction, values.DeliveryArea, values.DeliveryVillageId);
        string? villageName = null;
        if (values.DeliveryVillageId.HasValue)
        {
            using var village = connection.CreateCommand(); village.Transaction = transaction;
            village.CommandText = "SELECT Name FROM DeliveryVillages WHERE Id=$id AND IsActive=1";
            village.Parameters.AddWithValue("$id", values.DeliveryVillageId.Value);
            villageName = village.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(villageName)) throw new InvalidOperationException("Населённый пункт больше не обслуживается.");
        }
        return (values.DeliveryArea, values.DeliveryVillageId, villageName, values.DeliveryAddress.Trim(), fee);
    }

    private static void UpdateOrder(SqliteConnection connection, SqliteTransaction transaction, long orderId,
        OrderEditValues values, (long Id, string Name, string Phone, string BirthDate) guest,
        LoyaltyDiscount discount, decimal subtotal, decimal total,
        (string? Area, long? VillageId, string? VillageName, string? Address, decimal Fee) delivery)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = @"UPDATE Orders SET GuestId=$guest,GuestName=$name,GuestPhone=$phone,
PickupType=$pickup,PickupDate=$date,PickupTime=$time,TotalAmount=$total,Comment=$comment,
SubtotalAmount=$subtotal,DiscountAmount=$discount,DiscountPercent=$percent,DiscountDetails=$details,
WelcomeDiscountApplied=$welcome,LoyaltyDiscountPercent=$loyalty,BirthdayDiscountApplied=$birthday,
Rolling30Spend=$rolling,DeliveryArea=$area,DeliveryVillageId=$village,DeliveryVillageName=$villageName,
DeliveryAddress=$address,DeliveryFee=$fee
WHERE Id=$id AND IsCancelled=0 AND HandoverStatus='NotIssued' AND PaymentStatus='Unpaid'";
        command.Parameters.AddWithValue("$guest", guest.Id); command.Parameters.AddWithValue("$name", guest.Name); command.Parameters.AddWithValue("$phone", guest.Phone);
        command.Parameters.AddWithValue("$pickup", values.PickupType); command.Parameters.AddWithValue("$date", values.PickupDate); command.Parameters.AddWithValue("$time", values.PickupTime.Trim());
        command.Parameters.AddWithValue("$total", Money(total)); command.Parameters.AddWithValue("$comment", (object?)values.Comment?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("$subtotal", Money(subtotal)); command.Parameters.AddWithValue("$discount", Money(discount.Amount)); command.Parameters.AddWithValue("$percent", Money(discount.TotalPercent)); command.Parameters.AddWithValue("$details", discount.Details);
        command.Parameters.AddWithValue("$welcome", discount.WelcomePercent > 0 ? 1 : 0); command.Parameters.AddWithValue("$loyalty", Money(discount.LoyaltyPercent)); command.Parameters.AddWithValue("$birthday", discount.BirthdayPercent > 0 ? 1 : 0); command.Parameters.AddWithValue("$rolling", Money(discount.Rolling30Spend));
        command.Parameters.AddWithValue("$area", (object?)delivery.Area ?? DBNull.Value); command.Parameters.AddWithValue("$village", (object?)delivery.VillageId ?? DBNull.Value); command.Parameters.AddWithValue("$villageName", (object?)delivery.VillageName ?? DBNull.Value);
        command.Parameters.AddWithValue("$address", (object?)delivery.Address ?? DBNull.Value); command.Parameters.AddWithValue("$fee", Money(delivery.Fee)); command.Parameters.AddWithValue("$id", orderId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Заказ уже изменён, оплачен, выдан, отменён или не найден.");
    }

    private static void ReplaceItems(SqliteConnection connection, SqliteTransaction transaction, long orderId, IReadOnlyList<CanonicalItem> items)
    {
        var retainedIds = items.Where(x => x.ExistingId > 0).Select(x => x.ExistingId).ToHashSet();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Id FROM OrderItems WHERE OrderId=$order";
            read.Parameters.AddWithValue("$order", orderId);
            using var reader = read.ExecuteReader();
            var existingIds = new List<long>();
            while (reader.Read()) existingIds.Add(reader.GetInt64(0));
            reader.Close();
            foreach (var removedId in existingIds.Where(id => !retainedIds.Contains(id)))
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM OrderItems WHERE Id=$id AND OrderId=$order";
                delete.Parameters.AddWithValue("$id", removedId);
                delete.Parameters.AddWithValue("$order", orderId);
                delete.ExecuteNonQuery();
            }
        }

        foreach (var item in items)
        {
            long itemId;
            if (item.ExistingId > 0)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = @"UPDATE OrderItems SET DishId=$dish,DishName=$name,BasePrice=$price,Weight=$weight,
PhotoPath=$photo,Quantity=$qty,ModifiersTotal=$mods,LineTotal=$line
WHERE Id=$id AND OrderId=$order";
                update.Parameters.AddWithValue("$dish", item.DishId);
                update.Parameters.AddWithValue("$name", item.Name);
                update.Parameters.AddWithValue("$price", Money(item.Price));
                update.Parameters.AddWithValue("$weight", item.Weight);
                update.Parameters.AddWithValue("$photo", (object?)item.PhotoPath ?? DBNull.Value);
                update.Parameters.AddWithValue("$qty", item.Quantity);
                update.Parameters.AddWithValue("$mods", Money(item.ModifiersTotal));
                update.Parameters.AddWithValue("$line", Money(item.LineTotal));
                update.Parameters.AddWithValue("$id", item.ExistingId);
                update.Parameters.AddWithValue("$order", orderId);
                if (update.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Строка заказа изменилась во время сохранения.");
                itemId = item.ExistingId;
                using var deleteModifiers = connection.CreateCommand();
                deleteModifiers.Transaction = transaction;
                deleteModifiers.CommandText = "DELETE FROM OrderItemModifiers WHERE OrderItemId=$id";
                deleteModifiers.Parameters.AddWithValue("$id", itemId);
                deleteModifiers.ExecuteNonQuery();
            }
            else
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,PhotoPath,Quantity,ModifiersTotal,LineTotal)
VALUES($order,$dish,$name,$price,$weight,$photo,$qty,$mods,$line); SELECT last_insert_rowid();";
                insert.Parameters.AddWithValue("$order", orderId);
                insert.Parameters.AddWithValue("$dish", item.DishId);
                insert.Parameters.AddWithValue("$name", item.Name);
                insert.Parameters.AddWithValue("$price", Money(item.Price));
                insert.Parameters.AddWithValue("$weight", item.Weight);
                insert.Parameters.AddWithValue("$photo", (object?)item.PhotoPath ?? DBNull.Value);
                insert.Parameters.AddWithValue("$qty", item.Quantity);
                insert.Parameters.AddWithValue("$mods", Money(item.ModifiersTotal));
                insert.Parameters.AddWithValue("$line", Money(item.LineTotal));
                itemId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            foreach (var modifier in item.Modifiers)
            {
                using var insertModifier = connection.CreateCommand();
                insertModifier.Transaction = transaction;
                insertModifier.CommandText = "INSERT INTO OrderItemModifiers(OrderItemId,ModifierId,ModifierName,Price) VALUES($item,$modifier,$name,$price)";
                insertModifier.Parameters.AddWithValue("$item", itemId);
                insertModifier.Parameters.AddWithValue("$modifier", modifier.ModifierId);
                insertModifier.Parameters.AddWithValue("$name", modifier.Name);
                insertModifier.Parameters.AddWithValue("$price", Money(modifier.Price));
                insertModifier.ExecuteNonQuery();
            }
        }
    }
}
