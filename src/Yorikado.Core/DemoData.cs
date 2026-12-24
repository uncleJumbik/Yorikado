using System.Collections.Immutable;

namespace Yorikado.Core;

/// <summary>Prices are integer kopecks. Quantities are individual units.</summary>
public sealed record Product(string Id, int Price, int Stock, string Category);
public sealed record Tariff(int Minutes, int Price);

public static class DemoData
{
    public const string Station = "07";
    public const int Seconds = 8_076;
    public const int Balance = 85_000;

    public static ImmutableArray<string> Recent { get; } =
        ["breach", "ember", "nocturne", "velocity", "sprout", "district"];

    public static ImmutableArray<Product> Products { get; } =
    [
        new("energy", 19_000, 10, "drinks"),
        new("cola",   12_000, 12, "drinks"),
        new("water",   8_000,  8, "drinks"),
        new("burger", 25_000,  6, "food"),
        new("fries",  14_000,  5, "food"),
        new("chips",  11_000,  4, "snacks")
    ];

    public static ImmutableArray<Tariff> Tariffs { get; } =
        [new(30, 10_000), new(60, 18_000), new(180, 45_000)];
}
