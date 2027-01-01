using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 관찰 항목의 분할 매수 차수 (1~6차)
public class WatchlistTranche
{
    public int Id { get; set; }

    public int WatchlistId { get; set; }

    public byte Seq { get; set; }

    public decimal Price { get; set; }

    public decimal? WeightPct { get; set; }

    [MaxLength(200)]
    public string? Condition { get; set; }

    public DateTime? DoneAt { get; set; }   // 이 차수를 샀다고 표시한 시각
}
