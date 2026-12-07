using System.Text.RegularExpressions;

namespace Life.Web.Vault;

/// <summary>
/// The vault (0.30, Peter 31.10.2026): a hidden area encrypted end to end. A random content key encrypts every block. It lies on the
/// server twice, wrapped: with the passphrase (PBKDF2-SHA-256) and with the recovery key. All crypto happens in the browser;
/// the server only checks the form. Same format as Life 0.40, so old blocks stay readable.
/// </summary>
public static partial class VaultRules
{
    /// <summary>OWASP advice for PBKDF2-HMAC-SHA-256.</summary>
    public const int Iterations = 600_000;
    public const int MaxIterations = 5_000_000;

    /// <summary>Base64 characters, about 70 KB of plain text.</summary>
    public const int BlockMax = 96_000;
    public const int KeyBlockMax = 200;
    public const int MaxEntries = 2000;
    public static readonly TimeSpan OpenFor = TimeSpan.FromMinutes(5);

    [GeneratedRegex("^[A-Za-z0-9+/]+={0,2}$")]
    private static partial Regex Base64();

    /// <summary>An encrypted block: Base64 of a 12-byte IV, the cipher text and a 16-byte tag.</summary>
    public static bool BlockOk(string? block, int max = BlockMax)
        => block is { Length: >= 40 } && block.Length <= max && block.Length % 4 == 0 && Base64().IsMatch(block);

    /// <summary>Salt: exactly 16 bytes as Base64.</summary>
    public static bool SaltOk(string? salt) => salt is { Length: 24 } && Base64().IsMatch(salt);

    public static bool IterationsOk(int iterations) => iterations is >= Iterations and <= MaxIterations;
}
