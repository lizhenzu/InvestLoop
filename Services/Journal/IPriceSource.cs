namespace MyAsset.Services.Journal;

// 외부 시세 한 건. TradedAt = 그 가격의 거래 시각(한국 시간). 출처가 주지 않으면 null
public record PriceQuote(decimal Price, DateTime? TradedAt);

// 외부 시세 조회. 값을 못 얻으면 null 또는 예외 (호출하는 쪽에서 실패로 센다)
public interface IPriceSource
{
    string Name { get; }

    Task<PriceQuote?> GetPriceAsync(string stockCode, CancellationToken ct);
}
