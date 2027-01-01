using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class WatchlistGradeTests
{
    [Theory]
    [InlineData(25, "관심")]
    [InlineData(20, "관심")]
    [InlineData(19, "관찰 (매수 금지)")]
    [InlineData(15, "관찰 (매수 금지)")]
    [InlineData(14, "제외 (매수 금지)")]
    public void GradeLabel_FollowsCriteriaBands(int score, string expected)
        => Assert.Equal(expected, WatchlistRules.GradeLabel(score));

    [Theory]
    [InlineData(17, "예시 1차 16,600원 도달 (현재 16,500) · 17/25 관찰 (매수 금지), 재평가 필요")]
    [InlineData(20, "예시 1차 16,600원 도달 (현재 16,500)")]
    public void PriceHitWarning_SaysNotToBuyBelowBuyScore(int score, string expected)
    {
        var w = new Watchlist { StockCode = "000000", StockName = "예시", Score = (byte)score, Status = Watchlist.StatusWatching };
        w.Tranches.Add(new WatchlistTranche { Seq = 1, Price = 16600 });
        var quote = new Quote(16500, new DateTime(2026, 12, 28), PortfolioCalculator.SourceRefresh);

        var warning = Assert.Single(WatchlistRules.Warnings(new[] { (w, (Quote?)quote, (Position?)null) }));

        Assert.Equal(expected, warning.Text);
    }

    [Fact]
    public void StopGapWarnings_FlagsOnlyTranchesCloserThan5Percent()
    {
        var gaps = WatchlistRules.StopGapWarnings(new[] { (1, 16600m), (2, 15900m), (3, 15000m) }, 15440m);

        Assert.Equal(new[]
        {
            "손절 간격 좁음: 2차 15,900원 → 손절가 15,440원 (2.9%)",
            "손절 간격 경고: 3차 15,000원이 손절가 15,440원 이하예요",
        }, gaps);
    }

    [Fact]
    public void StopGapWarnings_Exactly5PercentOrNoStop_IsQuiet()
    {
        Assert.Empty(WatchlistRules.StopGapWarnings(new[] { (1, 10000m) }, 9500m));
        Assert.Empty(WatchlistRules.StopGapWarnings(new[] { (1, 10000m) }, null));
    }
}
