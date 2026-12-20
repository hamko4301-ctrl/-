using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

/// <summary>Central role checks. A window's cached identity is not trusted after a user is disabled or changed.</summary>
public static class RoleAccess
{
    public static void Require(AppUser actor, params string[] allowedRoles)
    {
        if (actor is null) throw new UnauthorizedAccessException("Сеанс пользователя недействителен. Выполните вход заново.");
        using var c = new SqliteConnection(Database.ConnectionString);
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Role,IsActive FROM Users WHERE Id=$id";
        q.Parameters.AddWithValue("$id", actor.Id);
        using var r = q.ExecuteReader();
        if (!r.Read() || r.GetInt64(1) != 1 || !string.Equals(r.GetString(0), actor.Role, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Учётная запись отключена или сеанс устарел. Выполните вход заново.");
        if (!allowedRoles.Contains(actor.Role, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("Недостаточно прав для выполнения операции.");
    }

    public static bool IsAdministrator(AppUser actor) => actor is not null && actor.Role == "Administrator";
    public static bool CanHandleOrders(AppUser actor) => actor is not null && (actor.Role is "Administrator" or "Cashier" or "Cook");
    public static bool CanTakePayments(AppUser actor) => actor is not null && (actor.Role is "Administrator" or "Cashier");
}
