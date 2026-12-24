using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Yorikado.Core;

public sealed class PlayerProfile(string name)
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; } = name;
    public string Cover { get; set; } = "profile";
    public HashSet<string> Favorites { get; } = new(StringComparer.Ordinal);
    public ImmutableList<string> History { get; internal set; } = [.. DemoData.Recent];
}

public interface IAccounts
{
    PlayerProfile? ByCode(string code);
    PlayerProfile? ByPhone(string phone, string password);
    PlayerProfile? Create(string phone, string password, string name);
}

/// <summary>Demo identities exist only for the lifetime of this instance.</summary>
public sealed class LocalAccounts : IAccounts
{
    private const string DemoNumber = "0000000007";
    private readonly PlayerProfile _demo;
    private readonly Dictionary<string, Entry> _accounts = [];

    public LocalAccounts() : this("Guest") { }
    public LocalAccounts(string guestName) => _demo = new(guestName);

    private sealed record Entry(PlayerProfile Profile, byte[] Salt, byte[] Hash);

    public PlayerProfile? ByCode(string code) => code == "070707" ? _demo : null;

    public PlayerProfile? ByPhone(string phone, string password)
    {
        if (Normalize(phone) is not { } number) return null;
        if (number == DemoNumber) return password == "yorikado-demo" ? _demo : null;
        if (!_accounts.TryGetValue(number, out var entry)) return null;
        return CryptographicOperations.FixedTimeEquals(Hash(password, entry.Salt), entry.Hash)
            ? entry.Profile : null;
    }

    public PlayerProfile? Create(string phone, string password, string name)
    {
        if (Normalize(phone) is not { } number || number == DemoNumber ||
            _accounts.ContainsKey(number) || string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(password) || password.Length < 4)
            return null;

        var salt = RandomNumberGenerator.GetBytes(16);
        var profile = new PlayerProfile(name.Trim());
        _accounts.Add(number, new Entry(profile, salt, Hash(password, salt)));
        return profile;
    }

    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);

    private static string? Normalize(string phone)
    {
        if (phone.Any(c => !char.IsAsciiDigit(c) && !" +()-".Contains(c))) return null;
        string digits = new(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 11 && digits[0] is '7' or '8') digits = digits[1..];
        return digits.Length == 10 ? digits : null;
    }
}
