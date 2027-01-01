using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class PortfolioCalculatorTests
{
    static readonly DateTime Today = new(2026, 10, 10);

    static DateTime D(int month, int day) => new(2026, month, day);

    static Position Pos(int id, decimal? stop = null, decimal? maxWeight = 20, string plan = Position.PlanConfirmed) => new()
    {
        Id = id,
        StockCode = $"{id:000000}",
        StockName = $"종목{id}",
        OpenedAt = D(9, 1),
        Status = Position.StatusOpen,
        PlanStatus = plan,
        StopPrice = stop,
        MaxWeightPct = maxWeight,
    };

    // 보유 중인 구간 (실현 없음)
    static Segment OpenSeg(int qty, decimal avg, decimal lastPrice, DateTime lastDate)
        => new(new[] { 1 }, D(9, 1), null, qty, avg, 0, 0, false, null, false,
               Array.Empty<SellResult>(), lastPrice, lastDate);

    // 정리된 구간 (매도 1건, matchedQty = 부족분을 뺀 매도 수량)
    static Segment ClosedSeg(decimal realized, bool shortage = false, DateTime? sellDate = null, int matchedQty = 10)
    {
        var date = sellDate ?? D(9, 20);
        return new(new[] { 1, 2 }, D(9, 1), date, 0, 0, realized, 1_000, shortage, null, false,
                   new[] { new SellResult(2, date, realized, matchedQty) }, 1_000, date);
    }

    // 보유 중이면서 일부 매도한 구간
    static Segment OpenSegWithSells(params decimal[] realized)
        => new(new[] { 1 }, D(9, 1), null, 5, 1_000, realized.Sum(), 1_000, false, null, false,
               realized.Select((r, i) => new SellResult(10 + i, D(9, 10), r, 1)).ToArray(), 1_000, D(9, 10));

    static PositionPrice Price(decimal price, DateTime pricedAt)
        => new() { StockCode = "x", Price = price, PricedAt = pricedAt, Source = "naver" };

    static CashBalance Cash(decimal amount, DateTime? asOf = null)
        => new() { Amount = amount, AsOfDate = asOf ?? Today };

    static IReadOnlyList<HoldingRow> Rows(CashBalance? cash, params (Position p, Segment s, PositionPrice? price, int stopLowered)[] open)
        => PortfolioCalculator.Holdings(open, cash, Today);

    [Fact]
    public void PickPrice_FillNewerThanRefresh_UsesFill()
    {
        var q = PortfolioCalculator.PickPrice(Price(10_000, D(10, 1)), 11_000, D(10, 8));

        Assert.NotNull(q);
        Assert.Equal("체결", q!.Source);
        Assert.Equal(11_000m, q.Price);
        Assert.Equal(D(10, 8), q.AsOf);
    }

    [Fact]
    public void PickPrice_SameDay_UsesRefresh()
    {
        var q = PortfolioCalculator.PickPrice(Price(10_000, D(10, 8).AddHours(15)), 11_000, D(10, 8));

        Assert.NotNull(q);
        Assert.Equal("갱신", q!.Source);
        Assert.Equal(10_000m, q.Price);
    }

    [Fact]
    public void IsStale_FourDays_True_ThreeDays_False()
    {
        Assert.True(PortfolioCalculator.IsStale(D(10, 6), Today));
        Assert.False(PortfolioCalculator.IsStale(D(10, 7).AddHours(18), Today));
    }

    [Fact]
    public void NoCash_WeightUsesStockTotal()
    {
        // 예수금 없음: 비중 분모 = 주식 평가금액 합계 (30,000 + 10,000)
        var rows = Rows(null,
            (Pos(1), OpenSeg(30, 1_000, 1_000, D(10, 8)), null, 0),
            (Pos(2), OpenSeg(10, 1_000, 1_000, D(10, 8)), null, 0));
        var kpis = PortfolioCalculator.Kpis(rows, Array.Empty<Segment>(), null, Today);

        Assert.Equal(75m, rows[0].WeightPct);
        Assert.Equal(25m, rows[1].WeightPct);
        Assert.All(rows, r => Assert.Equal(PortfolioCalculator.WeightBasisStocks, r.WeightBasis));
        Assert.Equal(PortfolioCalculator.WeightBasisStocks, kpis.WeightBasis);
        Assert.Null(kpis.CashPct);
    }

    [Fact]
    public void Warnings_OverMaxWeight_NoCash_StillRed()
    {
        var rows = Rows(null,
            (Pos(1, maxWeight: 20), OpenSeg(30, 1_000, 1_000, D(10, 9)), null, 0),
            (Pos(2, maxWeight: 80), OpenSeg(70, 1_000, 1_000, D(10, 9)), null, 0));

        var w = Assert.Single(PortfolioCalculator.Warnings(rows, null, Today), x => x.Kind == "OverWeight");

        Assert.Equal(WarnLevel.Red, w.Level);
        Assert.Equal(1, w.PositionId);
        Assert.Contains("주식 합계 기준", w.Text);
    }

    [Fact]
    public void NoPrice_ValuedAtAverage()
    {
        // 가격 갱신도 없고 체결가도 없는(0) 종목
        var rows = Rows(Cash(0), (Pos(1), OpenSeg(10, 1_500, 0, D(10, 8)), null, 0));
        var kpis = PortfolioCalculator.Kpis(rows, Array.Empty<Segment>(), Cash(0), Today);

        var row = Assert.Single(rows);
        Assert.Null(row.Quote);
        Assert.Equal(15_000m, row.MarketValue);
        Assert.Equal(1, kpis.NoPriceCount);
    }

    [Fact]
    public void Weight_UsesTotalIncludingCash()
    {
        var cash = Cash(2_000_000);
        var rows = Rows(cash, (Pos(1), OpenSeg(800, 9_000, 10_000, D(10, 8)), null, 0));
        var kpis = PortfolioCalculator.Kpis(rows, Array.Empty<Segment>(), cash, Today);

        Assert.Equal(80m, Assert.Single(rows).WeightPct);
        Assert.Equal(PortfolioCalculator.WeightBasisAccount, rows[0].WeightBasis);
        Assert.Equal(10_000_000m, kpis.TotalValue);
        Assert.Equal(20m, kpis.CashPct);
        Assert.Equal(800_000m, kpis.Unrealized);
    }

    [Fact]
    public void WinRate_BySells_IncludesShortageAndOpenSells()
    {
        var segs = new[]
        {
            ClosedSeg(5_000),
            ClosedSeg(-2_000),
            ClosedSeg(9_000, shortage: true),              // 부족분을 뺀 손익으로 포함
            ClosedSeg(0, shortage: true, matchedQty: 0),   // 보유 없이 판 매도는 대상 아님
            OpenSegWithSells(4_000, -6_000),               // 보유 중 포지션의 매도도 포함
        };

        var kpis = PortfolioCalculator.Kpis(Array.Empty<HoldingRow>(), segs, null, Today);

        Assert.Equal(5, kpis.SellCount);
        Assert.Equal(3, kpis.WinSellCount);
        Assert.Equal(60m, kpis.WinRate);
        Assert.Equal(6_000m / 4_000m, kpis.PayoffRatio);   // 평균 이익 6,000 ÷ 평균 손실 4,000
    }

    [Fact]
    public void WinRate_ZeroRealizedSell_CountsInDenominatorOnly()
    {
        var kpis = PortfolioCalculator.Kpis(Array.Empty<HoldingRow>(), new[] { ClosedSeg(1_000), ClosedSeg(0) }, null, Today);

        Assert.Equal(2, kpis.SellCount);
        Assert.Equal(1, kpis.WinSellCount);
        Assert.Equal(50m, kpis.WinRate);
        Assert.Null(kpis.PayoffRatio);
    }

    [Fact]
    public void PayoffRatio_NullWhenNoLosers()
    {
        var kpis = PortfolioCalculator.Kpis(Array.Empty<HoldingRow>(), new[] { ClosedSeg(3_000) }, null, Today);
        var empty = PortfolioCalculator.Kpis(Array.Empty<HoldingRow>(), Array.Empty<Segment>(), null, Today);

        Assert.Equal(100m, kpis.WinRate);
        Assert.Null(kpis.PayoffRatio);
        Assert.Null(empty.WinRate);
        Assert.Null(empty.PayoffRatio);
    }

    [Fact]
    public void RealizedThisYear_OnlyCurrentYearSells()
    {
        var segs = new[]
        {
            ClosedSeg(4_000, sellDate: new DateTime(2025, 12, 30)),
            ClosedSeg(7_000, sellDate: D(1, 2)),
            ClosedSeg(-1_000, sellDate: D(10, 9)),
        };

        var kpis = PortfolioCalculator.Kpis(Array.Empty<HoldingRow>(), segs, null, Today);

        Assert.Equal(6_000m, kpis.RealizedThisYear);
    }

    [Fact]
    public void Warnings_BelowStop_Red_WithStaleNote()
    {
        // 마지막 체결 10/1(9일 전), 가격 갱신 없음 → 가격 오래됨
        var rows = Rows(Cash(10_000_000), (Pos(1, stop: 9_000), OpenSeg(10, 10_000, 8_500, D(10, 1)), null, 0));

        var w = PortfolioCalculator.Warnings(rows, Cash(10_000_000), Today);

        var red = Assert.Single(w, x => x.Kind == "BelowStop");
        Assert.Equal(WarnLevel.Red, red.Level);
        Assert.Contains("가격 확인 필요", red.Text);
        Assert.Equal(WarnLevel.Red, w[0].Level);
        Assert.Single(w, x => x.Kind == "StalePrices");
    }

    [Fact]
    public void Warnings_StalePrices_GroupedIntoOneLine()
    {
        var cash = Cash(100_000_000);
        var rows = Rows(cash,
            (Pos(1), OpenSeg(10, 10_000, 10_000, D(10, 1)), null, 0),
            (Pos(2), OpenSeg(10, 10_000, 10_000, D(10, 2)), null, 0),
            (Pos(3), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 0));

        var w = PortfolioCalculator.Warnings(rows, cash, Today);

        var stale = Assert.Single(w);
        Assert.Equal(WarnLevel.Yellow, stale.Level);
        Assert.Equal("StalePrices", stale.Kind);
        Assert.Null(stale.PositionId);
        Assert.Equal("가격이 오래된 종목 2개 (현재가 갱신을 눌러 주세요)", stale.Text);

        var freshRows = Rows(cash, (Pos(3), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 0));
        Assert.Empty(PortfolioCalculator.Warnings(freshRows, cash, Today));
    }

    [Fact]
    public void Warnings_NoCash_Yellow()
    {
        var w = Assert.Single(PortfolioCalculator.Warnings(Array.Empty<HoldingRow>(), null, Today));

        Assert.Equal(WarnLevel.Yellow, w.Level);
        Assert.Equal("NoCash", w.Kind);
        Assert.Null(w.PositionId);
        Assert.Equal("예수금을 입력해 주세요 (지금 비중은 주식 합계 기준이에요)", w.Text);
    }

    [Fact]
    public void Warnings_NearStop_Yellow_WithinFivePercent()
    {
        var near = Rows(null, (Pos(1, stop: 9_510), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 0));
        var far = Rows(null, (Pos(1, stop: 9_490), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 0));

        Assert.Equal(4.9m, near[0].ToStopPct);
        var w = Assert.Single(PortfolioCalculator.Warnings(near, null, Today), x => x.Kind == "NearStop");
        Assert.Equal(WarnLevel.Yellow, w.Level);
        Assert.DoesNotContain(PortfolioCalculator.Warnings(far, null, Today), x => x.Kind == "NearStop");
    }

    [Fact]
    public void Warnings_OverMaxWeight_Red()
    {
        var cash = Cash(1_000_000);
        var rows = Rows(cash, (Pos(1, maxWeight: 20), OpenSeg(100, 10_000, 10_000, D(10, 9)), null, 0));

        var w = Assert.Single(PortfolioCalculator.Warnings(rows, cash, Today), x => x.Kind == "OverWeight");

        Assert.Equal(WarnLevel.Red, w.Level);
        Assert.Equal(1, w.PositionId);
    }

    [Fact]
    public void Warnings_DraftPlan_Yellow()
    {
        var rows = Rows(null, (Pos(1, plan: Position.PlanDraft), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 0));

        var w = Assert.Single(PortfolioCalculator.Warnings(rows, null, Today), x => x.Kind == "Draft");

        Assert.Equal(WarnLevel.Yellow, w.Level);
    }

    [Fact]
    public void Warnings_StopLowered_Yellow_ShowsCount()
    {
        var rows = Rows(null, (Pos(1, stop: 5_000), OpenSeg(10, 10_000, 10_000, D(10, 9)), null, 2));

        var w = Assert.Single(PortfolioCalculator.Warnings(rows, null, Today), x => x.Kind == "StopLowered");

        Assert.Equal(WarnLevel.Yellow, w.Level);
        Assert.Contains("손절가 하향 2회", w.Text);
        Assert.Equal(2, rows[0].StopLoweredCount);
    }

    [Fact]
    public void PortfolioWarnings_OrderRedYellowInfo()
    {
        var info = new Warning(WarnLevel.Info, "WatchPriceHit", null, "i1");
        var yellow = new Warning(WarnLevel.Yellow, "Draft", 1, "y1");
        var red = new Warning(WarnLevel.Red, "BelowStop", 2, "r1");
        var yellow2 = new Warning(WarnLevel.Yellow, "PlanDeviation", 3, "y2");

        var merged = PortfolioCalculator.Merge(new[] { info, yellow }, new[] { red, yellow2 });

        Assert.Equal(new[] { "r1", "y1", "y2", "i1" }, merged.Select(w => w.Text));
    }

    [Fact]
    public void Warnings_CashOlderThanSevenDays_Yellow()
    {
        var old = Cash(1_000_000, D(10, 2));
        var fresh = Cash(1_000_000, D(10, 3));

        var w = Assert.Single(PortfolioCalculator.Warnings(Array.Empty<HoldingRow>(), old, Today), x => x.Kind == "CashStale");
        Assert.Equal(WarnLevel.Yellow, w.Level);
        Assert.Null(w.PositionId);
        Assert.Empty(PortfolioCalculator.Warnings(Array.Empty<HoldingRow>(), fresh, Today));
    }
}
