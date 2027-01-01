using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;

namespace MyAsset.Services.Home;

// 홈 화면에 넘기는 값
public class TodayPageViewModel
{
    public TodayBoard? Board { get; set; }
    public IReadOnlyList<RecItem> PendingRecs { get; set; } = Array.Empty<RecItem>();   // 주말 "이번 주 추천" 카드
    public RecStatus? Rec { get; set; }
    public CashBalance? Cash { get; set; }
    public string? LoadError { get; set; }   // 할 일을 못 만들었을 때 (메뉴는 그대로 쓸 수 있게)
    public string? Message { get; set; }
    public IReadOnlyList<MyAsset.Services.Reports.ReportSummary> Reports { get; set; } = Array.Empty<MyAsset.Services.Reports.ReportSummary>();   // "주간 리포트" 카드
    public DateTime Now { get; set; }
}

// 홈 "오늘 할 일": DB에서 읽기만 한다 (매매일지 오늘 점검과 달리 포지션 동기화·관찰 연결은 하지 않음)
public class TodayService
{
    private readonly AppDbContext _db;
    private readonly PositionSyncService _sync;
    private readonly WatchlistService _watch;
    private readonly RecommendationService _rec;

    public TodayService(AppDbContext db, PositionSyncService sync, WatchlistService watch, RecommendationService rec)
    {
        _db = db;
        _sync = sync;
        _watch = watch;
        _rec = rec;
    }

    public async Task<TodayPageViewModel> BuildAsync(DateTime now)
    {
        var today = now.Date;
        var vm = new TodayPageViewModel { Now = now };

        // 1) 보유 포지션 → 경고 (매매일지 BuildPortfolioAsync 의 읽기 부분과 같은 계산)
        var segments = await _sync.SegmentsByPositionAsync();
        var openPositions = await _db.Positions.AsNoTracking().Where(p => p.Status == Position.StatusOpen).ToListAsync();
        var prices = await _db.PositionPrices.AsNoTracking().ToDictionaryAsync(p => p.StockCode);
        var lowered = (await _db.PositionPlanChanges.AsNoTracking()
                .Where(c => c.IsStopLowered)
                .Select(c => c.PositionId)
                .ToListAsync())
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());
        var cash = await _db.CashBalances.AsNoTracking()
            .OrderByDescending(c => c.AsOfDate).ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync();
        vm.Cash = cash;

        var open = openPositions
            .Where(p => segments.ContainsKey(p.Id))
            .Select(p => (p, segments[p.Id], prices.GetValueOrDefault(p.StockCode), lowered.GetValueOrDefault(p.Id)));
        var rows = PortfolioCalculator.Holdings(open, cash, today);
        var warnings = PortfolioCalculator.Merge(PortfolioCalculator.Warnings(rows, cash, today), await _watch.WarningsAsync(today));
        DateTime? pricesAsOf = openPositions
            .Select(p => prices.GetValueOrDefault(p.StockCode)?.PricedAt)
            .Where(d => d.HasValue)
            .Max();

        // 2) 최근 매도 중 복기 없는 것 (종목·날짜별 하나, 가장 마지막 체결로)
        var since = today.AddDays(-TodayBoardBuilder.ReviewWindowDays);
        var sells = await _db.TradeJournals.AsNoTracking()
            .Where(t => t.TradeType == "매도" && t.TradeDate >= since)
            .Select(t => new { t.Id, t.StockCode, t.StockName, t.TradeDate, t.Review })
            .ToListAsync();
        var pendingReviews = sells
            .GroupBy(t => (Code: t.StockCode.Trim(), t.TradeDate.Date))
            .Where(g => g.All(t => !TodayBoardBuilder.HasReview(t.Review)))
            .Select(g => g.OrderByDescending(t => t.Id).First())
            .Select(t => new PendingReview(t.Id, t.StockName, t.TradeDate))
            .ToList();

        // 3) 토요일 배치 추천 (캐시 사용, 실패해도 홈은 뜬다)
        RecStatus? rec;
        try
        {
            var inbox = await _rec.InboxAsync(today, refresh: false);
            rec = new RecStatus(inbox.Error == null ? inbox.PendingCount : 0, inbox.LastDate, inbox.Error);
            if (inbox.Error == null) vm.PendingRecs = inbox.Pending;
        }
        catch (Exception ex)
        {
            rec = new RecStatus(0, null, ex.Message);
        }
        vm.Rec = rec;

