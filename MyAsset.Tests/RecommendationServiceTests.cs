using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public sealed class RecommendationServiceTests : IDisposable
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    // 최신 파일: 신규(대기), 리노 10-09(대기), 삼성전자(이미 관찰), 깨진 블록(오류)
    const string WeekFile = """
        # 주간 추천 2026-10-10
        요약: 이번 주 2종목, 반도체 장비 쏠림 주의

        [관찰목록]
        종목: 신규종목 (100001)
        기준일: 2026-10-10
        점수: 16
        1차: 10000 | 5 |
        [끝]

        [관찰목록]
        종목: 예시테크 (900020)
        기준일: 2026-10-09
        점수: 16
        1차: 80000 | 3 |
        [끝]

        [관찰목록]
        종목: 삼성전자 (005930)
        기준일: 2026-10-10
        점수: 15
        [끝]

        [관찰목록]
        종목: 깨진종목
        기준일: 2026-10-10
        점수: 15
        [끝]

        ## 근거 리포트
        이 리포트는 학습용 분석 자료이며 투자 결과를 보장하지 않습니다.
        """;

    // 초기 이관 파일 (같은 날짜, 이름순으로 뒤): 우리금융(처리함), 리노 10-02(대체됨), 예시담배(대기, 보유 중)
    static readonly string InitialFile = "# 주간 추천 2026-10-10 (초기 이관)\n요약: 기존 3종목 이관\n\n" + WatchlistSamples.InitialBlocks;

    sealed class FakeSource : IRecommendationSource
    {
        public RecommendationFeed Feed { get; set; } = new(Array.Empty<RecommendationFile>(), null, null);
        public Task<RecommendationFeed> GetAsync(DateTime today, bool refresh, CancellationToken ct) => Task.FromResult(Feed);
    }

    readonly SqliteConnection _conn;
    readonly DbContextOptions<AppDbContext> _options;
    readonly FakeSource _source = new();

    public RecommendationServiceTests()
    {
        _conn = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        _conn.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();

        _source.Feed = new RecommendationFeed(new[]
        {
            new RecommendationFile("2026-10-10.md", Now.Date, WeekFile),
            new RecommendationFile("2026-10-10-initial.md", Now.Date, InitialFile),
        }, null, Now.Date);
    }

    public void Dispose() => _conn.Dispose();

    AppDbContext NewDb() => new(_options);
    RecommendationService NewService(AppDbContext db) => new(db, _source, new WatchlistService(db));

    // DB 준비: 우리금융(같은 기준일로 이미 등록), 삼성전자(다른 기준일로 관찰 중), 예시담배 보유 포지션
    async Task Seed()
    {
        using var db = NewDb();
        var watch = new WatchlistService(db);
        var woori = WatchlistParser.Parse(WatchlistSamples.InitialBlocks)[0].Watch!;
        await watch.RegisterAsync(woori.RawText, Now);
        await watch.RegisterAsync(WatchlistSamples.Minimal("005930", "삼성전자", "2026-10-01"), Now);
        db.TradeJournals.Add(new TradeJournal { TradeDate = new DateTime(2026, 10, 8), TradeType = "매수", StockCode = "900030", StockName = "예시담배", Quantity = 1, UnitPrice = 177600, CreatedAt = Now });
        await db.SaveChangesAsync();
        await new PositionSyncService(db).SyncAllAsync(Now);
    }

    async Task<RecInbox> Inbox()
    {
        using var db = NewDb();
        return await NewService(db).InboxAsync(Now.Date, refresh: false);
    }

    static RecItem Item(RecInbox inbox, string file, string? code, string? nameForError = null)
        => inbox.Items.Single(i => i.File == file && (code != null ? i.Block.Watch?.StockCode == code : i.Block.Watch == null));

    [Fact]
    public async Task Inbox_Pending_AndHolding()
    {
        await Seed();
        var inbox = await Inbox();

        var fresh = Item(inbox, "2026-10-10.md", "100001");
        Assert.Equal(RecState.Pending, fresh.State);
        Assert.False(fresh.Holding);
        var ktg = Item(inbox, "2026-10-10-initial.md", "900030");
        Assert.Equal(RecState.Pending, ktg.State);
        Assert.True(ktg.Holding);
        Assert.Equal(3, inbox.PendingCount);   // 신규, 리노(10-09), 예시담배
        Assert.Equal(new[] { "100001", "900020", "900030" }, inbox.Pending.Select(i => i.Block.Watch!.StockCode));
    }

    [Fact]
    public async Task Inbox_Done_SameCodeAndBasisDate()
    {
        await Seed();
        Assert.Equal(RecState.Done, Item(await Inbox(), "2026-10-10-initial.md", "900010").State);
    }

    [Fact]
    public async Task Inbox_AlreadyWatching_DifferentBasisDate()
    {
        await Seed();
        Assert.Equal(RecState.AlreadyWatching, Item(await Inbox(), "2026-10-10.md", "005930").State);
    }

    [Fact]
    public async Task Inbox_Replaced_ByNewerFile()
    {
        await Seed();
        var inbox = await Inbox();

        Assert.Equal(RecState.Pending, Item(inbox, "2026-10-10.md", "900020").State);
        Assert.Equal(RecState.Replaced, Item(inbox, "2026-10-10-initial.md", "900020").State);
    }

    [Fact]
    public async Task Inbox_SameDate_HighestNumberPending_OthersReplaced()
    {
        static string File(string basis) => $"# 주간 추천\n요약: x\n\n" + WatchlistSamples.Minimal("100009", "같은종목", basis);
        // 소스가 준 순서와 상관없이 -3 이 최신
        _source.Feed = new RecommendationFeed(new[]
        {
            new RecommendationFile("2026-10-10-2.md", Now.Date, File("2026-10-08")),
            new RecommendationFile("2026-10-10-initial.md", Now.Date, File("2026-10-07")),
            new RecommendationFile("2026-10-10-3.md", Now.Date, File("2026-10-09")),
        }, null, Now.Date);

        var inbox = await Inbox();

        Assert.Equal(RecState.Pending, Item(inbox, "2026-10-10-3.md", "100009").State);
        Assert.Equal(RecState.Replaced, Item(inbox, "2026-10-10-2.md", "100009").State);
        Assert.Equal(RecState.Replaced, Item(inbox, "2026-10-10-initial.md", "100009").State);
        Assert.Equal(new[] { "2026-10-10-3.md", "2026-10-10-2.md", "2026-10-10-initial.md" }, inbox.Items.Select(i => i.File));
    }

    [Fact]
    public async Task Inbox_FileWithoutBlocks_ListedAsEmptyWithSummary()
    {
        _source.Feed = new RecommendationFeed(new[]
        {
            new RecommendationFile("2026-10-10-3.md", Now.Date, "# 주간 추천 2026-10-10\n요약: 이번 주 15점 이상 종목 없음\n\n## 근거 리포트\n…"),
            new RecommendationFile("2026-10-10.md", Now.Date, WeekFile),
        }, null, Now.Date);

        var inbox = await Inbox();

        var empty = Assert.Single(inbox.EmptyFiles);
        Assert.Equal("2026-10-10-3.md", empty.File.Name);
        Assert.Equal("이번 주 15점 이상 종목 없음", empty.Summary);
        Assert.DoesNotContain(inbox.Items, i => i.File == "2026-10-10-3.md");
    }

    [Fact]
    public async Task Inbox_Error_AndSummary()
    {
        var inbox = await Inbox();

        var broken = Item(inbox, "2026-10-10.md", null);
        Assert.Equal(RecState.Error, broken.State);
        Assert.NotNull(broken.Note);
        Assert.Equal("이번 주 2종목, 반도체 장비 쏠림 주의", Item(inbox, "2026-10-10.md", "100001").Summary);
        Assert.Equal("기존 3종목 이관", Item(inbox, "2026-10-10-initial.md", "900010").Summary);
        Assert.Equal(Now.Date, inbox.LastDate);
    }

    [Fact]
    public async Task Inbox_SourceError_Passed()
    {
        _source.Feed = new RecommendationFeed(Array.Empty<RecommendationFile>(), GitHubRecommendationSource.NoTokenError, null);

        var inbox = await Inbox();

        Assert.Equal(GitHubRecommendationSource.NoTokenError, inbox.Error);
        Assert.Empty(inbox.Items);
        Assert.Equal(0, inbox.PendingCount);
    }

    [Fact]
    public async Task PendingCount_ForTodayCheck_ZeroOnError()
    {
        await Seed();
        using (var db = NewDb())
            Assert.Equal(3, await NewService(db).PendingCountAsync(Now.Date));

        _source.Feed = new RecommendationFeed(Array.Empty<RecommendationFile>(), GitHubRecommendationSource.AuthError, null);
        using (var db = NewDb())
            Assert.Equal(0, await NewService(db).PendingCountAsync(Now.Date));
    }

    [Fact]
    public async Task Accept_ThenDone()
    {
        await Seed();
        using (var db = NewDb())
        {
            var r = await NewService(db).AcceptAsync("2026-10-10.md", "100001", Now);
            Assert.True(r.Ok, r.Message);
        }

        Assert.Equal(RecState.Done, Item(await Inbox(), "2026-10-10.md", "100001").State);
        using var check = NewDb();
        Assert.Equal(Watchlist.StatusWatching, (await check.Watchlists.SingleAsync(w => w.StockCode == "100001")).Status);
    }

    [Fact]
    public async Task Accept_HoldingStock_LinksAsBought()
    {
        await Seed();
        using (var db = NewDb())
        {
            var r = await NewService(db).AcceptAsync("2026-10-10-initial.md", "900030", Now);
            Assert.True(r.Ok, r.Message);
            Assert.Contains("매수됨", r.Message);
        }

        using var check = NewDb();
        var ktg = await check.Watchlists.SingleAsync(w => w.StockCode == "900030");
        Assert.Equal(Watchlist.StatusBought, ktg.Status);
        Assert.Equal(7.64m, ktg.DeviationPct);
    }

    [Fact]
    public async Task Accept_NotPending_OrMissing_Refused()
    {
        await Seed();
        using var db = NewDb();
        var service = NewService(db);

        var done = await service.AcceptAsync("2026-10-10-initial.md", "900010", Now);
        var missing = await service.AcceptAsync("2026-10-10.md", "999999", Now);

        Assert.False(done.Ok);
        Assert.False(missing.Ok);
        Assert.Equal("추천을 찾지 못했어요", missing.Message);
    }

    [Fact]
    public async Task Accept_LimitReached_NotRegistered()
    {
        await Seed();   // 관찰 2개 (우리금융, 삼성전자)
        using (var db = NewDb())
            await new WatchlistService(db).RegisterAsync(string.Concat(Enumerable.Range(1, 3).Select(i => WatchlistSamples.Minimal($"20000{i}", $"채움{i}"))), Now);

        using var db2 = NewDb();
        var r = await NewService(db2).AcceptAsync("2026-10-10.md", "100001", Now);

        Assert.False(r.Ok);
        Assert.Contains(WatchlistService.LimitMessage, r.Message);
        Assert.False(await db2.Watchlists.AnyAsync(w => w.StockCode == "100001"));
    }

    [Fact]
    public async Task Hold_ThenDone_NotCountedInLimit()
    {
        await Seed();
        using (var db = NewDb())
            await new WatchlistService(db).RegisterAsync(string.Concat(Enumerable.Range(1, 3).Select(i => WatchlistSamples.Minimal($"20000{i}", $"채움{i}"))), Now);   // 관찰 5개

        using (var db = NewDb())
        {
            var r = await NewService(db).HoldAsync("2026-10-10.md", "100001", "리허설", Now);
            Assert.True(r.Ok, r.Message);
        }

        Assert.Equal(RecState.Done, Item(await Inbox(), "2026-10-10.md", "100001").State);
        using var check = NewDb();
        var held = await check.Watchlists.SingleAsync(w => w.StockCode == "100001");
        Assert.Equal(Watchlist.StatusDropped, held.Status);
        Assert.Equal("추천 보류: 리허설", held.CloseReason);
        Assert.Equal(Now, held.ClosedAt);
        Assert.Equal(5, await check.Watchlists.CountAsync(w => w.Status == Watchlist.StatusWatching));
    }

    [Fact]
    public async Task Hold_ReasonValidation()
    {
        await Seed();
        using var db = NewDb();
        var service = NewService(db);

        var empty = await service.HoldAsync("2026-10-10.md", "100001", "   ", Now);
        var tooLong = await service.HoldAsync("2026-10-10.md", "100001", new string('가', 201), Now);

        Assert.False(empty.Ok);
        Assert.Equal("보류 사유를 적어 주세요.", empty.Message);
        Assert.False(tooLong.Ok);
        Assert.Equal("보류 사유는 200자 이내로 적어 주세요.", tooLong.Message);
        Assert.False(await db.Watchlists.AnyAsync(w => w.StockCode == "100001"));
    }
}
