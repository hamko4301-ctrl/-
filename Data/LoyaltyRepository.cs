using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

/// <summary>Снимок автоматических скидок для текущего заказа.</summary>
public sealed record LoyaltyDiscount(
    decimal Rolling30Spend,
    decimal LoyaltyPercent,
    decimal BirthdayPercent,
    decimal WelcomePercent,
    decimal TotalPercent,
    decimal Amount,
    string Details)
{
    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    public decimal FinalTotal(decimal subtotal) => Math.Max(0m, subtotal - Amount);
}

public sealed record LoyaltySettings(
    bool SystemEnabled,
    bool WelcomeEnabled,
    decimal WelcomePercent,
    bool LoyaltyEnabled,
    decimal LoyaltyThreshold,
    decimal LoyaltyInitialPercent,
    decimal LoyaltyStepSpend,
    decimal LoyaltyStepPercent,
    bool BirthdayEnabled,
    decimal BirthdayPercent,
    int BirthdayWindowDays,
    int RollingDays,
    decimal MaximumPercent);

public static class LoyaltyRepository
{
    private const decimal MaximumDiscountPercent = 15m;
    public const decimal FixedWelcomePercent = 5m;
    public const decimal FixedBirthdayPercent = 5m;
    public const int FixedBirthdayWindowDays = 3;

    public static LoyaltySettings GetSettings()
    {
        var values = SettingsRepository.GetAll();
        return new LoyaltySettings(
            GetBool(values, "LoyaltyEnabled", true),
            GetBool(values, "WelcomeDiscountEnabled", true),
            GetDecimal(values, "WelcomeDiscountPercent", FixedWelcomePercent),
            GetBool(values, "LoyaltyDiscountEnabled", true),
            GetDecimal(values, "LoyaltyThreshold", 5000m),
            GetDecimal(values, "LoyaltyInitialPercent", 1m),
            GetDecimal(values, "LoyaltyStepSpend", 2000m),
            GetDecimal(values, "LoyaltyStepPercent", 1m),
            GetBool(values, "BirthdayDiscountEnabled", true),
            GetDecimal(values, "BirthdayDiscountPercent", FixedBirthdayPercent),
            GetInt(values, "BirthdayWindowDays", FixedBirthdayWindowDays),
            GetInt(values, "LoyaltyRollingDays", 30),
            GetDecimal(values, "LoyaltyMaximumPercent", 15m));
    }

    public static LoyaltySettings GetDefaultSettings() =>
        new(true, true, FixedWelcomePercent, true, 5000m, 1m, 2000m, 1m,
            true, FixedBirthdayPercent, FixedBirthdayWindowDays, 30, 15m);

    public static LoyaltySettings ReadSettings(IReadOnlyDictionary<string, string> values)
    {
        // Однократное восстановление ранее принудительно отключённых скидок.
        // После первого сохранения пользовательские переключатели сохраняются штатно.
        var restored = GetBool(values, "LoyaltyWelcomeBirthdayRestoredV1", false);
        return new LoyaltySettings(
            GetBool(values, "LoyaltyEnabled", true),
            restored ? GetBool(values, "WelcomeDiscountEnabled", true) : true,
            restored ? GetDecimal(values, "WelcomeDiscountPercent", FixedWelcomePercent) : FixedWelcomePercent,
            GetBool(values, "LoyaltyDiscountEnabled", true),
            GetDecimal(values, "LoyaltyThreshold", 5000m),
            GetDecimal(values, "LoyaltyInitialPercent", 1m),
            GetDecimal(values, "LoyaltyStepSpend", 2000m),
            GetDecimal(values, "LoyaltyStepPercent", 1m),
            restored ? GetBool(values, "BirthdayDiscountEnabled", true) : true,
            restored ? GetDecimal(values, "BirthdayDiscountPercent", FixedBirthdayPercent) : FixedBirthdayPercent,
            FixedBirthdayWindowDays,
            GetInt(values, "LoyaltyRollingDays", 30),
            GetDecimal(values, "LoyaltyMaximumPercent", 15m));
    }

