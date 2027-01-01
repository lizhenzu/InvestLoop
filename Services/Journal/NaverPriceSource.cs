using System.Globalization;
using System.Text.Json;

namespace MyAsset.Services.Journal;

// 네이버 금융 실시간 시세 (비공식). 응답 datas[0].closePrice = "263,000" 처럼 쉼표 있는 문자열,
// datas[0].localTradedAt = "2026-10-08T15:30:00+09:00" (그 가격의 거래 시각)
public class NaverPriceSource : IPriceSource
{
    private const string UrlFormat = "https://polling.finance.naver.com/api/realtime/domestic/stock/{0}";
    private static readonly TimeSpan Korea = TimeSpan.FromHours(9);

    private readonly HttpClient _http;

    public NaverPriceSource(HttpClient http)
    {
        _http = http;
    }

    public string Name => "naver";

    public async Task<PriceQuote?> GetPriceAsync(string stockCode, CancellationToken ct)
    {
        var url = string.Format(UrlFormat, Uri.EscapeDataString(stockCode.Trim()));
        using var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        return ParseQuote(await response.Content.ReadAsStringAsync(ct));
    }

    // 응답 → 현재가. 형식이 다르거나 값이 없으면 null
    public static decimal? Parse(string json) => ParseQuote(json)?.Price;

    // 응답 → 현재가 + 거래 시각(한국 시간). 거래 시각 필드가 없거나 읽을 수 없으면 TradedAt = null
    public static PriceQuote? ParseQuote(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("datas", out var datas)
                || datas.ValueKind != JsonValueKind.Array || datas.GetArrayLength() == 0
                || !datas[0].TryGetProperty("closePrice", out var close))
                return null;

            decimal? price = close.ValueKind switch
            {
                JsonValueKind.Number => close.GetDecimal(),
                JsonValueKind.String when decimal.TryParse(close.GetString()?.Replace(",", ""),
                    NumberStyles.Number, CultureInfo.InvariantCulture, out var v) => v,
                _ => null,
            };
            if (price is not > 0) return null;

            DateTime? tradedAt = null;
            if (datas[0].TryGetProperty("localTradedAt", out var at) && at.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                tradedAt = dto.ToOffset(Korea).DateTime;

            return new PriceQuote(price.Value, tradedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
