using Yorikado.Core;

namespace Yorikado.Server;

// The same validation and lock order apply to initial enrollment, startup and offline recovery.
// 07 owns the existing writer lock, also used by pre-roster versions.
internal static class StationRoster
{
    internal const int Maximum = 5;
    internal static string[] DefaultPair => ["07", "08"];

    internal static string[] Normalize(IEnumerable<string> source)
    {
        var ids = source.ToArray();
        if (ids.Length is < 2 or > Maximum || !ids.Contains("07") ||
            ids.Any(id => !StationOptions.IsValidId(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new ArgumentException("Expected 2 to 5 distinct two-digit station IDs, 01 through 99, including 07.");
        return [.. ids.OrderBy(id => id != "07").ThenBy(id => id, StringComparer.Ordinal)];
    }

    internal static bool Legacy(string[] ids) => ids is ["07"] or ["07", "08"];

    internal static string[] FromData(IEnumerable<string> source)
    {
        try { return Normalize(source); }
        catch (ArgumentException) { throw new InvalidDataException("Invalid station roster."); }
    }
}
