using MyAsset.Services.Journal;

namespace MyAsset.Models;

// 관찰 목록 화면 (/TradeJournal/Watchlist)
public class WatchlistViewModel
{
    public const int MaxTextLength = 20_000;

    public string Text { get; set; } = "";                          // 등록 입력칸
    public IReadOnlyList<ParseBlockResult>? Preview { get; set; }   // [미리보기]를 눌렀을 때만
    public IReadOnlyList<WatchCard> Watching { get; set; } = Array.Empty<WatchCard>();
    public IReadOnlyList<WatchCard> Bought { get; set; } = Array.Empty<WatchCard>();
    public IReadOnlyList<WatchCard> Dropped { get; set; } = Array.Empty<WatchCard>();
    public string? Message { get; set; }
    public string? Error { get; set; }

    // 간단 버전(기본) / 자세히(복잡, 기존 화면)
    public bool Simple { get; set; } = true;

    // 새 추천 (GitHub 추천 브랜치). Prices = 추천 종목의 기존 가격 (PositionPrices 에 있는 것만)
    public RecInbox? Inbox { get; set; }
    public IReadOnlyDictionary<string, PositionPrice> Prices { get; set; } = new Dictionary<string, PositionPrice>();

    public bool CanRegister => Preview != null && Preview.Any(r => r.Watch != null);
}

// 추천 카드 하나 (_RecCard). Quote = 기존 가격 테이블의 값, 없으면 null
public record RecCard(RecItem Item, Quote? Quote);

// 관찰 항목 카드 하나. Quote = 화면 가격(관찰은 갱신 가격만), Linked = 매수됨이면 연결된 포지션
public record WatchCard(Watchlist W, Quote? Quote, Position? Linked)
{
    public WatchlistTranche? Hit => WatchlistRules.DeepestHit(W, Quote);
    public StopView Stop => WatchlistRules.StopView(W, Linked);
}
