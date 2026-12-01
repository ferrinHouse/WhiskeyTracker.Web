using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WhiskeyTracker.Web.Data;
using WhiskeyTracker.Web.Services;
using Xunit;

namespace WhiskeyTracker.Tests;

public class StatsServiceTests : TestBase
{
    private const string Me = "user-me";
    private const string Other = "user-other";

    private static async Task<(Collection mine, Collection theirs)> SeedCollectionsAsync(AppDbContext context)
    {
        var mine = new Collection { Name = "Mine" };
        var theirs = new Collection { Name = "Theirs" };
        context.Collections.AddRange(mine, theirs);
        await context.SaveChangesAsync();
        context.CollectionMembers.Add(new CollectionMember { CollectionId = mine.Id, UserId = Me, Role = CollectionRole.Owner });
        context.CollectionMembers.Add(new CollectionMember { CollectionId = theirs.Id, UserId = Other, Role = CollectionRole.Owner });
        await context.SaveChangesAsync();
        return (mine, theirs);
    }

    [Theory]
    [InlineData(75, 750, 6.00)]
    [InlineData(50, 700, 4.29)]
    [InlineData(100, 0, 0)]
    public void CostPerDram_ProRatesPriceBySixtyMlPour(decimal price, int capacity, decimal expected)
    {
        Assert.Equal(expected, StatsService.CostPerDram(price, capacity));
    }

    [Fact]
    public async Task Build_CountsOnlyBottlesInMyCollections_AndSkipsUnpricedAndInfinity()
    {
        using var context = GetInMemoryContext();
        var (mine, theirs) = await SeedCollectionsAsync(context);
        var w = new Whiskey { Name = "12", Brand = "Alpha", Distillery = "A" };
        context.Whiskies.Add(w);
        context.Bottles.AddRange(
            new Bottle { Whiskey = w, CollectionId = mine.Id, PurchasePrice = 75m, CapacityMl = 750, CurrentVolumeMl = 375, Status = BottleStatus.Opened },
            new Bottle { Whiskey = w, CollectionId = mine.Id, PurchasePrice = 30m, CapacityMl = 750, CurrentVolumeMl = 0, Status = BottleStatus.Empty },
            new Bottle { Whiskey = w, CollectionId = mine.Id, PurchasePrice = null, Status = BottleStatus.Full },
            new Bottle { Whiskey = w, CollectionId = mine.Id, PurchasePrice = 500m, IsInfinityBottle = true, Status = BottleStatus.Opened },
            new Bottle { Whiskey = w, CollectionId = theirs.Id, PurchasePrice = 999m, Status = BottleStatus.Full });
        await context.SaveChangesAsync();

        var stats = await new StatsService(context).BuildAsync(Me);

        Assert.Equal(4, stats.BottleCount);
        Assert.Equal(1, stats.FullCount);
        Assert.Equal(2, stats.OpenedCount);
        Assert.Equal(1, stats.EmptyCount);
        Assert.Equal(2, stats.PricedBottleCount);
        Assert.Equal(105m, stats.TotalSpend);
        Assert.Equal(37.50m, stats.RemainingValue); // half of the $75 bottle; the empty one counts for nothing
        Assert.Equal(4.20m, stats.AverageCostPerDram); // (6.00 + 2.40) / 2
        Assert.Equal(new[] { 2.40m, 6.00m }, stats.DramCosts.Select(c => c.CostPerDram));
    }

    [Fact]
    public async Task Build_RanksRegionsAndTypesFromMyRatingsOnly()
    {
        using var context = GetInMemoryContext();
        await SeedCollectionsAsync(context);
        var islay = new Whiskey { Name = "Peat", Brand = "B", Distillery = "B", Region = "Islay", Type = "Single Malt" };
        var islayLower = new Whiskey { Name = "Smoke", Brand = "C", Distillery = "C", Region = " islay ", Type = "Single Malt" };
        var kentucky = new Whiskey { Name = "Corn", Brand = "D", Distillery = "D", Region = "Kentucky", Type = "Bourbon" };
        var blank = new Whiskey { Name = "Mystery", Brand = "E", Distillery = "E", Region = "", Type = "" };
        context.Whiskies.AddRange(islay, islayLower, kentucky, blank);
        var session = new TastingSession { UserId = Me, Title = "S" };
        context.TastingSessions.Add(session);
        context.TastingNotes.AddRange(
            new TastingNote { TastingSession = session, Whiskey = islay, UserId = Me, Rating = 5 },
            new TastingNote { TastingSession = session, Whiskey = islayLower, UserId = Me, Rating = 4 },
            new TastingNote { TastingSession = session, Whiskey = kentucky, UserId = Me, Rating = 3 },
            new TastingNote { TastingSession = session, Whiskey = blank, UserId = Me, Rating = 1 },
            new TastingNote { TastingSession = session, Whiskey = kentucky, UserId = Other, Rating = 5 },
            new TastingNote { TastingSession = session, Whiskey = kentucky, UserId = Me, Rating = 0 });
        await context.SaveChangesAsync();

        var stats = await new StatsService(context).BuildAsync(Me);

        Assert.Equal(4, stats.TastingCount);
        Assert.Equal(3.25, stats.AverageRating);
        Assert.Equal(2, stats.FavoriteRegions.Count);
        Assert.Equal(("Islay", 2, 4.5), (stats.FavoriteRegions[0].Label, stats.FavoriteRegions[0].TastingCount, stats.FavoriteRegions[0].AverageRating));
        Assert.Equal(("Kentucky", 1, 3.0), (stats.FavoriteRegions[1].Label, stats.FavoriteRegions[1].TastingCount, stats.FavoriteRegions[1].AverageRating));
        Assert.Equal(new[] { "Single Malt", "Bourbon" }, stats.FavoriteTypes.Select(t => t.Label));
    }

    [Fact]
    public async Task Build_ReturnsEmptyStats_ForNewUser()
    {
        using var context = GetInMemoryContext();

        var stats = await new StatsService(context).BuildAsync("nobody");

        Assert.Equal(0, stats.BottleCount);
        Assert.Null(stats.AverageCostPerDram);
        Assert.Null(stats.AverageRating);
        Assert.Empty(stats.FavoriteRegions);
    }

    [Fact]
    public async Task StatsPage_LoadsStatsForSignedInUser()
    {
        using var context = GetInMemoryContext();
        var (mine, _) = await SeedCollectionsAsync(context);
        context.Bottles.Add(new Bottle { Whiskey = new Whiskey { Name = "X", Brand = "Y", Distillery = "Z" }, CollectionId = mine.Id, PurchasePrice = 60m });
        await context.SaveChangesAsync();

        var page = new WhiskeyTracker.Web.Pages.Stats.IndexModel(new StatsService(context));
        SetMockUser(page, Me);

        var result = await page.OnGetAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(1, page.Stats.BottleCount);
        Assert.Equal(4.80m, page.Stats.AverageCostPerDram);
    }

    [Fact]
    public async Task StatsPage_ChallengesAnonymousUser()
    {
        using var context = GetInMemoryContext();
        var page = new WhiskeyTracker.Web.Pages.Stats.IndexModel(new StatsService(context));
        page.PageContext = new PageContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        var result = await page.OnGetAsync();

        Assert.IsType<ChallengeResult>(result);
    }
}
