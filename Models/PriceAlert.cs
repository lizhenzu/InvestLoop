namespace MyAsset.Models;

// 가격 알림: 매수한 종목에 "이 가격 근처에 오면 알려 줘"를 걸어 둔다.
// 포지션이 아니라 종목코드에 걸어서, 같은 종목을 다시 사도 알림이 이어진다.
// 현재가가 알림 가격 ± 범위(%) 안에 들어오면 홈 "오늘 할 일"에 나온다.
public class PriceAlert
{
    public const decimal DefaultBandPct = 2m;
    public const decimal MaxBandPct = 20m;
    public const int MaxPerStock = 10;
    public const int MemoMax = 200;

    public int Id { get; set; }
    public string StockCode { get; set; } = "";
    public string StockName { get; set; } = "";
    public decimal AlertPrice { get; set; }
    public decimal BandPct { get; set; } = DefaultBandPct;   // 알림 가격 위아래 몇 %까지를 "근처"로 볼지
    public string? Memo { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    // 근처: |현재가 − 알림 가격| ÷ 알림 가격 ≤ 범위
    public static bool IsNear(decimal alertPrice, decimal bandPct, decimal? price)
        => alertPrice > 0 && price is > 0 && Math.Abs(price.Value - alertPrice) / alertPrice * 100 <= bandPct;

    // 현재가가 알림 가격보다 몇 % 위(+)/아래(−)인지
    public static decimal? GapPct(decimal alertPrice, decimal? price)
        => alertPrice > 0 && price is > 0 ? Math.Round((price.Value / alertPrice - 1) * 100, 1, MidpointRounding.AwayFromZero) : null;

    // 입력 검사. 문제가 없으면 null
    public static string? Validate(decimal? alertPrice, decimal? bandPct)
    {
        if (alertPrice is not > 0) return "알림 가격을 0보다 큰 숫자로 적어 주세요.";
        if (alertPrice > 100_000_000) return "알림 가격이 너무 커요.";
        if (bandPct is not null && (bandPct <= 0 || bandPct > MaxBandPct)) return $"범위는 0보다 크고 {MaxBandPct:0}% 이하로 적어 주세요.";
        return null;
    }
}
