using MyAsset.Services.Journal;

namespace MyAsset.Models;

// 오늘 점검(Index)과 포트폴리오(Portfolio)가 같이 쓰는 계산 결과
public class PortfolioViewModel
{
    public PortfolioKpis Kpis { get; set; } = null!;
    public IReadOnlyList<HoldingRow> Rows { get; set; } = Array.Empty<HoldingRow>();
    public IReadOnlyList<Warning> Warnings { get; set; } = Array.Empty<Warning>();
    public CashBalance? Cash { get; set; }
    public DateTime? PricesAsOf { get; set; }      // 보유 종목 갱신 가격 중 가장 최근 시각
    public SyncReport? Report { get; set; }        // 최초 변환이었을 때만
    public RefreshResult? LastRefresh { get; set; } // 방금 [현재가 갱신]을 눌렀을 때만
    public string? Message { get; set; }
    public int NewRecommendations { get; set; }     // 오늘 점검: 대기 중인 새 추천 수 (읽기 실패면 0)
    public DateTime Today { get; set; }

    public IEnumerable<Warning> Risks => Warnings.Where(w => w.Level == WarnLevel.Red);
    public IEnumerable<Warning> Cautions => Warnings.Where(w => w.Level == WarnLevel.Yellow);
    public IEnumerable<Warning> Opportunities => Warnings.Where(w => w.Level == WarnLevel.Info);   // 관찰 목록 가격 도달
    public HoldingRow? RowOf(int? positionId) => Rows.FirstOrDefault(r => r.Position.Id == positionId);
}
