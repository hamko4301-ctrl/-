using System.Security.Cryptography;
namespace FeniksBagan.Security;
public static class PasswordHasher
{
    private const int Iterations = 600000;
    public static (string Salt, string Hash) Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }
    public static bool Verify(string password, string saltText, string hashText)
    {
        try {
            byte[] salt = Convert.FromBase64String(saltText), expected = Convert.FromBase64String(hashText);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        } catch (FormatException) { return false; }
    }
}