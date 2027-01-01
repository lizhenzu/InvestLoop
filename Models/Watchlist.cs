using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 관찰 목록: 추천 방에서 받은 종목 추천(25점 평가·분할 매수 계획·손절가)을 올려 두고 감시한다
public class Watchlist
{
    public const string StatusWatching = "관찰";
    public const string StatusBought = "매수됨";
    public const string StatusDropped = "내림";
    public const int MaxWatching = 5;   // "관찰" 상태 최대 개수

    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string StockCode { get; set; } = "";

    [Required, MaxLength(100)]
    public string StockName { get; set; } = "";

    [Required, MaxLength(10)]
    public string Status { get; set; } = StatusWatching;

    public DateTime BasisDate { get; set; }   // 추천 기준일

    public byte Score { get; set; }           // 25점 합계

    public byte? ScoreBuffett { get; set; }
    public byte? ScoreGraham { get; set; }
    public byte? ScoreLynch { get; set; }
    public byte? ScoreFisher { get; set; }
    public byte? ScoreBigHand { get; set; }

    [MaxLength(10)]
    public string? LynchType { get; set; }

    [MaxLength(500)]
    public string? Thesis { get; set; }

    public decimal? StopPrice { get; set; }

    [MaxLength(300)]
    public string? StopCondition { get; set; }

    [MaxLength(300)]
    public string? TargetNote { get; set; }

    public decimal? MaxWeightPct { get; set; }

    // 매수되면 연결된 포지션 (외래키 없음: 포지션이 지워져도 기록은 남음)
    public int? PositionId { get; set; }

    public decimal? FirstBuyPrice { get; set; }   // 연결 시점의 첫 매수 체결가

    public decimal? DeviationPct { get; set; }    // (첫 매수가 ÷ 1차 가격 − 1) × 100

    public DateTime? ClosedAt { get; set; }       // 내림 시각

    [MaxLength(200)]
    public string? CloseReason { get; set; }

    [Required, MaxLength(4000)]
    public string RawText { get; set; } = "";     // 붙여 넣은 원문 블록

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<WatchlistTranche> Tranches { get; set; } = new();
}
