using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class InputRulesTests
{
    [Fact]
    public void Cash_AcceptsZeroUpToBelowOneTrillion()
    {
        Assert.Null(CashRules.Validate(0));
        Assert.Null(CashRules.Validate(12_345_678));
        Assert.Null(CashRules.Validate(999_999_999_999));
    }

    [Fact]
    public void Cash_RejectsNegativeMissingAndOneTrillionOrMore()
    {
        Assert.Equal("예수금은 0원 이상으로 입력해 주세요.", CashRules.Validate(-1));
        Assert.Equal("예수금을 숫자로 입력해 주세요.", CashRules.Validate(null));
        Assert.Equal("예수금은 1조 원 미만으로 입력해 주세요.", CashRules.Validate(1_000_000_000_000));
    }

    [Fact]
    public void PlanFormatErrors_NumberFields_AskForNumbers()
    {
        var errors = PlanRules.FormatErrors(new[] { "Score", "input.StopPrice", "TargetPrice", "MaxWeightPct" });

        Assert.Equal(new[]
        {
            "25점 점수는 숫자로 입력해 주세요.",
            "손절가는 숫자로 입력해 주세요.",
            "목표가는 숫자로 입력해 주세요.",
            "최대 비중은 숫자로 입력해 주세요.",
        }, errors);
    }

    [Fact]
    public void PlanFormatErrors_UnknownOrNone_Empty()
    {
        Assert.Empty(PlanRules.FormatErrors(Array.Empty<string>()));
        Assert.Equal(new[] { "입력값을 확인해 주세요." }, PlanRules.FormatErrors(new[] { "Something" }));
    }
}
