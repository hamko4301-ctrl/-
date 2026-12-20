using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public sealed record FinalizedOrder(long Id, string OrderNumber, decimal Subtotal,
    decimal Discount, decimal DeliveryFee, decimal Total, string PaymentStatus);

/// <summary>Атомарное преобразование черновика в окончательный заказ.</summary>
public static class OrderFinalizationRepository
{
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static decimal ReadMoney(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    public static FinalizedOrder FinalizeDraft(AppUser actor, long draftId, string? comment)
    {
        RoleAccess.Require(actor, "Administrator", "Cashier");

        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        // Защита повторного вызова: если предыдущий запрос уже завершился успешно,
        // возвращаем тот же заказ, не создавая новый.
        using (var already = connection.CreateCommand())
        {
            already.Transaction = transaction;
            already.CommandText = @"SELECT o.Id,o.OrderNumber,o.SubtotalAmount,o.DiscountAmount,
                o.DeliveryFee,o.TotalAmount,o.PaymentStatus
                FROM FinalizedDrafts f JOIN Orders o ON o.Id=f.OrderId
                WHERE f.DraftId=$draft AND f.UserId=$user";
            already.Parameters.AddWithValue("$draft", draftId);
            already.Parameters.AddWithValue("$user", actor.Id);
            using var reader = already.ExecuteReader();
            if (reader.Read())
            {
                var result = ReadOrder(reader);
                reader.Close();
                transaction.Commit();
                return result;
            }
        }

        long guestId;
        string guestName;
        string guestPhone;
        string pickupType;
        string pickupTime;
        string pickupDate;
        string draftStatus;
        using (var draft = connection.CreateCommand())
        {
            draft.Transaction = transaction;
            draft.CommandText = @"SELECT d.GuestId,g.FullName,g.Phone,d.PickupType,d.PickupDate,d.PickupTime,d.Status
                FROM DraftOrders d LEFT JOIN Guests g ON g.Id=d.GuestId
                WHERE d.Id=$id AND d.UserId=$user";
            draft.Parameters.AddWithValue("$id", draftId);
            draft.Parameters.AddWithValue("$user", actor.Id);
            using var reader = draft.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Черновик не найден или принадлежит другому сотруднику.");
            if (reader.IsDBNull(0)) throw new InvalidOperationException("В заказе не выбран гость.");
            if (reader.IsDBNull(1) || reader.IsDBNull(2)) throw new InvalidOperationException("Карточка выбранного гостя не найдена.");
            if (reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5)) throw new InvalidOperationException("Не выбраны способ получения, дата или время.");
            guestId = reader.GetInt64(0);
            guestName = reader.GetString(1);
            guestPhone = reader.GetString(2);
            pickupType = reader.GetString(3);
            pickupDate = reader.GetString(4);
            pickupTime = reader.GetString(5);
            draftStatus = reader.GetString(6);
        }
        if (draftStatus != "Active") throw new InvalidOperationException("Черновик уже не активен.");
        if (pickupType is not ("Pickup" or "Delivery")) throw new InvalidOperationException("Неизвестный способ получения.");
        if (!DateTime.TryParseExact(pickupDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidOperationException("Дата выдачи заполнена некорректно.");

        var items = ReadDraftItems(connection, transaction, draftId);
        if (items.Count == 0) throw new InvalidOperationException("Нельзя оформить пустой заказ.");
        if (items.Any(x => x.Quantity <= 0 || x.BasePrice < 0 || x.Modifiers.Any(m => m.Price < 0)))
            throw new InvalidOperationException("В корзине обнаружены некорректные количество или цена.");

        var subtotal = items.Sum(x => decimal.Round((x.BasePrice + x.Modifiers.Sum(m => m.Price)) * x.Quantity,
            2, MidpointRounding.AwayFromZero));
        if (subtotal < 0) throw new InvalidOperationException("Некорректная сумма блюд.");

        string? deliveryArea = null;
        long? villageId = null;
        string? villageName = null;
        string? deliveryAddress = null;
        decimal deliveryFee = 0m;
        if (pickupType == "Delivery")
        {
            using var delivery = connection.CreateCommand();
            delivery.Transaction = transaction;
            delivery.CommandText = @"SELECT d.DeliveryArea,d.DeliveryVillageId,v.Name,d.DeliveryAddress,d.DeliveryFee
                FROM DraftOrders d LEFT JOIN DeliveryVillages v ON v.Id=d.DeliveryVillageId AND v.IsActive=1
                WHERE d.Id=$id";
            delivery.Parameters.AddWithValue("$id", draftId);
            using var reader = delivery.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(3))
                throw new InvalidOperationException("Для доставки необходимо указать зону и адрес.");
            deliveryArea = reader.GetString(0);
            villageId = reader.IsDBNull(1) ? null : reader.GetInt64(1);
            villageName = reader.IsDBNull(2) ? null : reader.GetString(2);
            deliveryAddress = reader.GetString(3);
            deliveryFee = ReadMoney(reader.GetString(4));
            if (deliveryArea == "Village" && (!villageId.HasValue || string.IsNullOrWhiteSpace(villageName)))
                throw new InvalidOperationException("Выбранная деревня больше недоступна. Проверьте адрес доставки.");
            if (deliveryArea is not ("Town" or "Village") || string.IsNullOrWhiteSpace(deliveryAddress))
                throw new InvalidOperationException("Адрес доставки заполнен некорректно.");
            if (deliveryArea == "Town" && villageId.HasValue)
                throw new InvalidOperationException("Для доставки по Багану не должна быть выбрана деревня.");
            if (deliveryFee < 0m) throw new InvalidOperationException("Стоимость доставки не может быть отрицательной.");
        }

        var discount = LoyaltyRepository.CalculateWithinTransaction(connection, transaction, guestId, subtotal, DateTime.Now);
        var total = decimal.Round(Math.Max(0m, subtotal - discount.Amount) + deliveryFee, 2, MidpointRounding.AwayFromZero);
        var orderTimestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
        long? currentShiftId = null;
        using (var shift = connection.CreateCommand())
        {
            shift.Transaction = transaction;
            shift.CommandText = "SELECT Id FROM Shifts WHERE Status='Open' LIMIT 1";
            var shiftValue = shift.ExecuteScalar();
            if (shiftValue is not null && shiftValue is not DBNull)
                currentShiftId = Convert.ToInt64(shiftValue, CultureInfo.InvariantCulture);
        }
        long orderId;
        string orderNumber;

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = @"INSERT INTO Orders(
                OrderNumber,GuestId,GuestName,GuestPhone,PickupType,PickupDate,PickupTime,CookingStatus,HandoverStatus,PaymentStatus,
                CreatedAt,TotalAmount,Comment,SubtotalAmount,DiscountAmount,DiscountPercent,DiscountDetails,
                WelcomeDiscountApplied,LoyaltyDiscountPercent,BirthdayDiscountApplied,Rolling30Spend,
                DeliveryArea,DeliveryVillageId,DeliveryVillageName,DeliveryAddress,DeliveryFee,ShiftId)
                VALUES($number,$guest,$guestName,$guestPhone,$pickup,$pickupDate,$time,'InProgress','NotIssued','Unpaid',
                $created,$total,$comment,$subtotal,$discount,$percent,$details,
                $welcome,$loyalty,$birthday,$rolling,$area,$village,$villageName,$address,$fee,$shift);
                SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$number", "PENDING-" + Guid.NewGuid().ToString("N"));
            insert.Parameters.AddWithValue("$guest", guestId);
            insert.Parameters.AddWithValue("$guestName", guestName);
            insert.Parameters.AddWithValue("$guestPhone", guestPhone);
            insert.Parameters.AddWithValue("$pickup", pickupType);
            insert.Parameters.AddWithValue("$pickupDate", pickupDate);
            insert.Parameters.AddWithValue("$time", pickupTime);
            insert.Parameters.AddWithValue("$created", orderTimestamp);
            insert.Parameters.AddWithValue("$total", Money(total));
            insert.Parameters.AddWithValue("$comment", (object?)(comment?.Trim()) ?? DBNull.Value);
            insert.Parameters.AddWithValue("$subtotal", Money(subtotal));
            insert.Parameters.AddWithValue("$discount", Money(discount.Amount));
            insert.Parameters.AddWithValue("$percent", Money(discount.TotalPercent));
            insert.Parameters.AddWithValue("$details", discount.Details);
            insert.Parameters.AddWithValue("$welcome", discount.WelcomePercent > 0 ? 1 : 0);
            insert.Parameters.AddWithValue("$loyalty", Money(discount.LoyaltyPercent));
            insert.Parameters.AddWithValue("$birthday", discount.BirthdayPercent > 0 ? 1 : 0);
            insert.Parameters.AddWithValue("$rolling", Money(discount.Rolling30Spend));
            insert.Parameters.AddWithValue("$area", (object?)deliveryArea ?? DBNull.Value);
            insert.Parameters.AddWithValue("$village", (object?)villageId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$villageName", (object?)villageName ?? DBNull.Value);
            insert.Parameters.AddWithValue("$address", (object?)deliveryAddress ?? DBNull.Value);
            insert.Parameters.AddWithValue("$fee", Money(deliveryFee));
            insert.Parameters.AddWithValue("$shift", (object?)currentShiftId ?? DBNull.Value);
            orderId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        orderNumber = $"FB-{DateTime.Now:yyyyMMdd}-{orderId:000000}";
        using (var number = connection.CreateCommand())
        {
            number.Transaction = transaction;
            number.CommandText = "UPDATE Orders SET OrderNumber=$number WHERE Id=$id";
            number.Parameters.AddWithValue("$number", orderNumber);
            number.Parameters.AddWithValue("$id", orderId);
            number.ExecuteNonQuery();
        }

        foreach (var item in items)
        {
            long orderItemId;
            var modifiersTotal = item.Modifiers.Sum(x => x.Price);
            var lineTotal = decimal.Round((item.BasePrice + modifiersTotal) * item.Quantity, 2, MidpointRounding.AwayFromZero);
            using (var insertItem = connection.CreateCommand())
            {
                insertItem.Transaction = transaction;
                insertItem.CommandText = @"INSERT INTO OrderItems(OrderId,DishId,DishName,BasePrice,Weight,
                    PhotoPath,Quantity,ModifiersTotal,LineTotal)
                    VALUES($order,$dish,$name,$base,$weight,$photo,$qty,$mods,$line);
                    SELECT last_insert_rowid();";
                insertItem.Parameters.AddWithValue("$order", orderId);
                insertItem.Parameters.AddWithValue("$dish", item.DishId);
                insertItem.Parameters.AddWithValue("$name", item.Name);
                insertItem.Parameters.AddWithValue("$base", Money(item.BasePrice));
                insertItem.Parameters.AddWithValue("$weight", item.Weight);
                insertItem.Parameters.AddWithValue("$photo", (object?)item.PhotoPath ?? DBNull.Value);
                insertItem.Parameters.AddWithValue("$qty", item.Quantity);
                insertItem.Parameters.AddWithValue("$mods", Money(modifiersTotal));
                insertItem.Parameters.AddWithValue("$line", Money(lineTotal));
                orderItemId = Convert.ToInt64(insertItem.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            foreach (var modifier in item.Modifiers)
            {
                using var insertModifier = connection.CreateCommand();
                insertModifier.Transaction = transaction;
                insertModifier.CommandText = @"INSERT INTO OrderItemModifiers(OrderItemId,ModifierId,ModifierName,Price)
                    VALUES($item,$modifier,$name,$price)";
                insertModifier.Parameters.AddWithValue("$item", orderItemId);
                insertModifier.Parameters.AddWithValue("$modifier", modifier.ModifierId);
                insertModifier.Parameters.AddWithValue("$name", modifier.Name);
                insertModifier.Parameters.AddWithValue("$price", Money(modifier.Price));
                insertModifier.ExecuteNonQuery();
            }
        }

        using (var marker = connection.CreateCommand())
        {
            marker.Transaction = transaction;
            marker.CommandText = "INSERT INTO FinalizedDrafts(DraftId,UserId,OrderId,FinalizedAt) VALUES($draft,$user,$order,$at)";
            marker.Parameters.AddWithValue("$draft", draftId);
            marker.Parameters.AddWithValue("$user", actor.Id);
            marker.Parameters.AddWithValue("$order", orderId);
            marker.Parameters.AddWithValue("$at", orderTimestamp);
            marker.ExecuteNonQuery();
        }

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM DraftOrders WHERE Id=$id AND UserId=$user AND Status='Active'";
            delete.Parameters.AddWithValue("$id", draftId);
            delete.Parameters.AddWithValue("$user", actor.Id);
            if (delete.ExecuteNonQuery() != 1) throw new InvalidOperationException("Не удалось закрыть черновик. Операция отменена.");
        }

        transaction.Commit();
        return new FinalizedOrder(orderId, orderNumber, subtotal, discount.Amount, deliveryFee, total, "Unpaid");
    }

    private static FinalizedOrder ReadOrder(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), ReadMoney(reader.GetString(2)),
        ReadMoney(reader.GetString(3)), ReadMoney(reader.GetString(4)),
        ReadMoney(reader.GetString(5)), reader.GetString(6));

