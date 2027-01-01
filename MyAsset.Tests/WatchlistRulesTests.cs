using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class WatchlistRulesTests
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    static DateTime D(int month, int day) => new(2026, month, day);

    // 설계서 3절 예시테크 블록과 같은 값
    static Watchlist Lino() => new()
    {
        Id = 1,
        StockCode = "900020",
        StockName = "예시테크",
        Status = Watchlist.StatusWatching,
        BasisDate = D(10, 2),
        Score = 16,
        LynchType = "고성장",
        Thesis = "반도체 테스트 소켓, 영업이익률 47%, ROE 19~25%",
        StopPrice = 50000,
        StopCondition = "분기 영업이익 전년 동기 대비 감소 시 매도 검토",
        TargetNote = "성장률 둔화 신호 시 재평가",
        MaxWeightPct = 10,
        Tranches = new()
        {
            new() { Id = 11, Seq = 1, Price = 75000, WeightPct = 2.5m, Condition = "당일 10% 이상 상승 시 제외" },
            new() { Id = 12, Seq = 2, Price = 68000, WeightPct = 2.5m, Condition = "당일 10% 이상 상승 시 제외" },
            new() { Id = 13, Seq = 3, Price = 61000, WeightPct = 2.5m, Condition = "3분기 영업이익 전년 대비 증가 확인 후" },
            new() { Id = 14, Seq = 4, Price = 54000, WeightPct = 2.5m, Condition = "3분기 영업이익 전년 대비 증가 확인 후" },
        },
    };

    static Position Pos(int id, DateTime opened, string plan = Position.PlanDraft, string status = Position.StatusOpen) => new()
    {
        Id = id,
        StockCode = "900020",
        StockName = "예시테크",
        OpenedAt = opened,
        Status = status,
        PlanStatus = plan,
        StopPrice = 77130,
        MaxWeightPct = 20,
    };

    static Quote Price(decimal price) => new(price, D(10, 8), PortfolioCalculator.SourceRefresh);

    [Fact]
    public void Link_PicksEarliestOpenedOnOrAfterBasis()
    {
        var picked = WatchlistRules.PickLinkTarget(Lino(), new[] { Pos(3, D(10, 8)), Pos(2, D(10, 7)), Pos(4, D(10, 2)) });

        Assert.Equal(4, picked!.Id);   // 기준일 당일(10/2) 개설도 연결 대상
    }

    [Fact]
    public void Link_PositionOpenedBeforeBasis_NotLinked()
    {
        var picked = WatchlistRules.PickLinkTarget(Lino(), new[] { Pos(2, D(9, 30)), Pos(5, D(10, 7), status: Position.StatusClosed) });

        Assert.Null(picked);
    }

    [Fact]
    public void Deviation_Lino_Is14_27()
    {
        Assert.Equal(14.27m, WatchlistRules.DeviationPct(85700, 75000));
        Assert.Equal(7.64m, WatchlistRules.DeviationPct(177600, 165000));
    }

    [Fact]
    public void Deviation_NoFirstTranche_Null()
    {
        Assert.Null(WatchlistRules.DeviationPct(85700, null));
    }

    [Fact]
    public void ApplyLink_CopiesPlan_KeepsDraft()
    {
        var w = Lino();
        var p = Pos(7, D(10, 7));

        var changes = WatchlistRules.ApplyLink(w, p, 85700, Now);

        Assert.Equal(Watchlist.StatusBought, w.Status);
        Assert.Equal(7, w.PositionId);
        Assert.Equal(85700m, w.FirstBuyPrice);
        Assert.Equal(14.27m, w.DeviationPct);
        Assert.Equal(Now, w.Tranches.Single(t => t.Seq == 1).DoneAt);
        Assert.All(w.Tranches.Where(t => t.Seq > 1), t => Assert.Null(t.DoneAt));

        Assert.Equal(77130m, p.StopPrice);   // 비싸게 산 종목은 더 엄격한 기존 손절가 유지 (ApplyLink_Deviation_KeepsHigherStop)
        Assert.Equal(10m, p.MaxWeightPct);
        Assert.Equal("고성장", p.LynchType);
        Assert.Equal((byte)16, p.Score);
        Assert.Equal(w.Thesis, p.Thesis);
        Assert.StartsWith("2차 68,000", p.AddCondition);
        Assert.Equal(Position.PlanDraft, p.PlanStatus);

        Assert.All(changes, c => Assert.Equal(7, c.PositionId));
        Assert.All(changes.Where(c => c.Field != "계획이탈"), c => Assert.Equal("관찰 목록에서 가져옴", c.Note));
        Assert.All(changes, c => Assert.False(c.IsStopLowered));
        var dev = Assert.Single(changes, c => c.Field == "계획이탈");
        Assert.StartsWith("1차 75,000원 계획, 85,700원 매수 (+14.3%)", dev.Note);
    }

    [Fact]
    public void ApplyLink_Deviation_KeepsHigherStop()
    {
        var w = Lino();
        var p = Pos(7, D(10, 7));   // 초안 손절가 77,130 (평균 85,700 × 0.9)

        var changes = WatchlistRules.ApplyLink(w, p, 85700, Now);

        Assert.Equal(77130m, p.StopPrice);
        Assert.DoesNotContain(changes, c => c.Field == nameof(Position.StopPrice));
        Assert.Equal("1차 75,000원 계획, 85,700원 매수 (+14.3%) · 손절가는 기존 77,130원 유지(추천 50,000원)",
            Assert.Single(changes, c => c.Field == "계획이탈").Note);
    }

    [Fact]
    public void ApplyLink_NoDeviation_UsesRecommendedStop()
    {
        var cheaper = Lino();
        var p1 = Pos(7, D(10, 7));
        var c1 = WatchlistRules.ApplyLink(cheaper, p1, 74000, Now);   // 1차보다 싸게 삼 → 이탈 없음

        Assert.Equal(50000m, p1.StopPrice);
        Assert.Contains(c1, c => c.Field == nameof(Position.StopPrice) && c.OldValue == "77130" && c.NewValue == "50000");

        var noStop = Lino();
        var p2 = Pos(8, D(10, 7));
        p2.StopPrice = null;   // 기존 손절가 없음 → 이탈이 있어도 추천 손절가
        var c2 = WatchlistRules.ApplyLink(noStop, p2, 85700, Now);

        Assert.Equal(50000m, p2.StopPrice);
        Assert.Contains(c2, c => c.Field == nameof(Position.StopPrice) && c.OldValue == null && c.NewValue == "50000");
        Assert.Equal("1차 75,000원 계획, 85,700원 매수 (+14.3%)", Assert.Single(c2, c => c.Field == "계획이탈").Note);
    }

    [Fact]
    public void StopView_BoughtShowsPositionStop_WithRecommendationWhenDifferent()
    {
        var watching = Lino();   // 관찰: 추천값만
        Assert.Equal(new StopView(50000, null), WatchlistRules.StopView(watching, null));

        var bought = Lino();
        var p = Pos(7, D(10, 7));   // 포지션 손절가 77,130
        WatchlistRules.ApplyLink(bought, p, 85700, Now);
        Assert.Equal(new StopView(77130, 50000), WatchlistRules.StopView(bought, p));   // "77,130 (추천 50,000)"

        p.StopPrice = 50000;   // 같으면 하나만
        Assert.Equal(new StopView(50000, null), WatchlistRules.StopView(bought, p));

        p.StopPrice = null;    // 포지션에 손절가가 없으면 추천값만
        Assert.Equal(new StopView(50000, null), WatchlistRules.StopView(bought, p));

        var noRec = Lino();
        noRec.StopPrice = null;
        WatchlistRules.ApplyLink(noRec, Pos(8, D(10, 7)), 85700, Now);
        Assert.Equal(new StopView(77130, null), WatchlistRules.StopView(noRec, Pos(8, D(10, 7))));   // 추천이 없으면 포지션 값만
    }

    [Fact]
    public void Link_ConfirmedPlan_NotOverwritten()
    {
        var w = Lino();
        var p = Pos(7, D(10, 7), plan: Position.PlanConfirmed);

        var changes = WatchlistRules.ApplyLink(w, p, 85700, Now);

        Assert.Equal(77130m, p.StopPrice);
        Assert.Equal(20m, p.MaxWeightPct);
        Assert.Null(p.LynchType);
        Assert.Equal(Position.PlanConfirmed, p.PlanStatus);
        Assert.Equal(Watchlist.StatusBought, w.Status);
        Assert.Equal(7, w.PositionId);
        Assert.Equal("계획이탈", Assert.Single(changes).Field);
    }

    [Fact]
    public void ApplyLink_CheaperThanPlan_NoDeviationRow()
    {
        var w = Lino();
        var changes = WatchlistRules.ApplyLink(w, Pos(7, D(10, 7)), 74000, Now);

        Assert.Equal(-1.33m, w.DeviationPct);
        Assert.DoesNotContain(changes, c => c.Field == "계획이탈");
    }

    [Fact]
    public void AddConditionSummary_TruncatesTo300()
    {
        var lino = WatchlistRules.AddConditionSummary(Lino());
        Assert.StartsWith("2차 68,000 · 3차 61,000(3분기 영업이익 전년 대비 증가 확인 후) · ", lino);
        Assert.EndsWith("손절조건: 분기 영업이익 전년 동기 대비 감소 시 매도 검토", lino);

        var w = Lino();
        w.StopCondition = new string('가', 400);
        var summary = WatchlistRules.AddConditionSummary(w);
        Assert.Equal(300, summary.Length);
        Assert.EndsWith("…", summary);
    }

    [Fact]
    public void DeepestHit_SkipsDoneTranches_PicksDeepest()
    {
        var w = Lino();
        w.Tranches[0].DoneAt = Now;

        var hit = WatchlistRules.DeepestHit(w, Price(60000));

        Assert.Equal((byte)3, hit!.Seq);
        Assert.Null(WatchlistRules.DeepestHit(w, Price(80000)));
    }

    [Fact]
    public void PriceHit_NoPrice_NoWarning()
    {
        Assert.Null(WatchlistRules.DeepestHit(Lino(), null));
        Assert.Empty(WatchlistRules.Warnings(new[] { (Lino(), (Quote?)null, (Position?)null) }));
    }

    [Fact]
    public void Warnings_PriceHit_Info_TextFormat()
    {
        var w = Lino();
        w.Tranches[0].DoneAt = Now;

        var warning = Assert.Single(WatchlistRules.Warnings(new[] { (w, (Quote?)Price(67500), (Position?)null) }));

        Assert.Equal(WarnLevel.Info, warning.Level);
        Assert.Equal("WatchPriceHit", warning.Kind);
        Assert.Equal("예시테크 2차 68,000원 도달 (현재 67,500) · 16/25 관찰 (매수 금지), 재평가 필요 · 조건: 당일 10% 이상 상승 시 제외", warning.Text);
    }

    [Fact]
    public void Warnings_Deviation_Yellow_HiddenWhenConfirmedOrClosed()
    {
        Warning? DevWarning(string plan, string status)
        {
            var w = Lino();
            var p = Pos(7, D(10, 7));
            WatchlistRules.ApplyLink(w, p, 85700, Now);
            p.PlanStatus = plan;
            p.Status = status;
            return WatchlistRules.Warnings(new[] { (w, (Quote?)Price(87800), (Position?)p) }).SingleOrDefault(x => x.Kind == "PlanDeviation");
        }

        var shown = DevWarning(Position.PlanDraft, Position.StatusOpen);
        Assert.NotNull(shown);
        Assert.Equal(WarnLevel.Yellow, shown!.Level);
        Assert.Equal(7, shown.PositionId);
        Assert.Equal("예시테크: 1차 계획보다 +14.3% 비싸게 삼 (75,000 → 85,700)", shown.Text);
        Assert.Null(DevWarning(Position.PlanConfirmed, Position.StatusOpen));
        Assert.Null(DevWarning(Position.PlanDraft, Position.StatusClosed));
    }

    [Fact]
    public void UndoTrancheDone_Watching_AnyDoneTrancheCanBeUndone()
    {
        var w = Lino();
        w.Tranches[0].DoneAt = Now;
        w.Tranches[1].DoneAt = Now;

        Assert.True(WatchlistRules.CanUndoTrancheDone(w, w.Tranches[0]).Ok);   // 아직 연결 전이면 1차도 실수로 눌렀을 수 있다
        var second = WatchlistRules.CanUndoTrancheDone(w, w.Tranches[1]);
        Assert.True(second.Ok);
        Assert.Equal("2차 샀음 표시를 되돌렸어요.", second.Message);
    }

    [Fact]
    public void UndoTrancheDone_NotDone_Refused()
    {
        var r = WatchlistRules.CanUndoTrancheDone(Lino(), Lino().Tranches[2]);

        Assert.False(r.Ok);
        Assert.Equal("3차는 샀음 표시가 없어요.", r.Message);
    }

    [Fact]
    public void UndoTrancheDone_FirstOfLinkedBought_Refused_LaterOnesAllowed()
    {
        var w = Lino();
        WatchlistRules.ApplyLink(w, Pos(7, D(10, 7)), 85700, Now);   // 연결: 관찰 → 매수됨, 1차 자동 표시
        w.Tranches[1].DoneAt = Now;

        var first = WatchlistRules.CanUndoTrancheDone(w, w.Tranches[0]);
        Assert.False(first.Ok);
        Assert.Equal("1차는 실제 매수 기록과 연결돼 있어서 되돌릴 수 없어요.", first.Message);
        Assert.True(WatchlistRules.CanUndoTrancheDone(w, w.Tranches[1]).Ok);
    }

    [Fact]
    public void UndoTrancheDone_Dropped_Refused()
    {
        var w = Lino();
        w.Status = Watchlist.StatusDropped;
        w.Tranches[1].DoneAt = Now;

        var r = WatchlistRules.CanUndoTrancheDone(w, w.Tranches[1]);

        Assert.False(r.Ok);
        Assert.Equal("내린 항목은 바꿀 수 없어요.", r.Message);
    }
}
