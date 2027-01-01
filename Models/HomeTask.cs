using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 홈 "오늘 할 일"에 대표가 직접 추가한 할 일 (자동·기본 할 일은 표에 없고 매번 계산한다)
public class HomeTask
{
    public const string RepeatOnce = "한번";
    public const string RepeatDaily = "매일";
    public const string RepeatWeekly = "매주";
    public static readonly IReadOnlyList<string> RepeatTypes = new[] { RepeatOnce, RepeatDaily, RepeatWeekly };

    public const int TitleMax = 100;

    public int Id { get; set; }

    [Required, MaxLength(TitleMax)]
    public string Title { get; set; } = "";

    // 0 장 전 · 1 장중 · 2 장 마감 후 · 3 주말 (Services.Home.TodayStage 와 같은 값)
    public byte Stage { get; set; }

    [Required, MaxLength(10)]
    public string RepeatType { get; set; } = RepeatOnce;

    // 매주일 때 요일 (0 = 일요일 … 6 = 토요일)
    public byte? RepeatDow { get; set; }

    // 이 날부터 보인다 (한번: 체크한 다음 날부터 안 보임)
    public DateTime StartDate { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
