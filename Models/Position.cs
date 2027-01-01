using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 포지션 = 한 종목을 사서 다 팔 때까지의 한 번의 투자 (체결은 TradeJournals에 있다)
public class Position
{
    public const string StatusOpen = "보유";
    public const string StatusClosed = "정리";
    public const string PlanNone = "없음";
    public const string PlanDraft = "초안";
    public const string PlanConfirmed = "확인";

    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string StockCode { get; set; } = "";

    [Required, MaxLength(100)]
    public string StockName { get; set; } = "";

    public DateTime OpenedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    [Required, MaxLength(10)]
    public string Status { get; set; } = StatusOpen;

    [MaxLength(500)]
    public string? Thesis { get; set; }

    [MaxLength(10)]
    public string? LynchType { get; set; }

    public byte? Score { get; set; }

    public decimal? StopPrice { get; set; }

    public decimal? TargetPrice { get; set; }

    public decimal? MaxWeightPct { get; set; }

    [MaxLength(300)]
    public string? AddCondition { get; set; }

    [Required, MaxLength(10)]
    public string PlanStatus { get; set; } = PlanNone;

    public DateTime? PlanConfirmedAt { get; set; }

    public bool IsLegacy { get; set; }

    public bool HasShortage { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
