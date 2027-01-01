using MyAsset.Services.Journal;

namespace MyAsset.Models;

// 포지션 상세: 계획 카드 · 현재 상태 · 가격 위치 · 체결 묶음 · 계획 변경 이력 · 같은 종목 다른 포지션
public class PositionDetailViewModel
{
    public Position Position { get; set; } = null!;
    public Segment? Segment { get; set; }
    public HoldingRow? Row { get; set; }                 // 보유 중일 때만
    public IReadOnlyList<FillGroup> Groups { get; set; } = Array.Empty<FillGroup>();
    public IReadOnlyList<PositionPlanChange> Changes { get; set; } = Array.Empty<PositionPlanChange>();
    public IReadOnlyList<Position> SameStock { get; set; } = Array.Empty<Position>();
    public Watchlist? Watch { get; set; }   // 이 포지션과 연결된 관찰 항목 (관찰 목록에서 온 포지션)
    public IReadOnlyList<PriceAlert> Alerts { get; set; } = Array.Empty<PriceAlert>();   // 이 종목에 걸어 둔 가격 알림
    public PositionPrice? AlertPrice { get; set; }   // 알림 판정에 쓰는 갱신 가격 (오늘 할 일과 같은 값)

    // 체결별 평균단가·보유수량 변화 (TradeJournalAnalysis.Step 재사용, 키 = 체결 Id)
    public IReadOnlyDictionary<int, TradeJournalAnalysis.Step> Steps { get; set; } = new Dictionary<int, TradeJournalAnalysis.Step>();

    // 계획 수정이 실패했을 때 같은 화면에 다시 보여 줄 오류와 입력값
    public IReadOnlyList<string> Errors { get; set; } = Array.Empty<string>();
    public PlanInput? Input { get; set; }

    public string? Message { get; set; }
    public DateTime Today { get; set; }

    public bool IsOpen => Position.Status == Position.StatusOpen;
    public bool IsDraft => Position.PlanStatus == Position.PlanDraft;
}

// 포지션 목록: [보유 중] / [정리됨] 탭
public class PositionListViewModel
{
    public string Tab { get; set; } = TabOpen;
    public PortfolioViewModel Portfolio { get; set; } = null!;   // 보유 중 탭 (포트폴리오 표와 같은 행)
    public IReadOnlyList<ClosedPositionRow> Closed { get; set; } = Array.Empty<ClosedPositionRow>();
    public int OpenCount { get; set; }
    public int ClosedCount { get; set; }

    public const string TabOpen = "open";
    public const string TabClosed = "closed";
}

// 정리된 포지션 한 줄. ReturnPct = Realized / SoldCost x 100 (SoldCost 0이면 null)
public record ClosedPositionRow(Position Position, Segment? Segment, decimal? ReturnPct, int DaysHeld);
