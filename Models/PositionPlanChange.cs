using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 포지션 계획이 바뀐 이력 (초안 생성·대표 확인도 Field = PlanStatus 로 남긴다)
public class PositionPlanChange
{
    public int Id { get; set; }

    public int PositionId { get; set; }

    public DateTime ChangedAt { get; set; }

    [Required, MaxLength(30)]
    public string Field { get; set; } = "";

    [MaxLength(500)]
    public string? OldValue { get; set; }

    [MaxLength(500)]
    public string? NewValue { get; set; }

    [MaxLength(300)]
    public string? Note { get; set; }

    public bool IsStopLowered { get; set; }
}
