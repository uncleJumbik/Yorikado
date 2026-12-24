using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace Yorikado.Server;

internal sealed class OperatorAccount
{
    private const string FileName = "operator.json";
    private static readonly PasswordHasher<OperatorAccount> Hasher = new();
    public required string PasswordHash { get; init; }

    public static OperatorAccount Load(string directory)
    {
        var account = JsonSerializer.Deserialize<OperatorAccount>(
            File.ReadAllBytes(Path.Combine(directory, FileName)));
        if (account == null || string.IsNullOrEmpty(account.PasswordHash) ||
            Convert.FromBase64String(account.PasswordHash).Length < 32)
            throw new InvalidDataException();
        return account;
    }

    public bool Matches(string? password) =>
        Valid(password) && Hasher.VerifyHashedPassword(this, PasswordHash, password!)
            != PasswordVerificationResult.Failed;

    private static bool Valid(string? value) =>
        value is { Length: >= 12 and <= 128 } && !string.IsNullOrWhiteSpace(value)
            && !value.Any(char.IsControl);

    // Enrollment never starts Kestrel. Do not accept secrets in arguments or environment.
    public static int Setup(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (File.Exists(path))
        {
            Console.Error.WriteLine("Operator already configured. Nothing changed.");
            return 3;
        }
        if (Console.IsInputRedirected) Console.InputEncoding = new UTF8Encoding(false);
        string? password = ReadSecret("New operator password (12-128 characters): ");
        string? repeat = ReadSecret("Repeat password: ");
        if (!Valid(password) || password != repeat)
        {
            Console.Error.WriteLine("Use 12-128 characters and enter the same password twice.");
            return 3;
        }
        Directory.CreateDirectory(directory);
        var account = new OperatorAccount { PasswordHash = "" };
        string hash = Hasher.HashPassword(account, password!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new OperatorAccount { PasswordHash = hash });
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }

        Console.WriteLine("Operator configured. Start the server with the same data directory.");
        return 0;
    }

    private static string? ReadSecret(string prompt)
    {
        if (Console.IsInputRedirected) return Console.ReadLine();
        Console.Write(prompt);
        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return value.ToString();
            }
            if (key.Key == ConsoleKey.Backspace && value.Length > 0) value.Length--;
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        }
    }
}