    public static Dictionary<string, string> SettingsValues(LoyaltySettings settings) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["LoyaltyEnabled"] = settings.SystemEnabled ? "1" : "0",
        ["LoyaltyWelcomeBirthdayRestoredV1"] = "1",
        ["WelcomeDiscountEnabled"] = settings.WelcomeEnabled ? "1" : "0",
        ["WelcomeDiscountPercent"] = FixedWelcomePercent.ToString("0.00", CultureInfo.InvariantCulture),
        ["LoyaltyDiscountEnabled"] = settings.LoyaltyEnabled ? "1" : "0",
        ["LoyaltyThreshold"] = settings.LoyaltyThreshold.ToString("0.00", CultureInfo.InvariantCulture),
        ["LoyaltyInitialPercent"] = settings.LoyaltyInitialPercent.ToString("0.00", CultureInfo.InvariantCulture),
        ["LoyaltyStepSpend"] = settings.LoyaltyStepSpend.ToString("0.00", CultureInfo.InvariantCulture),
        ["LoyaltyStepPercent"] = settings.LoyaltyStepPercent.ToString("0.00", CultureInfo.InvariantCulture),
        ["BirthdayDiscountEnabled"] = settings.BirthdayEnabled ? "1" : "0",
        ["BirthdayDiscountPercent"] = FixedBirthdayPercent.ToString("0.00", CultureInfo.InvariantCulture),
        ["BirthdayWindowDays"] = FixedBirthdayWindowDays.ToString(CultureInfo.InvariantCulture),
        ["LoyaltyRollingDays"] = settings.RollingDays.ToString(CultureInfo.InvariantCulture),
        ["LoyaltyMaximumPercent"] = settings.MaximumPercent.ToString("0.00", CultureInfo.InvariantCulture)
    };

    public static void ValidateSettings(LoyaltySettings settings)
    {
        if (settings.LoyaltyInitialPercent is < 0m or > 100m ||
            settings.LoyaltyStepPercent is < 0m or > 100m ||
            settings.MaximumPercent is < 0m or > 100m)
            throw new ArgumentOutOfRangeException(nameof(settings), "Проценты должны быть от 0 до 100.");
        if (settings.WelcomePercent != FixedWelcomePercent || settings.BirthdayPercent != FixedBirthdayPercent ||
            settings.BirthdayWindowDays != FixedBirthdayWindowDays)
            throw new ArgumentException("Приветственная и праздничная скидки фиксированы: 5%, окно дня рождения ±3 дня.");
        if (settings.LoyaltyThreshold < 0m) throw new ArgumentOutOfRangeException(nameof(settings), "Минимальный порог не может быть отрицательным.");
        if (settings.LoyaltyStepSpend <= 0m) throw new ArgumentOutOfRangeException(nameof(settings), "Шаг расходов должен быть больше нуля.");
        if (settings.RollingDays <= 0) throw new ArgumentOutOfRangeException(nameof(settings), "Скользящий период должен быть положительным.");
    }

    public static LoyaltyDiscount Calculate(long? guestId, decimal subtotal, DateTime? at = null)
    {
        if (subtotal < 0) throw new ArgumentOutOfRangeException(nameof(subtotal));
        if (!guestId.HasValue)
            return new LoyaltyDiscount(0m, 0m, 0m, 0m, 0m, 0m, "Гость не выбран");

        var now = at ?? DateTime.Now;
        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        var birthDate = ReadGuestBirthDate(connection, guestId.Value);
        if (birthDate == null)
            return new LoyaltyDiscount(0m, 0m, 0m, 0m, 0m, 0m, "Карточка гостя не найдена");

        var settings = GetSettings();
        ValidateSettings(settings);
        var rollingSpend = ReadRollingSpend(connection, guestId.Value, now, settings.RollingDays);
        var loyaltyPercent = settings.SystemEnabled && settings.LoyaltyEnabled ? CalculateLoyaltyPercent(rollingSpend, settings) : 0m;
        var birthdayPercent = settings.SystemEnabled && settings.BirthdayEnabled && IsBirthdayWindow(birthDate, now, FixedBirthdayWindowDays) ? FixedBirthdayPercent : 0m;
        var welcomePercent = settings.SystemEnabled && settings.WelcomeEnabled && !HasConsumedWelcomeDiscount(connection, guestId.Value) ? FixedWelcomePercent : 0m;
        var uncapped = loyaltyPercent + birthdayPercent + welcomePercent;
        var totalPercent = settings.SystemEnabled ? Math.Min(settings.MaximumPercent, uncapped) : 0m;
        var amount = decimal.Round(subtotal * totalPercent / 100m, 2, MidpointRounding.AwayFromZero);
        var parts = new List<string>();
        if (loyaltyPercent > 0) parts.Add($"Накопительная {loyaltyPercent:0.##}%");
        if (birthdayPercent > 0) parts.Add($"День рождения {birthdayPercent:0.##}%");
        if (welcomePercent > 0) parts.Add($"Приветственная {welcomePercent:0.##}%");
        if (uncapped > settings.MaximumPercent) parts.Add($"Применён общий лимит {settings.MaximumPercent:0.##}%");
        var details = parts.Count == 0 ? "Скидки не начислены" : string.Join(" · ", parts);
        return new LoyaltyDiscount(rollingSpend, loyaltyPercent, birthdayPercent, welcomePercent, totalPercent, amount, details);
    }

    internal static LoyaltyDiscount CalculateWithinTransaction(SqliteConnection connection, SqliteTransaction transaction,
        long guestId, decimal subtotal, DateTime at)
    {
        if (subtotal < 0) throw new ArgumentOutOfRangeException(nameof(subtotal));
        using var guest = connection.CreateCommand(); guest.Transaction = transaction;
        guest.CommandText = "SELECT BirthDate FROM Guests WHERE Id=$id"; guest.Parameters.AddWithValue("$id", guestId);
        var birthDate = guest.ExecuteScalar() as string;
        if (birthDate is null) throw new InvalidOperationException("Карточка выбранного гостя не найдена.");
        var settings = ReadSettings(connection, transaction);
        ValidateSettings(settings);
        var from = at.AddDays(-settings.RollingDays).ToString("O", CultureInfo.InvariantCulture);
        var to = at.ToString("O", CultureInfo.InvariantCulture);
        decimal paid = 0m;
        using (var payments = connection.CreateCommand())
        {
            payments.Transaction = transaction;
            payments.CommandText = @"SELECT p.Amount FROM Orders o JOIN Payments p ON p.OrderId=o.Id AND p.IsVoided=0
                WHERE o.GuestId=$guest AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)
                AND o.PaymentStatus IN ('Paid','PartiallyPaid')";
            payments.Parameters.AddWithValue("$guest", guestId); payments.Parameters.AddWithValue("$from", from); payments.Parameters.AddWithValue("$to", to);
            using var reader = payments.ExecuteReader(); while (reader.Read()) paid += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        }
        decimal refunded = 0m;
        using (var refunds = connection.CreateCommand())
        {
            refunds.Transaction = transaction;
            refunds.CommandText = @"SELECT r.Amount FROM Refunds r JOIN Orders o ON o.Id=r.OrderId
                WHERE o.GuestId=$guest AND datetime(o.CreatedAt)>=datetime($from) AND datetime(o.CreatedAt)<datetime($to)";
            refunds.Parameters.AddWithValue("$guest", guestId); refunds.Parameters.AddWithValue("$from", from); refunds.Parameters.AddWithValue("$to", to);
            using var reader = refunds.ExecuteReader(); while (reader.Read()) refunded += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        }
        var rolling = Math.Max(0m, paid - refunded);
        var loyalty = settings.SystemEnabled && settings.LoyaltyEnabled ? CalculateLoyaltyPercent(rolling, settings) : 0m;
        var birthday = settings.SystemEnabled && settings.BirthdayEnabled && IsBirthdayWindow(birthDate, at, FixedBirthdayWindowDays) ? FixedBirthdayPercent : 0m;
        using var welcome = connection.CreateCommand(); welcome.Transaction = transaction;
        welcome.CommandText = @"SELECT EXISTS(SELECT 1 FROM Orders o WHERE o.GuestId=$guest
            AND o.WelcomeDiscountApplied=1 AND o.WelcomeDiscountReleased=0
            AND NOT EXISTS(SELECT 1 FROM Refunds r WHERE r.OrderId=o.Id))";
        welcome.Parameters.AddWithValue("$guest", guestId);
        var welcomePercent = settings.SystemEnabled && settings.WelcomeEnabled && Convert.ToInt64(welcome.ExecuteScalar(), CultureInfo.InvariantCulture) == 0 ? FixedWelcomePercent : 0m;
        var uncapped = loyalty + birthday + welcomePercent;
        var totalPercent = settings.SystemEnabled ? Math.Min(settings.MaximumPercent, uncapped) : 0m;
        var amount = decimal.Round(subtotal * totalPercent / 100m, 2, MidpointRounding.AwayFromZero);
        var parts = new List<string>();
        if (loyalty > 0) parts.Add($"Накопительная {loyalty:0.##}%");
        if (birthday > 0) parts.Add($"День рождения {birthday:0.##}%");
        if (welcomePercent > 0) parts.Add($"Приветственная {welcomePercent:0.##}%");
        if (uncapped > settings.MaximumPercent) parts.Add($"Применён общий лимит {settings.MaximumPercent:0.##}%");
        return new LoyaltyDiscount(rolling, loyalty, birthday, welcomePercent, totalPercent, amount,
            parts.Count == 0 ? "Скидки не начислены" : string.Join(" · ", parts));
    }

    public static decimal CalculateLoyaltyPercent(decimal rolling30Spend) =>
        CalculateLoyaltyPercent(rolling30Spend, GetSettings());

    public static decimal CalculateLoyaltyPercent(decimal rolling30Spend, LoyaltySettings settings)
    {
        if (!settings.SystemEnabled || !settings.LoyaltyEnabled || rolling30Spend < settings.LoyaltyThreshold) return 0m;
        var steps = decimal.Floor((rolling30Spend - settings.LoyaltyThreshold) / settings.LoyaltyStepSpend);
        return settings.LoyaltyInitialPercent + steps * settings.LoyaltyStepPercent;
    }

    public static bool IsBirthdayWindow(string birthDate, DateTime now) =>
        IsBirthdayWindow(birthDate, now, FixedBirthdayWindowDays);

    public static bool IsBirthdayWindow(string birthDate, DateTime now, int windowDays)
    {
        if (!DateTime.TryParseExact(birthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birth)) return false;
        for (var year = now.Year - 1; year <= now.Year + 1; year++)
        {
            var day = Math.Min(birth.Day, DateTime.DaysInMonth(year, birth.Month));
            var birthday = new DateTime(year, birth.Month, day);
            if (Math.Abs((now.Date - birthday).Days) <= windowDays) return true;
        }
        return false;
    }

    private static string? ReadGuestBirthDate(SqliteConnection connection, long guestId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT BirthDate FROM Guests WHERE Id=$id";
        command.Parameters.AddWithValue("$id", guestId);
        var value = command.ExecuteScalar();
        return value == null || value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static decimal ReadRollingSpend(SqliteConnection connection, long guestId, DateTime now, int rollingDays)
    {
        var from = now.AddDays(-rollingDays).ToString("O", CultureInfo.InvariantCulture);
        var to = now.ToString("O", CultureInfo.InvariantCulture);
        decimal paid = 0m;
        using (var payments = connection.CreateCommand())
        {
            payments.CommandText = @"SELECT p.Amount FROM Orders o JOIN Payments p ON p.OrderId=o.Id AND p.IsVoided=0
                WHERE o.GuestId=$guest AND datetime(o.CreatedAt) >= datetime($from)
                  AND datetime(o.CreatedAt) < datetime($to) AND o.PaymentStatus IN ('Paid','PartiallyPaid')";
            payments.Parameters.AddWithValue("$guest", guestId); payments.Parameters.AddWithValue("$from", from); payments.Parameters.AddWithValue("$to", to);
            using var reader = payments.ExecuteReader(); while (reader.Read()) paid += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        }
        decimal refunded = 0m;
        using (var refunds = connection.CreateCommand())
        {
            refunds.CommandText = @"SELECT r.Amount FROM Refunds r JOIN Orders o ON o.Id=r.OrderId
                WHERE o.GuestId=$guest AND datetime(o.CreatedAt) >= datetime($from) AND datetime(o.CreatedAt) < datetime($to)";
            refunds.Parameters.AddWithValue("$guest", guestId); refunds.Parameters.AddWithValue("$from", from); refunds.Parameters.AddWithValue("$to", to);
            using var reader = refunds.ExecuteReader(); while (reader.Read()) refunded += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        }
        return Math.Max(0m, paid - refunded);
    }

    public static LoyaltyDiscount CalculatePreview(LoyaltySettings settings, decimal subtotal, decimal rollingSpend,
        bool welcomeAvailable, bool birthdayActive)
    {
        ValidateSettings(settings);
        if (subtotal < 0m) throw new ArgumentOutOfRangeException(nameof(subtotal));
        var loyalty = settings.SystemEnabled && settings.LoyaltyEnabled ? CalculateLoyaltyPercent(Math.Max(0m, rollingSpend), settings) : 0m;
        var birthday = settings.SystemEnabled && settings.BirthdayEnabled && birthdayActive ? FixedBirthdayPercent : 0m;
        var welcome = settings.SystemEnabled && settings.WelcomeEnabled && welcomeAvailable ? FixedWelcomePercent : 0m;
        var uncapped = loyalty + birthday + welcome;
        var total = settings.SystemEnabled ? Math.Min(settings.MaximumPercent, uncapped) : 0m;
        var amount = decimal.Round(subtotal * total / 100m, 2, MidpointRounding.AwayFromZero);
        var parts = new List<string>();
        if (loyalty > 0m) parts.Add($"Накопительная {loyalty:0.##}%");
        if (birthday > 0m) parts.Add($"День рождения {birthday:0.##}%");
        if (welcome > 0m) parts.Add($"Приветственная {welcome:0.##}%");
        if (uncapped > settings.MaximumPercent) parts.Add($"Применён общий лимит {settings.MaximumPercent:0.##}%");
        return new LoyaltyDiscount(Math.Max(0m, rollingSpend), loyalty, birthday, welcome, total, amount,
            parts.Count == 0 ? "Скидки не начислены" : string.Join(" · ", parts));
    }

    private static bool GetBool(IReadOnlyDictionary<string,string> values, string key, bool fallback)
    {
        if (!values.TryGetValue(key, out var value)) return fallback;
        return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }
    private static decimal GetDecimal(IReadOnlyDictionary<string,string> values, string key, decimal fallback) =>
        values.TryGetValue(key, out var value) && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
    private static int GetInt(IReadOnlyDictionary<string,string> values, string key, int fallback) =>
        values.TryGetValue(key, out var value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static LoyaltySettings ReadSettings(SqliteConnection connection, SqliteTransaction transaction)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT Key,Value FROM AppSettings";
        using var reader = command.ExecuteReader();
        while (reader.Read()) values[reader.GetString(0)] = reader.GetString(1);
        return ReadSettings(values);
    }

    private static bool HasConsumedWelcomeDiscount(SqliteConnection connection, long guestId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"SELECT EXISTS(SELECT 1 FROM Orders o WHERE o.GuestId=$guest
            AND o.WelcomeDiscountApplied=1 AND o.WelcomeDiscountReleased=0
            AND NOT EXISTS(SELECT 1 FROM Refunds r WHERE r.OrderId=o.Id))";
        command.Parameters.AddWithValue("$guest", guestId);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }
}