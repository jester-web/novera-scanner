using System.Security.Cryptography;
using System.Text;

namespace NoveraServer;

public sealed record ShopierProduct(string Id, string Name, int Seats, int Days, bool Lifetime, string Period)
{
    public string SubscriptionName => $"{Name} · {Period}";
}

public static class ShopierActivation
{
    private static readonly IReadOnlyDictionary<string, ShopierProduct> Products = new Dictionary<string, ShopierProduct>(StringComparer.Ordinal)
    {
        ["53749072"] = new("53749072", "Basic", 1, 30, false, "1 Aylık"),
        ["53749177"] = new("53749177", "Basic", 1, 90, false, "3 Aylık"),
        ["53749220"] = new("53749220", "Basic", 1, 0, true, "Ömür Boyu"),
        ["53749374"] = new("53749374", "Professional", 5, 30, false, "1 Aylık"),
        ["53749412"] = new("53749412", "Professional", 5, 90, false, "3 Aylık"),
        ["53749466"] = new("53749466", "Professional", 5, 0, true, "Ömür Boyu"),
        ["53749487"] = new("53749487", "Enterprise", 15, 30, false, "1 Aylık"),
        ["53749511"] = new("53749511", "Enterprise", 15, 90, false, "3 Aylık"),
        ["53749528"] = new("53749528", "Enterprise", 15, 0, true, "Ömür Boyu")
    };

    public static bool TryGetProduct(string? id, out ShopierProduct product) =>
        Products.TryGetValue((id ?? "").Trim(), out product!);

    public static string EmailHash(string secret, string email)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(normalized)));
    }

    public static bool FixedTimeHexEquals(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            var a = Convert.FromHexString(left);
            var b = Convert.FromHexString(right);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch (FormatException) { return false; }
    }

    public static bool VerifySignature(ReadOnlySpan<byte> body, string secret, string? signature)
    {
        var supplied = (signature ?? "").Trim();
        if (supplied.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) supplied = supplied[7..].Trim();
        if (supplied.Length == 0) return false;

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        byte[]? actual = null;
        if (supplied.Length == 64 && supplied.All(char.IsAsciiHexDigit))
        {
            try { actual = Convert.FromHexString(supplied); }
            catch (FormatException) { }
        }
        else
        {
            try { actual = Convert.FromBase64String(supplied); }
            catch (FormatException) { }
        }
        return actual is { Length: 32 } && CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