    private sealed record DraftModifier(long ModifierId, string Name, decimal Price);
    private sealed record DraftItem(long DishId, string Name, decimal BasePrice, string Weight,
        string? PhotoPath, int Quantity, List<DraftModifier> Modifiers);

    private static List<DraftItem> ReadDraftItems(SqliteConnection connection, SqliteTransaction transaction, long draftId)
    {
        var items = new List<DraftItem>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"SELECT Id,DishId,DishName,BasePrice,Weight,PhotoPath,Quantity
            FROM DraftItems WHERE DraftOrderId=$draft ORDER BY Id";
        command.Parameters.AddWithValue("$draft", draftId);
        using var reader = command.ExecuteReader();
        var raw = new List<(long Id,long DishId,string Name,string Price,string Weight,string? Photo,int Qty)>();
        while (reader.Read()) raw.Add((reader.GetInt64(0),reader.GetInt64(1),reader.GetString(2),reader.GetString(3),
            reader.GetString(4),reader.IsDBNull(5)?null:reader.GetString(5),reader.GetInt32(6)));
        reader.Close();
        foreach (var row in raw)
        {
            var modifiers = new List<DraftModifier>();
            using var modifierQuery = connection.CreateCommand();
            modifierQuery.Transaction = transaction;
            modifierQuery.CommandText = "SELECT ModifierId,ModifierName,Price FROM DraftItemModifiers WHERE DraftItemId=$item ORDER BY ModifierId";
            modifierQuery.Parameters.AddWithValue("$item", row.Id);
            using var modifierReader = modifierQuery.ExecuteReader();
            while (modifierReader.Read()) modifiers.Add(new DraftModifier(modifierReader.GetInt64(0),
                modifierReader.GetString(1), decimal.Round(ReadMoney(modifierReader.GetString(2)), 2, MidpointRounding.AwayFromZero)));
            items.Add(new DraftItem(row.DishId,row.Name,decimal.Round(ReadMoney(row.Price), 2, MidpointRounding.AwayFromZero),
                row.Weight,row.Photo,row.Qty,modifiers));
        }
        return items;
    }
}
