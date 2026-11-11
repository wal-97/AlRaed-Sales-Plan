using System.Security.Cryptography;

namespace Utility;

/// <summary>
/// One-way password hashing (PBKDF2-SHA256). Passwords are never stored or recoverable.
/// The iteration count is stored per user so it can be raised later without breaking accounts.
/// </summary>
public static class PasswordHasher
{
    public const int DefaultIterations = 600_000;
    public const int SaltSize = 16;
    public const int HashSize = 32;
    /// <summary>Any non-empty password is accepted (the owner's choice: docs/01 §7).</summary>
    public const int MinLength = 1;

    public static (byte[] Hash, byte[] Salt, int Iterations) Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, DefaultIterations, HashAlgorithmName.SHA256, HashSize);
        return (hash, salt, DefaultIterations);
    }

    public static bool Verify(string password, byte[] hash, byte[] salt, int iterations)
    {
        // An empty stored hash must never verify: a zero-length derivation equals a zero-length hash.
        if (password is null || hash is null || salt is null || iterations <= 0 || hash.Length == 0) return false;
        var candidate = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, hash.Length);
        return CryptographicOperations.FixedTimeEquals(candidate, hash);
    }

    /// <summary>Runs a full-cost hash to equalise timing when the user does not exist.</summary>
    public static void DummyVerify(string password)
    {
        Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, new byte[SaltSize], DefaultIterations, HashAlgorithmName.SHA256, HashSize);
    }
}
