using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public sealed class WatchlistServiceTests : IDisposable
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    readonly SqliteConnection _conn;
    readonly DbContextOptions<AppDbContext> _options;

    public WatchlistServiceTests()
    {
        // 외래키를 실제로 검사하는 SQLite (PositionSyncForeignKeyTests와 같은 방식)
        _conn = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        _conn.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _conn.Dispose();

    AppDbContext NewDb() => new(_options);

    async Task<RegisterResult> Register(string text)
    {
        using var db = NewDb();
        return await new WatchlistService(db).RegisterAsync(text, Now);
    }

    [Fact]
    public void Model_TrancheForeignKey_IsNoAction()
    {
        using var db = NewDb();
        var fk = Assert.Single(db.Model.FindEntityType(typeof(WatchlistTranche))!.GetForeignKeys());

        Assert.Equal(typeof(Watchlist), fk.PrincipalEntityType.ClrType);
        Assert.Equal("FK_WatchlistTranches_Watchlists", fk.GetConstraintName());
        Assert.Equal(DeleteBehavior.NoAction, fk.DeleteBehavior);
    }

    [Fact]
    public async Task Register_ThreeInitialBlocks()
    {
        var result = await Register(WatchlistSamples.InitialBlocks);

        Assert.Equal(3, result.Registered);
        Assert.Empty(result.Skipped);
        Assert.Empty(result.Errors);
        using var db = NewDb();
        var items = await db.Watchlists.Include(w => w.Tranches).OrderBy(w => w.Id).ToListAsync();
        Assert.Equal(new[] { "900010", "900020", "900030" }, items.Select(w => w.StockCode));
        Assert.Equal(new[] { 0, 4, 3 }, items.Select(w => w.Tranches.Count));
        Assert.All(items, w => Assert.Equal(Watchlist.StatusWatching, w.Status));
        Assert.All(items, w => Assert.StartsWith("[관찰목록]", w.RawText));
        Assert.Equal(new DateTime(2026, 10, 7), items[2].BasisDate);
        Assert.Equal((byte)17, items[2].Score);
        Assert.Equal((byte)4, items[2].ScoreBuffett);
    }

    [Fact]
    public async Task Register_DuplicateActive_Skipped_DroppedAllowed()
    {
        await Register(WatchlistSamples.InitialBlocks);

        // 같은 블록을 다시 붙여 넣음 → 미리보기 "이미 있음", 등록 0
        using (var db = NewDb())
        {
            var preview = await new WatchlistService(db).PreviewAsync(WatchlistSamples.InitialBlocks);
            Assert.All(preview, r => Assert.Contains("이미 관찰 목록에 있어요", r.Errors.Single()));
        }
        var again = await Register(WatchlistSamples.InitialBlocks);
        Assert.Equal(0, again.Registered);
        Assert.Equal(new[] { "예시금융", "예시테크", "예시담배" }, again.Skipped);

        // 내림으로 옮긴 종목은 다시 등록할 수 있다
        using (var db = NewDb())
        {
            var woori = await db.Watchlists.SingleAsync(w => w.StockCode == "900010");
            await new WatchlistService(db).DropAsync(woori.Id, "다시 평가", Now);
        }
        var afterDrop = await Register(WatchlistSamples.InitialBlocks);
        Assert.Equal(1, afterDrop.Registered);
        Assert.Equal(2, afterDrop.Skipped.Count);
        using var check = NewDb();
        Assert.Equal(2, await check.Watchlists.CountAsync(w => w.StockCode == "900010"));
    }

    [Fact]
    public async Task Register_SixthWatching_Rejected()
    {
        var five = string.Concat(Enumerable.Range(1, 5).Select(i => WatchlistSamples.Minimal($"10000{i}", $"종목{i}")));
        Assert.Equal(5, (await Register(five)).Registered);

        var sixth = await Register(WatchlistSamples.Minimal("100006", "종목6"));

        Assert.Equal(0, sixth.Registered);
        Assert.Equal("관찰 중인 종목이 5개예요. 하나를 내린 뒤 등록해 주세요.", Assert.Single(sixth.Errors));
        using var db = NewDb();
        Assert.Equal(5, await db.Watchlists.CountAsync());
    }

    [Fact]
    public async Task Link_WithExistingPositions()
    {
        // 예시테크 10/7 85,700 / 예시담배 10/8 177,600 매수 → 최초 변환으로 포지션 + 평균 −10% 초안 손절가
        using (var db = NewDb())
        {
            db.TradeJournals.AddRange(
                new TradeJournal { TradeDate = new DateTime(2026, 10, 7), TradeType = "매수", StockCode = "900020", StockName = "예시테크", Quantity = 1, UnitPrice = 85700, CreatedAt = Now },
                new TradeJournal { TradeDate = new DateTime(2026, 10, 8), TradeType = "매수", StockCode = "900030", StockName = "예시담배", Quantity = 1, UnitPrice = 177600, CreatedAt = Now });
            await db.SaveChangesAsync();
            await new PositionSyncService(db).SyncAllAsync(Now);
        }
        using (var db = NewDb())
        {
            Assert.Equal(77130m, (await db.Positions.SingleAsync(p => p.StockCode == "900020")).StopPrice);
            Assert.Equal(159840m, (await db.Positions.SingleAsync(p => p.StockCode == "900030")).StopPrice);
        }
        await Register(WatchlistSamples.InitialBlocks);

        int linked;
        using (var db = NewDb())
            linked = await new WatchlistService(db).LinkAsync(Now);

        Assert.Equal(2, linked);
        using var check = NewDb();
        var items = await check.Watchlists.Include(w => w.Tranches).ToDictionaryAsync(w => w.StockCode);
        Assert.Equal(Watchlist.StatusWatching, items["900010"].Status);
        Assert.Equal(Watchlist.StatusBought, items["900020"].Status);
        Assert.Equal(14.27m, items["900020"].DeviationPct);
        Assert.Equal(Watchlist.StatusBought, items["900030"].Status);
        Assert.Equal(7.64m, items["900030"].DeviationPct);
        Assert.NotNull(items["900020"].Tranches.Single(t => t.Seq == 1).DoneAt);

        var lino = await check.Positions.SingleAsync(p => p.StockCode == "900020");
        var ktg = await check.Positions.SingleAsync(p => p.StockCode == "900030");
        Assert.Equal(lino.Id, items["900020"].PositionId);
        Assert.Equal(77130m, lino.StopPrice);    // 비싸게 샀으므로 더 엄격한 기존 손절가 유지
        Assert.Equal(159840m, ktg.StopPrice);
        Assert.Equal(10m, lino.MaxWeightPct);
        Assert.Equal(15m, ktg.MaxWeightPct);
        Assert.Equal(Position.PlanDraft, lino.PlanStatus);
        Assert.Equal(1, await check.PositionPlanChanges.CountAsync(c => c.PositionId == lino.Id && c.Field == "계획이탈"));
        Assert.Equal(1, await check.PositionPlanChanges.CountAsync(c => c.PositionId == ktg.Id && c.Field == "계획이탈"));

        // 다시 돌려도 더 연결하지 않는다
        using var again = NewDb();
        Assert.Equal(0, await new WatchlistService(again).LinkAsync(Now));
    }

    [Fact]
    public async Task Warnings_DeviationAndPriceHit_FromDb()
    {
        using (var db = NewDb())
        {
            db.TradeJournals.Add(new TradeJournal { TradeDate = new DateTime(2026, 10, 7), TradeType = "매수", StockCode = "900020", StockName = "예시테크", Quantity = 1, UnitPrice = 85700, CreatedAt = Now });
            await db.SaveChangesAsync();
            await new PositionSyncService(db).SyncAllAsync(Now);
        }
        await Register(WatchlistSamples.InitialBlocks);
        using (var db = NewDb())
        {
            await new WatchlistService(db).LinkAsync(Now);
            // 예시테크 갱신 가격 67,500 (2차 68,000 도달), 우리금융은 가격 없음
            db.PositionPrices.Add(new PositionPrice { StockCode = "900020", Price = 67500, PricedAt = new DateTime(2026, 10, 8, 15, 30, 0), Source = "naver" });
            await db.SaveChangesAsync();
        }

        IReadOnlyList<Warning> warnings;
        using (var db = NewDb())
            warnings = await new WatchlistService(db).WarningsAsync(Now.Date);

        Assert.Equal(new[] { WarnLevel.Yellow, WarnLevel.Info }, warnings.Select(w => w.Level));
        Assert.Equal("예시테크: 1차 계획보다 +14.3% 비싸게 삼 (75,000 → 85,700)", warnings[0].Text);
        Assert.Equal("예시테크 2차 68,000원 도달 (현재 67,500) · 16/25 관찰 (매수 금지), 재평가 필요 · 조건: 당일 10% 이상 상승 시 제외", warnings[1].Text);
    }

    [Fact]
    public async Task Drop_RequiresReason()
    {
        await Register(WatchlistSamples.InitialBlocks);
        using var db = NewDb();
        var service = new WatchlistService(db);
        var woori = await db.Watchlists.SingleAsync(w => w.StockCode == "900010");

        await Assert.ThrowsAsync<ArgumentException>(() => service.DropAsync(woori.Id, "  ", Now));

        await service.DropAsync(woori.Id, "주주환원 축소 발표", Now);
        using var check = NewDb();
        var dropped = await check.Watchlists.SingleAsync(w => w.Id == woori.Id);
        Assert.Equal(Watchlist.StatusDropped, dropped.Status);
        Assert.Equal("주주환원 축소 발표", dropped.CloseReason);
        Assert.Equal(Now, dropped.ClosedAt);
    }

    [Fact]
    public async Task Undo_ClearsDoneMark_AndAllowsMarkingAgain()
    {
        await Register(WatchlistSamples.InitialBlocks);
        int trancheId;
        using (var db = NewDb())
        {
            var lino = await db.Watchlists.Include(w => w.Tranches).SingleAsync(w => w.StockCode == "900020");
            trancheId = lino.Tranches.Single(t => t.Seq == 2).Id;
            await new WatchlistService(db).MarkTrancheDoneAsync(trancheId, Now);   // 실수로 [2차 샀음]
        }

        var later = Now.AddHours(1);
        using (var db = NewDb())
        {
            var r = await new WatchlistService(db).UnmarkTrancheDoneAsync(trancheId, later);
            Assert.True(r.Ok);
            Assert.Equal("2차 샀음 표시를 되돌렸어요.", r.Message);
        }
        using (var check = NewDb())
        {
            var t = await check.WatchlistTranches.SingleAsync(x => x.Id == trancheId);
            Assert.Null(t.DoneAt);
            Assert.Equal(later, (await check.Watchlists.SingleAsync(x => x.Id == t.WatchlistId)).UpdatedAt);
        }

        // 되돌린 뒤 다시 [샀음]으로 표시할 수 있다
        using (var db = NewDb())
            await new WatchlistService(db).MarkTrancheDoneAsync(trancheId, later);
        using (var check2 = NewDb())
            Assert.Equal(later, (await check2.WatchlistTranches.SingleAsync(x => x.Id == trancheId)).DoneAt);
    }

    [Fact]
    public async Task Undo_NotDoneOrMissing_ChangesNothing()
    {
        await Register(WatchlistSamples.InitialBlocks);
        using var db = NewDb();
        var service = new WatchlistService(db);
        var tranche = await db.WatchlistTranches.OrderBy(x => x.Id).FirstAsync();

        var notDone = await service.UnmarkTrancheDoneAsync(tranche.Id, Now);
        Assert.False(notDone.Ok);

        var missing = await service.UnmarkTrancheDoneAsync(99999, Now);
        Assert.False(missing.Ok);
        Assert.Equal("차수를 찾을 수 없어요.", missing.Message);
    }

    [Fact]
    public async Task Undo_FirstTrancheOfLinkedItem_IsRefused_AndStaysDone()
    {
        using (var db = NewDb())
        {
            db.TradeJournals.Add(new TradeJournal { TradeDate = new DateTime(2026, 10, 7), TradeType = "매수", StockCode = "900020", StockName = "예시테크", Quantity = 1, UnitPrice = 85700, CreatedAt = Now });
            await db.SaveChangesAsync();
            await new PositionSyncService(db).SyncAllAsync(Now);
        }
        await Register(WatchlistSamples.InitialBlocks);
        int firstTrancheId;
        using (var db = NewDb())
        {
            await new WatchlistService(db).LinkAsync(Now);   // 실제 매수와 연결 → 1차 자동 표시
            var lino = await db.Watchlists.Include(w => w.Tranches).SingleAsync(w => w.StockCode == "900020");
            Assert.Equal(Watchlist.StatusBought, lino.Status);
            firstTrancheId = lino.Tranches.Single(t => t.Seq == 1).Id;
        }

        using (var db = NewDb())
        {
            var r = await new WatchlistService(db).UnmarkTrancheDoneAsync(firstTrancheId, Now.AddHours(1));
            Assert.False(r.Ok);
            Assert.Equal("1차는 실제 매수 기록과 연결돼 있어서 되돌릴 수 없어요.", r.Message);
        }
        using (var check = NewDb())
            Assert.NotNull((await check.WatchlistTranches.SingleAsync(x => x.Id == firstTrancheId)).DoneAt);
    }
}
