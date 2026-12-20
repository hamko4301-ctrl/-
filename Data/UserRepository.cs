using Microsoft.Data.Sqlite;
using FeniksBagan.Security;
namespace FeniksBagan.Data;
public sealed record AppUser(long Id, string DisplayName, string Login, string Role, bool IsTestMode = false);
public static class UserRepository
{
    public static bool HasAdministrator()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT EXISTS(SELECT 1 FROM Users WHERE Role='Administrator' AND IsActive=1)";
        return Convert.ToInt64(q.ExecuteScalar()) == 1;
    }

    public static AppUser? GetFirstActiveAdministratorForTestMode()
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Login,Role FROM Users WHERE Role='Administrator' AND IsActive=1 ORDER BY Id LIMIT 1";
        using var r = q.ExecuteReader();
        return r.Read()
            ? new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), true)
            : null;
    }
    public static void CreateAdministrator(string name, string login, string password)
    {
        var (salt, hash) = PasswordHasher.Hash(password);
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "INSERT INTO Users(DisplayName,Login,Role,CredentialSalt,CredentialHash,CreatedAt) VALUES($n,$l,'Administrator',$s,$h,$d)";
        q.Parameters.AddWithValue("$n", name.Trim()); q.Parameters.AddWithValue("$l", login.Trim());
        q.Parameters.AddWithValue("$s", salt); q.Parameters.AddWithValue("$h", hash);
        q.Parameters.AddWithValue("$d", DateTimeOffset.Now.ToString("O")); q.ExecuteNonQuery();
    }
    public static bool VerifyAdministratorPassword(long userId, string password)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT CredentialSalt,CredentialHash FROM Users WHERE Id=$id AND Role='Administrator' AND IsActive=1";
        q.Parameters.AddWithValue("$id", userId);
        using var r = q.ExecuteReader();
        return r.Read() && PasswordHasher.Verify(password, r.GetString(0), r.GetString(1));
    }

    public static AppUser? AuthenticateAdministrator(string password)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Login,Role,CredentialSalt,CredentialHash FROM Users WHERE Role='Administrator' AND IsActive=1 ORDER BY Id";
        using var r = q.ExecuteReader();
        while (r.Read())
            if (PasswordHasher.Verify(password, r.GetString(4), r.GetString(5)))
                return new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));
        return null;
    }

    public static AppUser? Authenticate(string login, string password)
    {
        using var c = new SqliteConnection(Database.ConnectionString); c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,DisplayName,Login,Role,CredentialSalt,CredentialHash FROM Users WHERE Login=$l AND IsActive=1 LIMIT 1";
        q.Parameters.AddWithValue("$l", login.Trim());
        using var r = q.ExecuteReader();
        if (!r.Read() || !PasswordHasher.Verify(password, r.GetString(4), r.GetString(5))) return null;
        return new AppUser(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));
    }
}