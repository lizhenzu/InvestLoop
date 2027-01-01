using MyAsset.Models;
using MyAsset.Services.Home;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class TodayBoardTests
{
    // 2026-10-12 = 월요일, 2026-10-10 = 토요일
    static readonly DateTime MonMorning = new(2026, 10, 12, 8, 30, 0);
    static readonly DateTime MonMarket = new(2026, 10, 12, 10, 24, 0);
    static readonly DateTime MonEvening = new(2026, 10, 12, 18, 0, 0);
    static readonly DateTime Saturday = new(2026, 10, 10, 9, 0, 0);

    static TodayInput Input(DateTime now, IReadOnlyList<Warning>? warnings = null, int openCount = 0, DateTime? pricesAsOf = null,
        CashBalance? cash = null, IReadOnlyList<PendingReview>? reviews = null, RecStatus? rec = null,
        IReadOnlyList<ManualTaskInput>? manual = null, IReadOnlySet<string>? checkedKeys = null)
        => new(now, warnings ?? Array.Empty<Warning>(), openCount, pricesAsOf, cash,
            reviews ?? Array.Empty<PendingReview>(), rec, manual ?? Array.Empty<ManualTaskInput>(),
            checkedKeys ?? new HashSet<string>());

    static CashBalance Cash(DateTime asOf) => new() { AsOfDate = asOf, Amount = 1_000_000 };

    static TodayTask Task(TodayBoard b, string key) => b.All.Single(t => t.Key == key);

    [Theory]
    [InlineData(2026, 10, 12, 8, 59, TodayStage.Pre)]
    [InlineData(2026, 10, 12, 9, 0, TodayStage.Market)]
    [InlineData(2026, 10, 12, 15, 29, TodayStage.Market)]
    [InlineData(2026, 10, 12, 15, 30, TodayStage.Post)]
    [InlineData(2026, 10, 10, 10, 0, TodayStage.Weekend)]
    [InlineData(2026, 10, 11, 10, 0, TodayStage.Weekend)]
    public void CurrentStage_ByTimeAndWeekday(int y, int m, int d, int h, int min, TodayStage expected)
        => Assert.Equal(expected, TodayBoardBuilder.CurrentStage(new DateTime(y, m, d, h, min, 0)));

    [Fact]
    public void BatchSaturday_WeekendIsThisSaturday_WeekdayIsLastSaturday()
    {
        Assert.Equal(new DateTime(2026, 10, 10), TodayBoardBuilder.BatchSaturday(new DateTime(2026, 10, 10)));
        Assert.Equal(new DateTime(2026, 10, 10), TodayBoardBuilder.BatchSaturday(new DateTime(2026, 10, 11)));
        Assert.Equal(new DateTime(2026, 10, 10), TodayBoardBuilder.BatchSaturday(new DateTime(2026, 10, 16)));
    }

    [Fact]
    public void Weekday_HasRoutinesInTheirStages()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, openCount: 3, cash: Cash(MonMorning.Date)));
        Assert.Equal(TodayStage.Pre, Task(b, "routine:prices").Stage);
        Assert.Equal(TodayStage.Pre, Task(b, "routine:cash").Stage);
        Assert.Equal(TodayStage.Market, Task(b, "routine:planfirst").Stage);
        Assert.Equal(TodayStage.Post, Task(b, "routine:fills").Stage);
        Assert.True(Task(b, "routine:cash").AutoDone);
        Assert.False(Task(b, "routine:prices").Done);
        Assert.Equal("refresh", Task(b, "routine:prices").Inline);
    }

    [Fact]
    public void NoHoldings_NoPriceRefreshTask()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, openCount: 0));
        Assert.DoesNotContain(b.All, t => t.Key == "routine:prices");
    }

    [Fact]
    public void PricesRefreshedToday_AutoDone()
    {
        var b = TodayBoardBuilder.Build(Input(MonMarket, openCount: 2, pricesAsOf: MonMorning));
        var t = Task(b, "routine:prices");
        Assert.True(t.Done);
        Assert.True(t.AutoDone);
        Assert.Equal("refresh", t.Inline);   // 갱신한 뒤에도 버튼은 남는다 (다시 받기)
    }

    [Fact]
    public void StaleCash_IsWarnWithInlineForm()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, cash: Cash(MonMorning.Date.AddDays(-8))));
        var t = Task(b, "routine:cash");
        Assert.False(t.Done);
        Assert.Equal(TaskTone.Warn, t.Tone);
        Assert.Equal("cash", t.Inline);
    }

    [Fact]
    public void Warnings_BecomeTasks_RiskFirst()
    {
        var warnings = new[]
        {
            new Warning(WarnLevel.Red, "BelowStop", 12, "예시A: 손절가 아래"),
            new Warning(WarnLevel.Yellow, "Draft", 13, "예시B: 계획이 초안 상태예요"),
            new Warning(WarnLevel.Yellow, "Draft", 14, "예시C: 계획이 초안 상태예요"),
            new Warning(WarnLevel.Info, "WatchPriceHit", null, "예시D 2차 18,500원 도달 (현재 18,350)"),
            new Warning(WarnLevel.Yellow, "StalePrices", null, "가격이 오래된 종목 2개"),
        };
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings));

        var risk = Task(b, "auto:BelowStop:12");
        Assert.Equal(TaskTone.Risk, risk.Tone);
        Assert.Equal(TodayStage.Pre, risk.Stage);
        Assert.Equal(12, risk.Link!.Id);
        Assert.Equal(risk, b.Stages.Single(s => s.Stage == TodayStage.Pre).Tasks[0]);

        Assert.Contains("2종목", Task(b, "auto:Draft").Title);
        Assert.Equal(TodayStage.Market, Task(b, "auto:WatchPriceHit:예시D 2차 18,500원 도달").Stage);
        Assert.DoesNotContain(b.All, t => t.Key.Contains("StalePrices"));
        Assert.Equal(1, b.OpenRiskCount);
    }

    [Fact]
    public void CheckedKey_MarksDone_AndMovesDown()
    {
        var warnings = new[] { new Warning(WarnLevel.Red, "BelowStop", 12, "예시A: 손절가 아래") };
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings, cash: Cash(MonMorning.Date.AddDays(-30)),
            checkedKeys: new HashSet<string> { "auto:BelowStop:12" }));
        var pre = b.Stages.Single(s => s.Stage == TodayStage.Pre).Tasks;
        Assert.True(pre.Last().Done);
        Assert.Equal("routine:cash", pre[0].Key);
        Assert.Equal(0, b.OpenRiskCount);
    }

    [Fact]
    public void Reviews_ListedUpToThree_ThenGrouped()
    {
        var three = Enumerable.Range(1, 3).Select(i => new PendingReview(i, "종목" + i, MonEvening.Date.AddDays(-i))).ToList();
        var b3 = TodayBoardBuilder.Build(Input(MonEvening, reviews: three));
        Assert.Equal(3, b3.All.Count(t => t.Key.StartsWith("auto:review:")));

        var five = Enumerable.Range(1, 5).Select(i => new PendingReview(i, "종목" + i, MonEvening.Date.AddDays(-i))).ToList();
        var b5 = TodayBoardBuilder.Build(Input(MonEvening, reviews: five));
        Assert.Contains("5건", Task(b5, "auto:reviews").Title);
        Assert.DoesNotContain(b5.All, t => t.Key.StartsWith("auto:review:"));
    }

    [Fact]
    public void OldReviews_OutsideWindow_Ignored()
    {
        var old = new[] { new PendingReview(1, "옛종목", MonEvening.Date.AddDays(-20)) };
        var b = TodayBoardBuilder.Build(Input(MonEvening, reviews: old));
        Assert.DoesNotContain(b.All, t => t.Key.StartsWith("auto:review"));
    }

    [Fact]
    public void Saturday_MarketStagesClosed_AutoTasksMoveToWeekend()
    {
        var warnings = new[] { new Warning(WarnLevel.Red, "BelowStop", 12, "예시A: 손절가 아래") };
        var b = TodayBoardBuilder.Build(Input(Saturday, warnings, openCount: 3, rec: new RecStatus(2, Saturday.Date, null)));
        Assert.True(b.IsWeekend);
        Assert.Equal(TodayStage.Weekend, b.Current);
        Assert.All(b.Stages.Where(s => s.Stage != TodayStage.Weekend), s => { Assert.True(s.IsClosed); Assert.Empty(s.Tasks); });
        Assert.Equal(TodayStage.Weekend, Task(b, "auto:BelowStop:12").Stage);
        Assert.Contains("2개", Task(b, "rec:2026-10-10").Title);
        // 주말에 남는 매일 할 일은 예수금과 현재가 갱신(금요일 종가로 북마크 도달 확인)뿐
        Assert.DoesNotContain(b.All, t => t.Key.StartsWith("routine:") && t.Key != "routine:cash" && t.Key != "routine:prices");
        Assert.Equal(TodayStage.Weekend, Task(b, "routine:prices").Stage);
        // 예수금이 없으면 주말에도 입력 할 일이 나온다 (오늘 점검의 "예수금 입력" 경고와 맞춤)
        Assert.Equal(TodayStage.Weekend, Task(b, "routine:cash").Stage);
        Assert.Equal("cash", Task(b, "routine:cash").Inline);
    }

    [Fact]
    public void Saturday_FreshCash_NoCashTask()
    {
        var b = TodayBoardBuilder.Build(Input(Saturday, cash: Cash(Saturday.Date.AddDays(-1))));
        Assert.DoesNotContain(b.All, t => t.Key == "routine:cash");
    }

    [Fact]
    public void ManyBelowStop_GroupedIntoOne()
    {
        var warnings = Enumerable.Range(1, 16)
            .Select(i => new Warning(WarnLevel.Red, "BelowStop", i, $"종목{i}: 손절가 아래"))
            .Append(new Warning(WarnLevel.Red, "OverWeight", 99, "종목99: 비중 30%가 최대 비중 20%를 넘었어요"))
            .ToList();
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings));
        var g = Task(b, "auto:BelowStop:all");
        Assert.Contains("16종목", g.Title);
        Assert.Contains("종목1 · 종목2", g.Sub);
        Assert.Contains("외 10종목", g.Sub);
        Assert.Equal("Index", g.Link!.Action);
        Assert.DoesNotContain(b.All, t => t.Key.StartsWith("auto:BelowStop:") && t.Key != "auto:BelowStop:all");
        // 요약 숫자는 오늘 점검의 "위험 17"과 같고, 할 일 줄은 2개
        Assert.Equal(17, b.OpenRiskCount);
        Assert.Equal(2, b.OpenRiskTaskCount);
    }

    [Fact]
    public void FewBelowStop_ListedEach()
    {
        var warnings = Enumerable.Range(1, 5).Select(i => new Warning(WarnLevel.Red, "BelowStop", i, $"종목{i}: 손절가 아래")).ToList();
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings));
        Assert.Equal(5, b.All.Count(t => t.Key.StartsWith("auto:BelowStop:")));
    }

    [Fact]
    public void Saturday_NoFileYet_Waiting_NotDone()
    {
        var b = TodayBoardBuilder.Build(Input(Saturday, rec: new RecStatus(0, new DateTime(2026, 10, 3), null)));
        var t = Task(b, "rec:2026-10-10");
        Assert.False(t.Done);
        Assert.Contains("대기", t.Sub);
    }

    [Fact]
    public void Saturday_AllHandled_AutoDone()
    {
        var b = TodayBoardBuilder.Build(Input(Saturday, rec: new RecStatus(0, Saturday.Date, null)));
        Assert.True(Task(b, "rec:2026-10-10").AutoDone);
    }

    [Fact]
    public void Weekday_PendingRecs_CarryOverToPost()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, rec: new RecStatus(1, new DateTime(2026, 10, 10), null)));
        Assert.Equal(TodayStage.Post, Task(b, "rec:2026-10-10").Stage);

        var none = TodayBoardBuilder.Build(Input(MonMorning, rec: new RecStatus(0, new DateTime(2026, 10, 10), null)));
        Assert.DoesNotContain(none.All, t => t.Key.StartsWith("rec:"));
    }

    [Fact]
    public void ManualTasks_RepeatRules()
    {
        HomeTask T(int id, string repeat, byte stage = 1, byte? dow = null) => new()
        {
            Id = id, Title = "할 일" + id, Stage = stage, RepeatType = repeat, RepeatDow = dow,
            StartDate = new DateTime(2026, 10, 1), IsActive = true,
        };
        var manual = new[]
        {
            new ManualTaskInput(T(1, HomeTask.RepeatDaily), false),
            new ManualTaskInput(T(2, HomeTask.RepeatWeekly, dow: (byte)DayOfWeek.Monday), false),
            new ManualTaskInput(T(3, HomeTask.RepeatWeekly, dow: (byte)DayOfWeek.Friday), false),
            new ManualTaskInput(T(4, HomeTask.RepeatOnce), false),
            new ManualTaskInput(T(5, HomeTask.RepeatOnce), true),
        };
        var b = TodayBoardBuilder.Build(Input(MonMorning, manual: manual));
        var keys = b.All.Where(t => t.Kind == TaskKind.Manual).Select(t => t.Key).ToList();
        Assert.Equal(new[] { "manual:1", "manual:2", "manual:4" }, keys.OrderBy(k => k));
        Assert.Equal(TodayStage.Market, Task(b, "manual:1").Stage);

        var sat = TodayBoardBuilder.Build(Input(Saturday, manual: manual));
        Assert.Equal(TodayStage.Weekend, Task(sat, "manual:1").Stage);
    }

    [Fact]
    public void Percent_CountsAutoDoneAndChecked()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, openCount: 1, pricesAsOf: MonMorning, cash: Cash(MonMorning.Date),
            checkedKeys: new HashSet<string> { "routine:fills" }));
        // prices·cash 자동 완료 + fills 체크 = 3 / 4 (planfirst 남음)
        Assert.Equal(4, b.Total);
        Assert.Equal(3, b.DoneCount);
        Assert.Equal(75, b.Percent);
    }

    [Theory]
    [InlineData("routine:fills", true)]
    [InlineData("auto:BelowStop:3", true)]
    [InlineData("manual:9", true)]
    [InlineData("rec:2026-10-10", true)]
    [InlineData("anything", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidKey(string? key, bool ok) => Assert.Equal(ok, TodayBoardBuilder.IsValidKey(key));

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("[키움 체결알림 가져오기 2026-10-09]", false)]
    [InlineData("[키움 체결알림 가져오기 2026-10-09] 목표가 도달해서 팜", true)]
    [InlineData("손절 규칙대로 실행", true)]
    public void HasReview_IgnoresImportMarker(string? review, bool expected) => Assert.Equal(expected, TodayBoardBuilder.HasReview(review));

    [Fact]
    public void LongTermPositions_WarningsSkipped()
    {
        var warnings = new[]
        {
            new Warning(WarnLevel.Red, "BelowStop", 1, "삼성전자: 손절가 아래"),
            new Warning(WarnLevel.Yellow, "NearStop", 2, "KODEX 200: 손절가까지 4.1%"),
            new Warning(WarnLevel.Yellow, "Draft", 2, "KODEX 200: 계획이 초안 상태예요"),
            new Warning(WarnLevel.Yellow, "Draft", 3, "예시플랫폼: 계획이 초안 상태예요"),
            new Warning(WarnLevel.Red, "OverWeight", 2, "KODEX 200: 비중 25%"),
        };
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings) with { LongTermPositionIds = new HashSet<int> { 2 } });
        Assert.DoesNotContain(b.All, t => t.Key.EndsWith(":2"));
        Assert.Contains("1종목", Task(b, "auto:Draft").Title);
        Assert.Equal(1, b.OpenRiskCount);
        Assert.Equal(1, b.LongTermCount);
    }

    [Theory]
    [InlineData(2.5, TaskTone.Warn)]
    [InlineData(5.0, TaskTone.Warn)]
    [InlineData(5.1, TaskTone.Risk)]
    public void OverWeight_SoftBand(double pp, TaskTone expected)
    {
        var warnings = new[] { new Warning(WarnLevel.Red, "OverWeight", 7, "예시금속: 비중 22.5%가 최대 비중 20%를 넘었어요") };
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings) with
        {
            OverWeightPp = new Dictionary<int, decimal> { [7] = (decimal)pp },
        });
        var t = Task(b, "auto:OverWeight:7");
        Assert.Equal(expected, t.Tone);
        Assert.Equal(expected == TaskTone.Risk ? 1 : 0, b.OpenRiskCount);
    }

    [Fact]
    public void OverWeight_UnknownAmount_StaysRisk()
    {
        var warnings = new[] { new Warning(WarnLevel.Red, "OverWeight", 7, "x") };
        var b = TodayBoardBuilder.Build(Input(MonMorning, warnings));
        Assert.Equal(TaskTone.Risk, Task(b, "auto:OverWeight:7").Tone);
    }

    [Fact]
    public void BookmarkHit_OneTaskPerStock_InMarketStage_DeepestFirst()
    {
        var hits = new[]
        {
            new BookmarkHit(1, "005930", "삼성전자", 70_000, 68_200, MonMarket, new DateTime(2026, 10, 2)),
            new BookmarkHit(2, "900020", "예시테크", 52_000, 51_900, MonMarket, new DateTime(2026, 9, 28)),
        };
        var b = TodayBoardBuilder.Build(Input(MonMarket) with { BookmarkHits = hits });

        var t = Task(b, "auto:BookmarkHit:1");
        Assert.Equal(TodayStage.Market, t.Stage);
        Assert.Equal(TaskTone.Info, t.Tone);
        Assert.Equal("기회", t.Tag);
        Assert.Contains("삼성전자", t.Title);
        Assert.Contains("68,200원", t.Sub);
        Assert.Contains("(-2.6%)", t.Sub);
        Assert.Equal("Create", t.Link!.Action);
        Assert.True(t.MoreLinks == null || t.MoreLinks.Count == 0);

        // 더 많이 내려간 삼성전자가 먼저 (같은 단계·같은 색 안에서)
        var order = b.Stages.Single(s => s.Stage == TodayStage.Market).Tasks.Where(x => x.Key.StartsWith("auto:BookmarkHit:")).Select(x => x.Key);
        Assert.Equal(new[] { "auto:BookmarkHit:1", "auto:BookmarkHit:2" }, order);
    }

    [Fact]
    public void BookmarkHit_WeekendGoesToWeekendStage_AndCheckable()
    {
        var hits = new[] { new BookmarkHit(3, "000660", "예시반도체", 200_000, 199_000, Saturday, Saturday.Date) };
        var b = TodayBoardBuilder.Build(Input(Saturday, checkedKeys: new HashSet<string> { "auto:BookmarkHit:3" }) with { BookmarkHits = hits });

        var t = Task(b, "auto:BookmarkHit:3");
        Assert.Equal(TodayStage.Weekend, t.Stage);
        Assert.True(t.Done);
        Assert.True(TodayBoardBuilder.IsValidKey(t.Key));
    }

    [Fact]
    public void PriceRefresh_BookmarksOnly_StillShown()
    {
        var b = TodayBoardBuilder.Build(Input(MonMorning, openCount: 0) with { BookmarkCount = 2 });
        var t = Task(b, "routine:prices");
        Assert.Equal(TodayStage.Pre, t.Stage);
        Assert.Contains("북마크 2종목", t.Sub);
        Assert.Equal("refresh", t.Inline);
    }

    [Fact]
    public void PriceRefresh_Weekend_ShownAndDoneWithFridayPrice()
    {
        var notYet = TodayBoardBuilder.Build(Input(Saturday, openCount: 3, pricesAsOf: new DateTime(2026, 10, 8, 15, 30, 0)));
        Assert.Equal(TodayStage.Weekend, Task(notYet, "routine:prices").Stage);
        Assert.False(Task(notYet, "routine:prices").Done);

        // 토요일에 받으면 금요일(10-09) 종가 시각으로 저장된다 → 저절로 체크
        var done = TodayBoardBuilder.Build(Input(Saturday, openCount: 3, pricesAsOf: new DateTime(2026, 10, 9, 15, 30, 0)));
        Assert.True(Task(done, "routine:prices").AutoDone);
    }

    [Fact]
    public void PriceAlertHit_TaskWithPositionLink_ClosestFirst()
    {
        var hits = new[]
        {
            new PriceAlertHit(5, "005930", "삼성전자", 80_000, 2, 81_000, MonMarket, "절반 매도 검토", 12),
            new PriceAlertHit(6, "000660", "예시반도체", 200_000, 3, 200_400, MonMarket, null, null),   // 다 판 종목: 포지션 링크 없음
        };
        var b = TodayBoardBuilder.Build(Input(MonMarket) with { AlertHits = hits });

        var t = Task(b, "auto:PriceAlert:5");
        Assert.Equal(TodayStage.Market, t.Stage);
        Assert.Equal("가격 알림", t.Tag);
        Assert.Contains("80,000원 근처", t.Title);
        Assert.Contains("1.3% 위", t.Sub);
        Assert.Contains("±2%", t.Sub);
        Assert.Contains("절반 매도 검토", t.Sub);
        Assert.Equal(12, t.Link!.Id);
        Assert.Equal("Trades", t.MoreLinks![0].Action);
        Assert.Null(Task(b, "auto:PriceAlert:6").Link);
        Assert.True(TodayBoardBuilder.IsValidKey(t.Key));

        var order = b.Stages.Single(s => s.Stage == TodayStage.Market).Tasks.Where(x => x.Key.StartsWith("auto:PriceAlert:")).Select(x => x.Key);
        Assert.Equal(new[] { "auto:PriceAlert:6", "auto:PriceAlert:5" }, order);   // 0.2% 차이가 1.3%보다 먼저
    }

    [Theory]
    [InlineData(80000, 2, 81600, true)]    // +2% 경계
    [InlineData(80000, 2, 78400, true)]    // −2% 경계
    [InlineData(80000, 2, 81700, false)]
    [InlineData(80000, 2, 0, false)]
    [InlineData(0, 2, 80000, false)]
    public void PriceAlert_IsNear(int alert, int band, int price, bool expected)
        => Assert.Equal(expected, PriceAlert.IsNear(alert, band, price));

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(0, null, false)]
    [InlineData(70000, null, true)]
    [InlineData(70000, 0, false)]
    [InlineData(70000, 21, false)]
    [InlineData(70000, 5, true)]
    public void PriceAlert_Validate(int? price, int? band, bool ok)
        => Assert.Equal(ok, PriceAlert.Validate(price, band) == null);

    [Theory]
    [InlineData(70000, 68200, true)]
    [InlineData(70000, 70000, true)]
    [InlineData(70000, 70100, false)]
    [InlineData(null, 68200, false)]
    [InlineData(70000, null, false)]
    public void StockBookmark_IsReached(int? wait, int? price, bool expected)
        => Assert.Equal(expected, StockBookmark.IsReached(wait, price));
}
