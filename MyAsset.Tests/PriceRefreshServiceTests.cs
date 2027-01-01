using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class PriceRefreshServiceTests
{
    static readonly DateTime Now = new(2026, 10, 10, 15, 40, 0);

    readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    AppDbContext NewDb() => new(_options);

    // 정해 둔 가격을 돌려주고, failCodes는 예외를 낸다. 호출된 코드를 기록한다.
    sealed class FakeSource : IPriceSource
    {
        private readonly Dictionary<string, decimal> _prices;
        private readonly HashSet<string> _failCodes;
        public List<string> Calls { get; } = new();
        public string Name => "fake";

        public FakeSource(Dictionary<string, decimal> prices, params string[] failCodes)
        {
            _prices = prices;
            _failCodes = failCodes.ToHashSet();
        }

        // 거래 시각을 주는 출처 흉내 (null이면 거래 시각 없음)
        public DateTime? TradedAt { get; init; }

        public Task<PriceQuote?> GetPriceAsync(string stockCode, CancellationToken ct)
        {
            Calls.Add(stockCode);
            if (_failCodes.Contains(stockCode)) throw new HttpRequestException("시세 조회 실패");
            return Task.FromResult(_prices.TryGetValue(stockCode, out var p) ? new PriceQuote(p, TradedAt) : null);
        }
    }

    void AddPositions(params (string code, string status)[] items)
    {
        using var db = NewDb();
        foreach (var (code, status) in items)
            db.Positions.Add(new Position { StockCode = code, StockName = code, Status = status, PlanStatus = Position.PlanDraft });
        db.SaveChanges();
    }

    async Task<RefreshResult> Refresh(IPriceSource source)
    {
        using var db = NewDb();
        var service = new PriceRefreshService(db, source) { Delay = TimeSpan.Zero };
        return await service.RefreshOpenPositionsAsync(Now, CancellationToken.None);
    }

    [Fact]
    public async Task Refresh_PartialFailure_SavesOthers()
    {
        AddPositions(("A", Position.StatusOpen), ("B", Position.StatusOpen), ("C", Position.StatusOpen), ("D", Position.StatusClosed));
        var source = new FakeSource(new() { ["A"] = 1_000, ["B"] = 2_000, ["C"] = 3_000, ["D"] = 4_000 }, "B");

        var result = await Refresh(source);

        Assert.Equal(2, result.Saved);
        Assert.Equal(new[] { "B" }, result.FailedNames);
        Assert.Empty(result.SkippedNames);
        Assert.DoesNotContain("D", source.Calls);
        using var db = NewDb();
        var prices = await db.PositionPrices.OrderBy(p => p.StockCode).ToListAsync();
        Assert.Equal(new[] { "A", "C" }, prices.Select(p => p.StockCode));
        Assert.All(prices, p => Assert.Equal("fake", p.Source));
        Assert.All(prices, p => Assert.Equal(Now, p.PricedAt));
    }

    [Fact]
    public async Task Refresh_UsesTradedAtWhenGiven()
    {
        AddPositions(("A", Position.StatusOpen));
        var tradedAt = new DateTime(2026, 10, 8, 15, 30, 0);

        await Refresh(new FakeSource(new() { ["A"] = 1_000 }) { TradedAt = tradedAt });

        using var db = NewDb();
        Assert.Equal(tradedAt, (await db.PositionPrices.SingleAsync()).PricedAt);
    }

    [Fact]
    public async Task Refresh_IncludesWatchingStocks()
    {
        AddPositions(("A", Position.StatusOpen));
        using (var db = NewDb())
        {
            db.Watchlists.AddRange(
                new Watchlist { StockCode = "W", StockName = "관찰종목", Status = Watchlist.StatusWatching, RawText = "x" },
                new Watchlist { StockCode = "A", StockName = "A", Status = Watchlist.StatusWatching, RawText = "x" },   // 보유와 겹침 → 한 번만
                new Watchlist { StockCode = "B", StockName = "매수됨종목", Status = Watchlist.StatusBought, RawText = "x" },
                new Watchlist { StockCode = "D", StockName = "내림종목", Status = Watchlist.StatusDropped, RawText = "x" });
            await db.SaveChangesAsync();
        }
        var source = new FakeSource(new() { ["A"] = 1_000, ["W"] = 2_000, ["B"] = 3_000, ["D"] = 4_000 });

        var result = await Refresh(source);

        Assert.Equal(new[] { "A", "W" }, source.Calls.OrderBy(c => c));
        Assert.Equal(2, result.Saved);
    }

    [Fact]
    public async Task Refresh_IncludesBookmarksWithWaitPrice()
    {
        AddPositions(("A", Position.StatusOpen));
        using (var db = NewDb())
        {
            db.StockBookmarks.AddRange(
                new StockBookmark { StockCode = "K", StockName = "북마크종목", WaitPrice = 50_000 },
                new StockBookmark { StockCode = "N", StockName = "가격없음", WaitPrice = null },   // 사고 싶은 가격이 없으면 받지 않음
                new StockBookmark { StockCode = "A", StockName = "A", WaitPrice = 900 });          // 보유와 겹침 → 한 번만
            await db.SaveChangesAsync();
        }
        var source = new FakeSource(new() { ["A"] = 1_000, ["K"] = 48_000, ["N"] = 3_000 });

        var result = await Refresh(source);

        Assert.Equal(new[] { "A", "K" }, source.Calls.OrderBy(c => c));
        Assert.Equal(2, result.Saved);
    }

    [Fact]
    public async Task Refresh_IncludesActivePriceAlerts()
    {
        using (var db = NewDb())
        {
            db.PriceAlerts.AddRange(
                new PriceAlert { StockCode = "P", StockName = "알림종목", AlertPrice = 10_000, IsActive = true },
                new PriceAlert { StockCode = "Q", StockName = "꺼진알림", AlertPrice = 10_000, IsActive = false });
            await db.SaveChangesAsync();
        }
        var source = new FakeSource(new() { ["P"] = 9_900, ["Q"] = 9_900 });

        var result = await Refresh(source);

        Assert.Equal(new[] { "P" }, source.Calls);
        Assert.Equal(1, result.Saved);
    }

    [Fact]
    public async Task Refresh_SkipsTemporaryCodes()
    {
        AddPositions(("X-001", Position.StatusOpen));
        var source = new FakeSource(new() { ["X-001"] = 1_000 });

        var result = await Refresh(source);

        Assert.Equal(new[] { "X-001" }, result.SkippedNames);
        Assert.Empty(source.Calls);
        Assert.Equal(0, result.Saved);
    }

    [Fact]
    public async Task Refresh_UpsertsExistingRow()
    {
        AddPositions(("A", Position.StatusOpen));
        using (var db = NewDb())
        {
            db.PositionPrices.Add(new PositionPrice { StockCode = "A", Price = 900, PricedAt = new DateTime(2026, 10, 1), Source = "old" });
            await db.SaveChangesAsync();
        }

        var result = await Refresh(new FakeSource(new() { ["A"] = 1_200 }));

        Assert.Equal(1, result.Saved);
        using var check = NewDb();
        var price = await check.PositionPrices.SingleAsync();
        Assert.Equal(1_200m, price.Price);
        Assert.Equal(Now, price.PricedAt);
        Assert.Equal("fake", price.Source);
    }
}
