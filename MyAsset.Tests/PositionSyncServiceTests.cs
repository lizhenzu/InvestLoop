using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class PositionSyncServiceTests
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    AppDbContext NewDb() => new(_options);

    static DateTime D(int month, int day) => new(2026, month, day);

    void AddFills(params TradeJournal[] fills)
    {
        using var db = NewDb();
        db.TradeJournals.AddRange(fills);
        db.SaveChanges();
    }

    static TradeJournal Buy(string code, DateTime date, int qty, decimal price) => Fill(code, date, "매수", qty, price);
    static TradeJournal Sell(string code, DateTime date, int qty, decimal price) => Fill(code, date, "매도", qty, price);

    static TradeJournal Fill(string code, DateTime date, string type, int qty, decimal price) => new()
    {
        TradeDate = date,
        TradeType = type,
        StockCode = code,
        StockName = code + " 이름",
        Quantity = qty,
        UnitPrice = price,
        CreatedAt = Now,
    };

    async Task<SyncReport> SyncAll()
    {
        using var db = NewDb();
        return await new PositionSyncService(db).SyncAllAsync(Now);
    }

    async Task<SyncReport> SyncUnassigned()
    {
        using var db = NewDb();
        return await new PositionSyncService(db).SyncUnassignedAsync(Now);
    }

    async Task<SyncReport> SyncStocks(params string[] codes)
    {
        using var db = NewDb();
        return await new PositionSyncService(db).SyncStocksAsync(codes, Now);
    }

    [Fact]
    public async Task InitialRun_CreatesLegacyPositions_DraftOnlyForOpen()
    {
        AddFills(
            Buy("A", D(1, 1), 10, 1_000),
            Sell("A", D(1, 5), 10, 1_200),
            Buy("A", D(2, 1), 5, 1_100),
            Buy("B", D(1, 3), 3, 2_000));

        var report = await SyncAll();

        Assert.True(report.InitialRun);
        Assert.Equal(3, report.Created);
        using var db = NewDb();
        var positions = await db.Positions.ToListAsync();
        Assert.Equal(3, positions.Count);
        Assert.All(positions, p => Assert.True(p.IsLegacy));
        Assert.Equal(2, positions.Count(p => p.PlanStatus == Position.PlanDraft));
        var closed = Assert.Single(positions, p => p.Status == Position.StatusClosed);
        Assert.Equal(Position.PlanNone, closed.PlanStatus);
        Assert.Equal(D(1, 5), closed.ClosedAt);
        Assert.Equal(2, await db.PositionPlanChanges.CountAsync());
        Assert.True(await db.TradeJournals.AllAsync(t => t.PositionId != null));
    }

    [Fact]
    public async Task UnassignedFill_JoinsOpenPosition()
    {
        AddFills(Buy("A", D(1, 1), 10, 1_000));
        await SyncAll();
        AddFills(Buy("A", D(1, 7), 5, 1_300));

        var report = await SyncUnassigned();

        Assert.Equal(0, report.Created);
        Assert.False(report.InitialRun);
        using var db = NewDb();
        var position = await db.Positions.SingleAsync();
        Assert.True(await db.TradeJournals.AllAsync(t => t.PositionId == position.Id));
        Assert.Equal(Position.StatusOpen, position.Status);
    }

    [Fact]
    public async Task SellToZero_ClosesPosition()
    {
        AddFills(Buy("A", D(1, 1), 10, 1_000));
        await SyncAll();
        AddFills(Sell("A", D(1, 9), 10, 1_400));

        var report = await SyncStocks("A");

        Assert.Equal(1, report.Closed);
        using var db = NewDb();
        var position = await db.Positions.SingleAsync();
        Assert.Equal(Position.StatusClosed, position.Status);
        Assert.Equal(D(1, 9), position.ClosedAt);
    }

    [Fact]
    public async Task BuyAfterClose_CreatesNewDraftPosition_NotLegacy()
    {
        AddFills(Buy("A", D(1, 1), 10, 1_000), Sell("A", D(1, 5), 10, 1_200));
        await SyncAll();
        AddFills(Buy("A", D(2, 1), 4, 2_345));

        var report = await SyncUnassigned();

        Assert.Equal(1, report.Created);
        using var db = NewDb();
        var fresh = await db.Positions.SingleAsync(p => p.Status == Position.StatusOpen);
        Assert.False(fresh.IsLegacy);
        Assert.Equal(Position.PlanDraft, fresh.PlanStatus);
        Assert.Equal(2_110m, fresh.StopPrice);   // 2,345 x 0.9 = 2,110.5 → 내림
        Assert.Equal(D(2, 1), fresh.OpenedAt);
        Assert.Equal(1, await db.PositionPlanChanges.CountAsync(c => c.PositionId == fresh.Id));
    }

    [Fact]
    public async Task Sync_RemovesPositionsWithoutFills()
    {
        AddFills(Buy("A", D(1, 1), 10, 1_000));
        await SyncAll();
        using (var db = NewDb())
        {
            Assert.Equal(1, await db.PositionPlanChanges.CountAsync());
            db.TradeJournals.RemoveRange(db.TradeJournals);
            await db.SaveChangesAsync();
        }

        var report = await SyncStocks("A");

        Assert.Equal(1, report.Deleted);
        using var check = NewDb();
        Assert.Equal(0, await check.Positions.CountAsync());
        Assert.Equal(0, await check.PositionPlanChanges.CountAsync());
    }

    [Fact]
    public async Task Sync_NeverOverwritesPlan()
    {
        AddFills(Buy("A", D(1, 1), 10, 1_000));
        await SyncAll();
        using (var db = NewDb())
        {
            var p = await db.Positions.SingleAsync();
            p.Thesis = "AI 인프라 수요";
            p.StopPrice = 800;
            p.PlanStatus = Position.PlanConfirmed;
            await db.SaveChangesAsync();
        }
        AddFills(Buy("A", D(1, 8), 10, 2_000));

        await SyncUnassigned();

        using var check = NewDb();
        var position = await check.Positions.SingleAsync();
        Assert.Equal("AI 인프라 수요", position.Thesis);
        Assert.Equal(800m, position.StopPrice);
        Assert.Equal(Position.PlanConfirmed, position.PlanStatus);
        Assert.Equal(1, await check.PositionPlanChanges.CountAsync());
    }
}
