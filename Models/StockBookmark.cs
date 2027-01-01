namespace MyAsset.Models;

// 매수 북마크: 사려고 기다리는 종목. 지금 보유 중이면 화면에서 가려지고, 전부 팔면 다시 보인다 (보유 수량은 매매일지로 계산).
public class StockBookmark
{
    public int Id { get; set; }
    public string StockCode { get; set; } = "";
    public string StockName { get; set; } = "";

    // 기다리는 이유·조건 (선택)
    public string? Memo { get; set; }

    // 사고 싶은 가격 (선택)
    public decimal? WaitPrice { get; set; }

    public DateTime CreatedAt { get; set; }

    // 사고 싶은 가격 도달: 현재가가 사고 싶은 가격 이하 (둘 중 하나라도 없으면 아님)
    public static bool IsReached(decimal? waitPrice, decimal? price)
        => waitPrice is > 0 && price is > 0 && price <= waitPrice;

    // 현재가가 사고 싶은 가격보다 몇 % 위/아래인지 (음수 = 이미 아래)
    public static decimal? GapPct(decimal? waitPrice, decimal? price)
        => waitPrice is > 0 && price is > 0 ? Math.Round((price.Value / waitPrice.Value - 1) * 100, 1) : null;
}

public class BookmarkRow
{
    public StockBookmark Item { get; set; } = new();
    public int HeldQty { get; set; }                 // 매매일지 기준 순 보유 수량 (매수 - 매도)
    public bool Hidden => HeldQty > 0;
    public DateTime? LastTrade { get; set; }
    public string? LastTradeType { get; set; }
    public DateTime? LastSell { get; set; }          // 이전에 팔았던 종목이면 마지막 매도일
    public decimal? Price { get; set; }              // 갱신해 둔 현재가 (PositionPrices)
    public DateTime? PricedAt { get; set; }
    public bool Reached => StockBookmark.IsReached(Item.WaitPrice, Price);
    public decimal? GapPct => StockBookmark.GapPct(Item.WaitPrice, Price);
}

public class BookmarkViewModel
{
    public List<BookmarkRow> Waiting { get; set; } = new();   // 보이는 종목 (보유 0)
    public List<BookmarkRow> Held { get; set; } = new();      // 가려진 종목 (보유 중)
    public string? Message { get; set; }
    public string? Error { get; set; }
}
