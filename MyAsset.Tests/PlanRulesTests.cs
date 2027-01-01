using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class PlanRulesTests
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    static Position Open(decimal? stop = 9_000, decimal? target = 12_000) => new()
    {
        Id = 3,
        StockCode = "000001",
        StockName = "테스트",
        Status = Position.StatusOpen,
        PlanStatus = Position.PlanDraft,
        StopPrice = stop,
        TargetPrice = target,
        MaxWeightPct = 20,
    };

    // 지금 계획을 그대로 담은 입력 (테스트마다 바꿀 값만 고친다)
    static PlanInput Same(Position p) => new()
    {
        Thesis = p.Thesis,
        LynchType = p.LynchType,
        Score = p.Score,
        StopPrice = p.StopPrice,
        TargetPrice = p.TargetPrice,
        MaxWeightPct = p.MaxWeightPct,
        AddCondition = p.AddCondition,
    };

    [Fact]
    public void Draft_StopIsAverageMinus10Percent_FloorWon()
    {
        var p = new Position { Id = 1, Status = Position.StatusOpen, PlanStatus = Position.PlanNone };

        PlanRules.ApplyDraft(p, 29_792m, Now);

        Assert.Equal(26_812m, p.StopPrice);
        Assert.Equal(20m, p.MaxWeightPct);
        Assert.Equal(Position.PlanDraft, p.PlanStatus);
        Assert.Null(p.Thesis);
        Assert.Null(p.TargetPrice);
        Assert.Null(p.LynchType);
        Assert.Null(p.Score);
        Assert.Null(p.AddCondition);

        var change = PlanRules.DraftChange(p, Now);
        Assert.Equal(1, change.PositionId);
        Assert.Equal("PlanStatus", change.Field);
        Assert.Equal(Position.PlanNone, change.OldValue);
        Assert.Equal(Position.PlanDraft, change.NewValue);
    }

    [Fact]
    public void Apply_LoweringStop_RequiresNote()
    {
        var p = Open();
        var input = Same(p);
        input.StopPrice = 8_000;

        var r = PlanRules.Apply(p, input, Now);

        Assert.False(r.Ok);
        Assert.Contains("손절가를 낮추려면 이유를 적어 주세요.", r.Errors);
        Assert.Equal(9_000m, p.StopPrice);
        Assert.Empty(r.Changes);
    }

    [Fact]
    public void Apply_LoweringStop_WithNote_RecordsStopLowered()
    {
        var p = Open();
        var input = Same(p);
        input.StopPrice = 8_000;
        input.Note = "실적 발표까지 지켜본다";

        var r = PlanRules.Apply(p, input, Now);

        Assert.True(r.Ok);
        var c = Assert.Single(r.Changes);
        Assert.Equal("StopPrice", c.Field);
        Assert.True(c.IsStopLowered);
        Assert.Equal("9000", c.OldValue);
        Assert.Equal("8000", c.NewValue);
        Assert.Equal("실적 발표까지 지켜본다", c.Note);
        Assert.Equal(8_000m, p.StopPrice);
    }

    [Fact]
    public void Apply_ClearingStop_RequiresNote_AndCountsAsLowered()
    {
        var p = Open();
        var input = Same(p);
        input.StopPrice = null;

        var noNote = PlanRules.Apply(p, input, Now);
        Assert.False(noNote.Ok);
        Assert.Contains("손절가를 낮추려면 이유를 적어 주세요.", noNote.Errors);
        Assert.Equal(9_000m, p.StopPrice);

        input.Note = "손절 대신 비중으로 관리";
        var withNote = PlanRules.Apply(p, input, Now);
        Assert.True(withNote.Ok);
        var c = Assert.Single(withNote.Changes);
        Assert.Equal("StopPrice", c.Field);
        Assert.True(c.IsStopLowered);
        Assert.Equal("9000", c.OldValue);
        Assert.Null(c.NewValue);
        Assert.Null(p.StopPrice);
    }

    [Fact]
    public void Apply_StopMustBeBelowTarget()
    {
        var p = Open();
        var input = Same(p);
        input.StopPrice = 10_000;
        input.TargetPrice = 9_000;

        var r = PlanRules.Apply(p, input, Now);

        Assert.False(r.Ok);
        Assert.NotEmpty(r.Errors);
    }

    static PlanEditResult WithWeight(decimal weight)
    {
        var p = Open();
        var input = Same(p);
        input.MaxWeightPct = weight;
        return PlanRules.Apply(p, input, Now);
    }

    static PlanEditResult WithScore(byte score)
    {
        var p = Open();
        var input = Same(p);
        input.Score = score;
        return PlanRules.Apply(p, input, Now);
    }

    [Fact]
    public void Apply_MaxWeight_Range()
    {
        Assert.False(WithWeight(0).Ok);
        Assert.False(WithWeight(101).Ok);
        Assert.True(WithWeight(100).Ok);
    }

    [Fact]
    public void Apply_Score_Range()
    {
        Assert.False(WithScore(4).Ok);
        Assert.False(WithScore(26).Ok);
        Assert.True(WithScore(5).Ok);
        Assert.True(WithScore(25).Ok);
    }

    [Fact]
    public void Apply_UnknownLynchType_Error()
    {
        var p = Open();
        var input = Same(p);
        input.LynchType = "테마주";

        var r = PlanRules.Apply(p, input, Now);

        Assert.False(r.Ok);
    }

    [Fact]
    public void Apply_OneChangeRowPerChangedField()
    {
        var p = Open();
        var input = Same(p);
        input.Thesis = "AI 인프라 수요";
        input.TargetPrice = 15_000;

        var r = PlanRules.Apply(p, input, Now);

        Assert.True(r.Ok);
        Assert.Equal(2, r.Changes.Count);
        Assert.Contains(r.Changes, c => c.Field == "Thesis" && c.NewValue == "AI 인프라 수요");
        Assert.Contains(r.Changes, c => c.Field == "TargetPrice" && c.OldValue == "12000" && c.NewValue == "15000");
        Assert.All(r.Changes, c => Assert.False(c.IsStopLowered));
    }

    [Fact]
    public void Apply_ClosedPosition_Rejected()
    {
        var p = Open();
        p.Status = Position.StatusClosed;
        var input = Same(p);
        input.Thesis = "새 논리";

        var r = PlanRules.Apply(p, input, Now);

        Assert.False(r.Ok);
        Assert.Contains("정리된 포지션은 계획을 고칠 수 없어요.", r.Errors);
        Assert.Null(p.Thesis);
    }
}
