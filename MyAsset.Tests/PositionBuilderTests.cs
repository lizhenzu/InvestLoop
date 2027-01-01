using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class PositionBuilderTests
{
    static DateTime D(int month, int day) => new(2026, month, day);

    static Fill Buy(int id, DateTime date, int qty, decimal price, int? positionId = null)
        => new(id, date, true, qty, price, positionId);

    static Fill Sell(int id, DateTime date, int qty, decimal price, int? positionId = null)
        => new(id, date, false, qty, price, positionId);

    [Fact]
    public void BuyThenSellAll_OneClosedSegment()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 10, 1_000),
            Sell(2, D(1, 5), 10, 1_200),
        });

        var s = Assert.Single(segs);
        Assert.Equal(D(1, 1), s.OpenedAt);
        Assert.Equal(D(1, 5), s.ClosedAt);
        Assert.Equal(2_000m, s.Realized);
        Assert.Equal(10_000m, s.SoldCost);
        Assert.Equal(0, s.HoldQty);
        Assert.False(s.HasShortage);
        Assert.Equal(new[] { 1, 2 }, s.FillIds);
    }

    [Fact]
    public void PartialSell_StaysOpen()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 10, 1_000),
            Sell(2, D(1, 5), 4, 1_500),
        });

        var s = Assert.Single(segs);
        Assert.Null(s.ClosedAt);
        Assert.Equal(6, s.HoldQty);
        Assert.Equal(1_000m, s.AvgPrice);
        Assert.Equal(2_000m, s.Realized);
    }

    [Fact]
    public void SameDaySellThenBuy_OpensSecondSegment()
    {
        var day = D(3, 2);
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, day, 5, 1_000),
            Sell(2, day, 5, 1_100),
            Buy(3, day, 3, 1_050),
        });

        Assert.Equal(2, segs.Count);
        Assert.Equal(day, segs[0].ClosedAt);
        Assert.Equal(new[] { 1, 2 }, segs[0].FillIds);
        Assert.Equal(day, segs[1].OpenedAt);
        Assert.Null(segs[1].ClosedAt);
        Assert.Equal(3, segs[1].HoldQty);
        Assert.Equal(new[] { 3 }, segs[1].FillIds);
    }

    [Fact]
    public void OversellClips_AndFlagsShortage()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 4, 1_000),
            Sell(2, D(1, 5), 10, 1_500),
        });

        var s = Assert.Single(segs);
        Assert.Equal(D(1, 5), s.ClosedAt);
        Assert.True(s.HasShortage);
        Assert.Equal(0, s.HoldQty);
        Assert.Equal(2_000m, s.Realized);
    }

    [Fact]
    public void SellWithNoHolding_ShortageSegment()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Sell(1, D(2, 3), 3, 1_000),
        });

        var s = Assert.Single(segs);
        Assert.Equal(D(2, 3), s.OpenedAt);
        Assert.Equal(D(2, 3), s.ClosedAt);
        Assert.True(s.HasShortage);
        Assert.Equal(0m, s.Realized);
        Assert.Equal(0, s.HoldQty);
    }

    [Fact]
    public void AveragePrice_MovingAverage()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 10, 1_000),
            Buy(2, D(1, 2), 10, 2_000),
            Sell(3, D(1, 3), 5, 3_000),
        });

        var s = Assert.Single(segs);
        Assert.Equal(1_500m, s.AvgPrice);
        Assert.Equal(7_500m, s.Realized);
        Assert.Equal(7_500m, s.SoldCost);
        Assert.Equal(15, s.HoldQty);
        var sell = Assert.Single(s.Sells);
        Assert.Equal(3, sell.FillId);
        Assert.Equal(7_500m, sell.Realized);
    }

    [Fact]
    public void KeepsExistingPositionId()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 10, 1_000, 7),
            Sell(2, D(1, 2), 3, 1_100, 7),
            Buy(3, D(1, 3), 2, 1_200, null),
        });

        var s = Assert.Single(segs);
        Assert.Equal(7, s.ExistingPositionId);
        Assert.False(s.BoundaryConflict);
        Assert.Equal(new[] { 1, 2, 3 }, s.FillIds);
    }

    [Fact]
    public void SplitPositionId_FlagsBoundaryConflict()
    {
        var segs = PositionBuilder.Build(new[]
        {
            Buy(1, D(1, 1), 5, 1_000, 7),
            Sell(2, D(1, 2), 5, 1_100, 7),
            Buy(3, D(1, 3), 3, 1_200, 7),
        });

        Assert.Equal(2, segs.Count);
        Assert.All(segs, s => Assert.True(s.BoundaryConflict));
        Assert.All(segs, s => Assert.Equal(7, s.ExistingPositionId));
    }
}
