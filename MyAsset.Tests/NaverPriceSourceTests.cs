using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class NaverPriceSourceTests
{
    [Fact]
    public void Parse_Sample_ReturnsPrice()
    {
        // 2026-10-08 장 마감 뒤 받은 삼성전자 응답 (closePrice "263,000")
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "naver_price_sample.json"));

        Assert.Equal(263_000m, NaverPriceSource.Parse(json));
    }

    [Fact]
    public void ParseQuote_Sample_ReadsLocalTradedAt()
    {
        // 샘플의 datas[0].localTradedAt = "2026-10-08T20:00:00+09:00"
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "naver_price_sample.json"));

        var q = NaverPriceSource.ParseQuote(json);

        Assert.NotNull(q);
        Assert.Equal(263_000m, q!.Price);
        Assert.Equal(new DateTime(2026, 10, 8, 20, 0, 0), q.TradedAt);
    }

    [Fact]
    public void ParseQuote_NoTradedAt_ReturnsNullTime()
    {
        var q = NaverPriceSource.ParseQuote("{\"datas\":[{\"closePrice\":\"1,234\"}]}");

        Assert.NotNull(q);
        Assert.Equal(1_234m, q!.Price);
        Assert.Null(q.TradedAt);
    }

    [Fact]
    public void Parse_Garbage_ReturnsNull()
    {
        Assert.Null(NaverPriceSource.Parse("<html>점검 중</html>"));
        Assert.Null(NaverPriceSource.Parse("{}"));
        Assert.Null(NaverPriceSource.Parse("{\"datas\":[]}"));
        Assert.Null(NaverPriceSource.Parse("{\"datas\":[{\"closePrice\":\"-\"}]}"));
    }
}
