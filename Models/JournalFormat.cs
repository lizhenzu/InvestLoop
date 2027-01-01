using System.Globalization;

namespace MyAsset.Models;

// 매매일지 화면 숫자 표기 (값이 없으면 "–")
public static class JournalFormat
{
    public const string None = "–";

    public static string Won(decimal? v) => v.HasValue ? Math.Round(v.Value, 0, MidpointRounding.AwayFromZero).ToString("N0", CultureInfo.InvariantCulture) : None;

    public static string SignedWon(decimal? v)
    {
        if (!v.HasValue) return None;
        var r = Math.Round(v.Value, 0, MidpointRounding.AwayFromZero);
        return (r > 0 ? "+" : "") + r.ToString("N0", CultureInfo.InvariantCulture);
    }

    public static string Pct(decimal? v) => v.HasValue ? v.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%" : None;

    public static string SignedPct(decimal? v)
    {
        if (!v.HasValue) return None;
        var r = Math.Round(v.Value, 1, MidpointRounding.AwayFromZero);
        return (r > 0 ? "+" : "") + r.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    // 이익 빨강 / 손실 파랑
    public static string Tone(decimal? v) => v > 0 ? "jr-up" : v < 0 ? "jr-down" : "";

    public static string Date(DateTime? d) => d.HasValue ? d.Value.ToString("M/d", CultureInfo.InvariantCulture) : None;

    public static string DateTimeShort(DateTime? d) => d.HasValue ? d.Value.ToString("M/d HH:mm", CultureInfo.InvariantCulture) : None;

    // 가격 기준: 거래일만 ("10/8 종가"). 장 마감(15:30) 전 시각이면 장중 가격이라 "10/8 장중"
    public static string PriceBasis(DateTime? pricedAt)
    {
        if (!pricedAt.HasValue) return None;
        var d = pricedAt.Value;
        return d.ToString("M/d", CultureInfo.InvariantCulture) + (d.TimeOfDay >= new TimeSpan(15, 30, 0) ? " 종가" : " 장중");
    }
}
