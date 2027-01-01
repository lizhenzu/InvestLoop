using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 종목별 최신 현재가 (종목당 1행, 갱신 시 덮어씀)
public class PositionPrice
{
    [MaxLength(20)]
    public string StockCode { get; set; } = "";

    public decimal Price { get; set; }

    public DateTime PricedAt { get; set; }

    [Required, MaxLength(20)]
    public string Source { get; set; } = "";
}
