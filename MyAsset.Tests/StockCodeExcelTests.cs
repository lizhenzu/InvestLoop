using ClosedXML.Excel;
using MyAsset.Services.Stocks;
using Xunit;

namespace MyAsset.Tests;

public class StockCodeExcelTests
{
    static MemoryStream Book(params string[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("s");
        for (int r = 0; r < rows.Length; r++)
            for (int c = 0; c < rows[r].Length; c++)
                ws.Cell(r + 1, c + 1).SetValue(rows[r][c]);
        var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        return ms;
    }

    static readonly string[] Header = { "표준코드", "단축코드", "한글 종목약명", "시장구분" };

    [Fact]
    public void 코드와_이름을_읽고_잘못된_줄은_건너뛴다()
    {
        var r = StockCodeExcel.Parse(Book(Header,
            new[] { "KR1", "005930", "삼성전자", "KOSPI" },
            new[] { "KR2", "0001a0", "예시", "KOSDAQ" },
            new[] { "KR3", "660", "앞자리", "KOSPI" },
            new[] { "KR4", "005930", "중복", "KOSPI" },
            new[] { "KR5", "12 456", "공백", "KOSPI" }), DateTime.Today, minRows: 1);

        Assert.Null(r.Error);
        Assert.Equal(new[] { "005930", "0001A0", "000660" }, r.Items.Select(i => i.Code));
        Assert.Equal(2, r.Skipped);
        Assert.Equal("삼성전자", r.Items[0].Name);
    }

    [Fact]
    public void 제목_칸이_없으면_거절() =>
        Assert.Contains("단축코드", StockCodeExcel.Parse(Book(new[] { "a" }, new[] { "1" }), DateTime.Today, 1).Error);

    [Fact]
    public void 종목이_너무_적으면_거절() =>
        Assert.NotNull(StockCodeExcel.Parse(Book(Header, new[] { "KR1", "005930", "삼성전자", "KOSPI" }), DateTime.Today).Error);

    [Fact]
    public void 엑셀이_아니면_거절() =>
        Assert.NotNull(StockCodeExcel.Parse(new MemoryStream(new byte[] { 1, 2, 3 }), DateTime.Today).Error);
}