        // 4) 직접 할 일과 오늘 체크
        var manualTasks = await _db.HomeTasks.AsNoTracking().Where(t => t.IsActive).ToListAsync();
        var onceKeys = manualTasks.Where(t => t.RepeatType == HomeTask.RepeatOnce).Select(t => ManualKey(t.Id)).ToList();
        var completedBefore = onceKeys.Count == 0
            ? new HashSet<string>()
            : (await _db.HomeTaskChecks.AsNoTracking()
                    .Where(c => c.TaskDate < today && onceKeys.Contains(c.TaskKey))
                    .Select(c => c.TaskKey)
                    .ToListAsync())
                .ToHashSet();
        var checkedToday = (await _db.HomeTaskChecks.AsNoTracking()
                .Where(c => c.TaskDate == today)
                .Select(c => c.TaskKey)
                .ToListAsync())
            .ToHashSet();

        var longTerm = new HashSet<int>();

        // 6) 매수 북마크 가격 도달: 사고 싶은 가격이 있고, 지금 보유 중이 아니고(매수 - 매도 = 0), 현재가 ≤ 사고 싶은 가격
        var bookmarkHits = new List<BookmarkHit>();
        var bookmarkCodes = new List<string>();
        var marks = await _db.StockBookmarks.AsNoTracking().Where(b => b.WaitPrice > 0).ToListAsync();
        if (marks.Count > 0)
        {
            var markCodes = marks.Select(b => b.StockCode.Trim()).ToHashSet();
            var heldQty = (await _db.TradeJournals.AsNoTracking()
                    .Select(t => new { t.StockCode, t.TradeType, t.Quantity })
                    .ToListAsync())
                .Where(t => markCodes.Contains(t.StockCode.Trim()))
                .GroupBy(t => t.StockCode.Trim())
                .ToDictionary(g => g.Key, g => g.Sum(t => t.TradeType == "매수" ? t.Quantity : t.TradeType == "매도" ? -t.Quantity : 0));
            foreach (var b in marks)
            {
                var code = b.StockCode.Trim();
                if (heldQty.GetValueOrDefault(code) > 0) continue;
                bookmarkCodes.Add(code);
                var p = prices.GetValueOrDefault(code);
                if (p != null && StockBookmark.IsReached(b.WaitPrice, p.Price))
                    bookmarkHits.Add(new BookmarkHit(b.Id, code, b.StockName, b.WaitPrice!.Value, p.Price, p.PricedAt, b.CreatedAt));
            }
        }

        // 7) 가격 알림: 켜 둔 알림 중 현재가가 알림 가격 ± 범위 안에 있는 것
        var alertHits = new List<PriceAlertHit>();
        var alerts = await _db.PriceAlerts.AsNoTracking().Where(a => a.IsActive).ToListAsync();
        if (alerts.Count > 0)
        {
            var openByCode = openPositions.GroupBy(p => p.StockCode.Trim()).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.OpenedAt).First().Id);
            foreach (var a in alerts)
            {
                var code = a.StockCode.Trim();
                var p = prices.GetValueOrDefault(code);
                if (p != null && PriceAlert.IsNear(a.AlertPrice, a.BandPct, p.Price))
                    alertHits.Add(new PriceAlertHit(a.Id, code, a.StockName, a.AlertPrice, a.BandPct, p.Price, p.PricedAt, a.Memo,
                        openByCode.TryGetValue(code, out var pid) ? pid : null));
            }
        }

        // 가격 시각: 북마크 종목도 같이 갱신되므로 함께 본다
        DateTime? bookmarkAsOf = bookmarkCodes.Select(c => prices.GetValueOrDefault(c)?.PricedAt).Where(d => d.HasValue).Max();
        pricesAsOf = new[] { pricesAsOf, bookmarkAsOf }.Max();

        vm.Board = TodayBoardBuilder.Build(new TodayInput(
            now, warnings, rows.Count, pricesAsOf, cash, pendingReviews, rec,
            manualTasks.Select(t => new ManualTaskInput(t, completedBefore.Contains(ManualKey(t.Id)))).ToList(),
            checkedToday, longTerm,
            rows.Where(r => r.WeightPct.HasValue && r.Position.MaxWeightPct.HasValue && r.WeightPct > r.Position.MaxWeightPct)
                .ToDictionary(r => r.Position.Id, r => r.WeightPct!.Value - r.Position.MaxWeightPct!.Value),
            bookmarkHits, bookmarkCodes.Distinct().Count(), alertHits));
        return vm;
    }

    // 체크 켜기·끄기. 켜면 그날 행 추가(이미 있으면 그대로), 끄면 지움
    public async Task SetCheckAsync(string key, bool done, DateTime now)
    {
        var today = now.Date;
        var row = await _db.HomeTaskChecks.FirstOrDefaultAsync(c => c.TaskDate == today && c.TaskKey == key);
        if (done && row == null)
            _db.HomeTaskChecks.Add(new HomeTaskCheck { TaskDate = today, TaskKey = key, CheckedAt = now });
        else if (!done && row != null)
            _db.HomeTaskChecks.Remove(row);
        else
            return;
        await _db.SaveChangesAsync();
    }

    public static string ManualKey(int id) => "manual:" + id;
}
