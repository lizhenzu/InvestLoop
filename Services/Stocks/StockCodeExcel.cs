using System.Text.RegularExpressions;
using ClosedXML.Excel;
using MyAsset.Models;

namespace MyAsset.Services.Stocks;

public record StockCodeParseResult(IReadOnlyList<StockCode> Items, int Skipped, string? Error);

// 거래소 "전종목 기본정보" 엑셀 읽기. 첫 시트, 첫 줄은 제목
public static class StockCodeExcel
{
    // 이보다 적으면 잘못 고른 파일로 보고 기존 목록을 지우지 않는다 (상장 종목은 2천 개가 넘음)
    public const int MinRows = 1000;

    private static readonly Regex CodePattern = new(@"\A[0-9A-Z]{6}\z");

    public static StockCodeParseResult Parse(Stream stream, DateTime now, int minRows = MinRows)
    {
        try
        {
            using var workbook = new XLWorkbook(stream);
            var ws = workbook.Worksheets.First();
            var columns = ws.Row(1).CellsUsed().ToDictionary(c => c.GetString().Trim(), c => c.Address.ColumnNumber);
            var missing = new[] { "단축코드", "한글 종목약명" }.Where(h => !columns.ContainsKey(h)).ToList();
            if (missing.Count > 0) return Fail($"엑셀 첫 줄에 '{string.Join("', '", missing)}' 칸이 없어요. 전종목 기본정보 파일인지 확인해 주세요.");

            var items = new Dictionary<string, StockCode>();
            int skipped = 0, last = ws.LastRowUsed()?.RowNumber() ?? 1;
            for (int r = 2; r <= last; r++)
            {
                string? Get(string header, int max)
                {
                    if (!columns.TryGetValue(header, out var col)) return null;
                    var v = ws.Cell(r, col).GetString().Trim();
                    return v.Length == 0 ? null : v.Length > max ? v[..max] : v;
                }

                var code = Get("단축코드", 20)?.ToUpperInvariant() ?? "";
                // 숫자 칸으로 저장돼 앞의 0이 빠진 코드
                if (code.Length is > 0 and < 6 && code.All(char.IsAsciiDigit)) code = code.PadLeft(6, '0');
                var name = Get("한글 종목약명", 100);
                if (!CodePattern.IsMatch(code) || name == null || items.ContainsKey(code)) { skipped++; continue; }

                items[code] = new StockCode
                {
                    Code = code,
                    Name = name,
                    StandardCode = Get("표준코드", 20),
                    FullName = Get("한글 종목명", 150),
                    Market = Get("시장구분", 30),
                    Kind = Get("주식종류", 30),
                    UploadedAt = now,
                };
            }

            return items.Count < minRows
                ? Fail($"읽은 종목이 {items.Count:N0}개뿐이에요. 파일이 맞는지 확인해 주세요. 기존 목록은 그대로예요.")
                : new StockCodeParseResult(items.Values.ToList(), skipped, null);
        }
        catch (Exception)
        {
            return Fail("엑셀(.xlsx) 파일을 읽지 못했어요.");
        }
    }

    private static StockCodeParseResult Fail(string error) => new(Array.Empty<StockCode>(), 0, error);
}
