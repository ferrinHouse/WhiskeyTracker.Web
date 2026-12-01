using Microsoft.EntityFrameworkCore;
using WhiskeyTracker.Web.Data;

namespace WhiskeyTracker.Web.Services;

/// Cost per dram for one priced bottle.
public record BottleDramCost(int BottleId, int WhiskeyId, string Brand, string Name, decimal PurchasePrice, int CapacityMl, decimal CostPerDram);

/// Ratings grouped by a whiskey attribute (region or type).
public record PreferenceStat(string Label, int TastingCount, double AverageRating);

public record UserStats
{
    public int BottleCount { get; init; }
    public int FullCount { get; init; }
    public int OpenedCount { get; init; }
    public int EmptyCount { get; init; }
    public int PricedBottleCount { get; init; }
    public decimal TotalSpend { get; init; }
    /// Purchase value of the liquid still in usable bottles, pro-rated by fill level.
    public decimal RemainingValue { get; init; }
    public decimal? AverageCostPerDram { get; init; }
    public List<BottleDramCost> DramCosts { get; init; } = new();
    public int TastingCount { get; init; }
    public double? AverageRating { get; init; }
    public List<PreferenceStat> FavoriteRegions { get; init; } = new();
    public List<PreferenceStat> FavoriteTypes { get; init; } = new();
}

/// Personal analytics: cost per dram from the user's collections, and region/type preferences from their own tasting notes.
public class StatsService
{
    /// A dram is the app's default pour (TastingNote.PourAmountMl), about 2 oz.
    public const int DramMl = 60;

    private readonly AppDbContext _context;

    public StatsService(AppDbContext context)
    {
        _context = context;
    }

    public static decimal CostPerDram(decimal purchasePrice, int capacityMl)
        => capacityMl <= 0 ? 0m : Math.Round(purchasePrice * DramMl / capacityMl, 2, MidpointRounding.AwayFromZero);

    public async Task<UserStats> BuildAsync(string userId)
    {
        var collectionIds = await _context.CollectionMembers
            .Where(m => m.UserId == userId)
            .Select(m => m.CollectionId)
            .ToListAsync();

        var bottles = await _context.Bottles
            .AsNoTracking()
            .Where(b => b.CollectionId.HasValue && collectionIds.Contains(b.CollectionId.Value))
            .Select(b => new
            {
                b.Id,
                b.WhiskeyId,
                Brand = b.Whiskey!.Brand,
                Name = b.Whiskey!.Name,
                b.Status,
                b.PurchasePrice,
                b.CapacityMl,
                b.CurrentVolumeMl,
                b.IsInfinityBottle
            })
            .ToListAsync();

        // Infinity bottles are blends of other pours, so a purchase price on them is not meaningful.
        var priced = bottles
            .Where(b => !b.IsInfinityBottle && b.PurchasePrice is > 0 && b.CapacityMl > 0)
            .ToList();

        var dramCosts = priced
            .Select(b => new BottleDramCost(b.Id, b.WhiskeyId, b.Brand, b.Name, b.PurchasePrice!.Value, b.CapacityMl,
                CostPerDram(b.PurchasePrice!.Value, b.CapacityMl)))
            .OrderBy(c => c.CostPerDram)
            .ThenBy(c => c.Brand)
            .ThenBy(c => c.Name)
            .ToList();

        var remainingValue = priced
            .Where(b => b.Status != BottleStatus.Empty && b.CurrentVolumeMl > 0)
            .Sum(b => b.PurchasePrice!.Value * Math.Min(b.CurrentVolumeMl, b.CapacityMl) / b.CapacityMl);

        var notes = await _context.TastingNotes
            .AsNoTracking()
            .Where(n => n.UserId == userId && n.Rating >= 1)
            .Select(n => new { n.Rating, Region = n.Whiskey.Region, Type = n.Whiskey.Type })
            .ToListAsync();

        var regions = Preferences(notes.Select(n => (n.Region, n.Rating)));
        var types = Preferences(notes.Select(n => (n.Type, n.Rating)));

        return new UserStats
        {
            BottleCount = bottles.Count,
            FullCount = bottles.Count(b => b.Status == BottleStatus.Full),
            OpenedCount = bottles.Count(b => b.Status == BottleStatus.Opened),
            EmptyCount = bottles.Count(b => b.Status == BottleStatus.Empty),
            PricedBottleCount = priced.Count,
            TotalSpend = priced.Sum(b => b.PurchasePrice!.Value),
            RemainingValue = Math.Round(remainingValue, 2, MidpointRounding.AwayFromZero),
            AverageCostPerDram = dramCosts.Count == 0 ? null : Math.Round(dramCosts.Average(c => c.CostPerDram), 2, MidpointRounding.AwayFromZero),
            DramCosts = dramCosts,
            TastingCount = notes.Count,
            AverageRating = notes.Count == 0 ? null : Math.Round(notes.Average(n => n.Rating), 2),
            FavoriteRegions = regions,
            FavoriteTypes = types
        };
    }

    /// Groups ratings by label (case-insensitive, blanks skipped), best average first, then most tasted.
    private static List<PreferenceStat> Preferences(IEnumerable<(string Label, int Rating)> ratings) => ratings
        .Where(r => !string.IsNullOrWhiteSpace(r.Label))
        .GroupBy(r => r.Label.Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(g => new PreferenceStat(g.Key, g.Count(), Math.Round(g.Average(r => r.Rating), 2)))
        .OrderByDescending(p => p.AverageRating)
        .ThenByDescending(p => p.TastingCount)
        .ThenBy(p => p.Label)
        .ToList();
}
