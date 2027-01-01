using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class FillGroupTests
{
    static int _id;

    static TradeJournal Fill(DateTime date, string type, int qty, decimal price) => new()
    {
        Id = ++_id,
        TradeDate = date,
        TradeType = type,
        StockCode = "000001",
        StockName = "테스트",
        Quantity = qty,
        UnitPrice = price,
    };

    [Fact]
    public void SameDaySameSide_Merged()
    {
        var day = new DateTime(2026, 10, 8);
        var fills = new[] { 5_990m, 5_940m, 5_940m, 5_900m, 5_870m }.Select(p => Fill(day, "매수", 1, p)).ToList();

        var groups = FillGrouping.Group(fills);

        var g = Assert.Single(groups);
        Assert.Equal(day, g.Date);
        Assert.True(g.IsBuy);
        Assert.Equal(5, g.Count);
        Assert.Equal(5, g.Qty);
        Assert.Equal(5_928m, g.AvgPrice);
        Assert.Equal(fills.Select(f => f.Id), g.Fills.Select(f => f.Id));
    }

    [Fact]
    public void SameDayBuyThenSell_TwoGroups()
    {
        var day = new DateTime(2026, 10, 8);
        var fills = new[]
        {
            Fill(day, "매수", 3, 1_000),
            Fill(day, "매수", 1, 1_400),
            Fill(day, "매도", 2, 1_500),
        };

        var groups = FillGrouping.Group(fills);

        Assert.Equal(2, groups.Count);
        Assert.True(groups[0].IsBuy);
        Assert.Equal(2, groups[0].Count);
        Assert.Equal(4, groups[0].Qty);
        Assert.Equal(1_100m, groups[0].AvgPrice);
        Assert.False(groups[1].IsBuy);
        Assert.Equal(2, groups[1].Qty);
        Assert.Equal(1_500m, groups[1].AvgPrice);
    }
}
