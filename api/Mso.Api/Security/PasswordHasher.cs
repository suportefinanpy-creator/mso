using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Mso.Api.Security;

public static class PasswordHasher
{
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"argon2id${Convert.ToBase64String(salt)}${Convert.ToBase64String(Compute(password, salt))}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 3 || parts[0] != "argon2id") return false;
        var salt = Convert.FromBase64String(parts[1]);
        var expected = Convert.FromBase64String(parts[2]);
        return CryptographicOperations.FixedTimeEquals(Compute(password, salt), expected);
    }

    private static byte[] Compute(string password, byte[] salt)
    {
        using var a = new Argon2id(Encoding.UTF8.GetBytes(password))
        { Salt = salt, DegreeOfParallelism = 2, MemorySize = 19456, Iterations = 2 };
        return a.GetBytes(32);
    }

    /// Política de senha: 10+ caracteres, maiúscula, minúscula, número e não pode ser o nome do negócio.
    public static string? Validate(string password, string businessName)
    {
        if (password.Length < 10) return "A senha deve ter pelo menos 10 caracteres.";
        if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit))
            return "A senha deve ter maiúscula, minúscula e número.";
        if (password.Equals(businessName, StringComparison.OrdinalIgnoreCase))
            return "A senha não pode ser igual ao nome do negócio.";
        return null;
    }
}
