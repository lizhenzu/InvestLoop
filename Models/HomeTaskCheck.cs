using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 홈 "오늘 할 일" 체크 기록: 그날(TaskDate) 그 할 일(TaskKey)을 체크했다. 체크를 풀면 행을 지운다.
// TaskKey 예: "routine:fills", "auto:BelowStop:12", "manual:5", "rec:2026-10-10"
public class HomeTaskCheck
{
    public const int KeyMax = 120;

    public int Id { get; set; }

    public DateTime TaskDate { get; set; }

    [Required, MaxLength(KeyMax)]
    public string TaskKey { get; set; } = "";

    public DateTime CheckedAt { get; set; }
}
