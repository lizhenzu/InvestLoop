using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MyAsset.Models;

// 주식 매매일지 (언제, 어떤 종목을, 얼마에, 몇 주 사고팔았는지 + 이유·감정·복기)
public class TradeJournal
{
    public int Id { get; set; }

    [Display(Name = "일자")]
    [DataType(DataType.Date)]
    public DateTime TradeDate { get; set; }

    [Required, MaxLength(10)]
    [Display(Name = "구분")]
    public string TradeType { get; set; } = "매수";

    [Required(ErrorMessage = "종목을 선택해 주세요.")]
    [MaxLength(20)]
    [Display(Name = "종목코드")]
    public string StockCode { get; set; } = "";

    [Required(ErrorMessage = "종목을 선택해 주세요.")]
    [MaxLength(100)]
    [Display(Name = "종목명")]
    public string StockName { get; set; } = "";

    [Required(ErrorMessage = "수량을 입력해 주세요.")]
    [Range(1, 100000000, ErrorMessage = "수량은 1주 이상이어야 해요.")]
    [Display(Name = "수량(주)")]
    public int Quantity { get; set; }

    [Required(ErrorMessage = "단가를 입력해 주세요.")]
    [Range(1, 100000000000, ErrorMessage = "단가는 1원 이상이어야 해요.")]
    [Display(Name = "단가")]
    public decimal UnitPrice { get; set; }

    [Display(Name = "목표가")]
    public decimal? TargetPrice { get; set; }

    [Display(Name = "손절가")]
    public decimal? StopPrice { get; set; }

    [MaxLength(500)]
    [Display(Name = "매매 이유")]
    public string? Reason { get; set; }

    [MaxLength(20)]
    [Display(Name = "감정")]
    public string? Emotion { get; set; }

    [MaxLength(1000)]
    [Display(Name = "복기 메모")]
    public string? Review { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    // 이 체결이 속한 포지션 (Positions.Id). 아직 배정 전이면 null
    public int? PositionId { get; set; }

    [NotMapped]
    public decimal Amount => Quantity * UnitPrice;
}
