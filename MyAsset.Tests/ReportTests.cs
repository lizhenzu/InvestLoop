using MyAsset.Services.Reports;
using Xunit;

namespace MyAsset.Tests;

public class ReportTests
{
    [Theory]
    [InlineData("2026-11-15_sat_review.md", "토요일 복기")]
    [InlineData("2026-11-15_sun_plan.md", "다음 주 준비")]
    public void 이름_규칙에_맞으면_읽는다(string name, string kind) => Assert.Equal(kind, ReportFile.FromName(name)!.KindName);

    [Theory]
    [InlineData("2026-10-05_sat_review_test.md")]
    [InlineData("../2026-11-15_sat_review.md")]
    [InlineData("2026-11-15_sat_review.md\n")]
    [InlineData("2026-13-40_sat_review.md")]
    [InlineData(".md")]
    public void 그_밖의_이름은_거른다(string name) => Assert.Null(ReportFile.FromName(name));

    [Fact]
    public void 데이터_블록과_본문을_나눈다()
    {
        var d = ReportDocument.Parse("---\r\ntype: sun_plan   # 설명\r\ntitle: \"관망 \\\"유지\\\"\"\r\nitems:\r\n  - { a: 1 }\r\n---\r\n# 본문\r\n");
        Assert.Equal("sun_plan", d.Get("type"));
        Assert.Equal("관망 \"유지\"", d.Get("title"));
        Assert.Null(d.Get("items"));
        Assert.StartsWith("# 본문", d.Body);
    }

    [Fact]
    public void 데이터_블록이_없으면_전부_본문()
    {
        var d = ReportDocument.Parse("# 실패노트\n---\n내용");
        Assert.Empty(d.Meta);
        Assert.Contains("실패노트", d.Body);
    }

    [Fact]
    public void 표는_그리고_스크립트와_위험한_링크는_막는다()
    {
        var html = ReportDocument.Parse("|a|b|\n|-|-|\n|1|2|\n\n<script>x()</script>\n\n[x](javascript:alert(1)) <javascript:alert(2)> [y](https://example.com)").ToHtml();
        Assert.Contains("<table>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("href=\"javascript", html);
        Assert.Contains("href=\"https://example.com\"", html);
    }
}
