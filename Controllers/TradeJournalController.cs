using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;

namespace MyAsset.Controllers;

public class TradeJournalController : Controller
{
    private readonly AppDbContext _db;
    private readonly PositionSyncService _sync;
    private readonly PriceRefreshService _prices;
    private readonly WatchlistService _watch;
    private readonly RecommendationService _rec;

    public TradeJournalController(AppDbContext db, PositionSyncService sync, PriceRefreshService prices, WatchlistService watch, RecommendationService rec)
    {
        _db = db;
        _sync = sync;
        _prices = prices;
        _watch = watch;
        _rec = rec;
    }

    // 한국 표준시 (UTC+9, 서머타임 없음)
    private static DateTime KoreaNow() => DateTime.UtcNow.AddHours(9);
    private static DateTime KoreaToday() => KoreaNow().Date;

    // 오늘 점검: 손댈 종목(위험·주의)부터 보여 주는 첫 화면
    public async Task<IActionResult> Index()
    {
        var vm = await BuildPortfolioAsync();
        vm.NewRecommendations = await _rec.PendingCountAsync(vm.Today);   // 캐시 사용, 실패면 0
        return View(vm);
    }

    // 포트폴리오: 지표·경고·보유 포지션 전체 표
    public async Task<IActionResult> Portfolio() => View(await BuildPortfolioAsync());

    // ── 관찰 목록 ──

    // refresh = [다시 읽기]: 추천 캐시를 버리고 GitHub 에서 다시 읽음
    // view = full 이면 자세히(기존 복잡 화면), 그 밖에는 간단 화면이 기본
    public async Task<IActionResult> Watchlist(bool refresh = false, string? view = null)
    {
        var vm = await BuildWatchlistAsync(refresh);
        vm.Simple = view != "full";
        return View(vm);
    }

    // 버튼을 누른 화면(간단/자세히)으로 되돌아감: 이전 주소에 view=full 이 있으면 자세히
    private IActionResult WlBack()
        => Request.Headers.Referer.ToString().Contains("view=full", StringComparison.OrdinalIgnoreCase)
            ? RedirectToAction(nameof(Watchlist), new { view = "full" })
            : RedirectToAction(nameof(Watchlist));

    // 새 추천 [관찰 시작]: 서버가 추천 파일을 다시 읽어 그 블록으로 등록 → 연결
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecommendAccept(string? file, string? code)
    {
        var r = await _rec.AcceptAsync(file ?? "", code ?? "", KoreaNow());
        TempData[r.Ok ? "TjMsg" : "TjErr"] = r.Message;
        return WlBack();
    }

    // 새 추천 [보류]: 사유 필수, "내림" 행으로 기록 (5개 제한에 세지 않음)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecommendHold(string? file, string? code, string? reason)
    {
        var r = await _rec.HoldAsync(file ?? "", code ?? "", reason ?? "", KoreaNow());
        TempData[r.Ok ? "TjMsg" : "TjErr"] = r.Message;
        return WlBack();
    }

    // [미리보기]: 블록별로 읽은 값·오류·경고를 같은 화면에 보여 줌 (저장 안 함)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WatchlistPreview(string? text)
    {
        var vm = await BuildWatchlistAsync();
        vm.Text = text ?? "";
        if (vm.Text.Length > WatchlistViewModel.MaxTextLength)
            vm.Error = $"한 번에 {WatchlistViewModel.MaxTextLength:N0}자까지 붙여 넣을 수 있어요.";
        else if (string.IsNullOrWhiteSpace(vm.Text))
            vm.Error = "등록용 블록을 붙여 넣어 주세요.";
        else
        {
            vm.Preview = await _watch.PreviewAsync(vm.Text);
            if (vm.Preview.Count == 0) vm.Error = "[관찰목록] ~ [끝] 블록을 찾지 못했어요.";
        }
        vm.Simple = false;   // 붙여 넣기 등록은 자세히 화면에만 있음
        return View(nameof(Watchlist), vm);
    }

    // [등록]: 오류 없는 블록만 저장한 뒤 바로 연결 (이미 산 종목은 등록과 동시에 "매수됨")
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WatchlistRegister(string? text)
    {
        text ??= "";
        if (text.Length > WatchlistViewModel.MaxTextLength)
        {
            TempData["TjErr"] = $"한 번에 {WatchlistViewModel.MaxTextLength:N0}자까지 붙여 넣을 수 있어요.";
            return WlBack();
        }

        var now = KoreaNow();
        var result = await _watch.RegisterAsync(text, now);
        int linked = result.Registered > 0 ? await _watch.LinkAsync(now) : 0;

        var parts = new List<string> { $"{result.Registered}종목을 등록했어요." };
        if (linked > 0) parts.Add($"이미 산 {linked}종목은 매수됨으로 연결했어요.");
        if (result.Skipped.Count > 0) parts.Add($"이미 있어 건너뜀: {string.Join(", ", result.Skipped)}.");
        TempData["TjMsg"] = string.Join(" ", parts);
        if (result.Errors.Count > 0) TempData["TjErr"] = string.Join(" / ", result.Errors);
        return WlBack();
    }

    // [내림]: 사유 필수
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WatchlistDrop(int id, string? reason)
    {
        try
        {
            await _watch.DropAsync(id, reason ?? "", KoreaNow());
            TempData["TjMsg"] = "관찰 목록에서 내렸어요.";
        }
        catch (ArgumentException ex)
        {
            TempData["TjErr"] = ex.Message.Split(" (")[0];   // 매개변수 이름 꼬리 제거
        }
        return WlBack();
    }

    // [이 차수 샀음]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WatchlistTrancheDone(int trancheId)
    {
        await _watch.MarkTrancheDoneAsync(trancheId, KoreaNow());
        return WlBack();
    }

    // [샀음 되돌리기]: 실수로 누른 샀음 표시를 지움 (1차가 실제 매수와 연결돼 있으면 막음)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WatchlistTrancheUndo(int trancheId)
    {
        var r = await _watch.UnmarkTrancheDoneAsync(trancheId, KoreaNow());
        TempData[r.Ok ? "TjMsg" : "TjErr"] = r.Message;
        return WlBack();
    }

    private async Task<WatchlistViewModel> BuildWatchlistAsync(bool refreshRecommendations = false)
    {
        // 화면을 열 때도 체결 동기화 → 연결 (오늘 점검과 같은 순서)
        var now = KoreaNow();
        if (await _db.Positions.AnyAsync()) await _sync.SyncUnassignedAsync(now);
        await _watch.LinkAsync(now);

        var cards = (await _watch.ItemsAsync(includeDropped: true)).Select(x => new WatchCard(x.w, x.quote, x.linked)).ToList();

        // 새 추천 (GitHub). 읽기 실패는 Inbox.Error 로 화면에 표시하고 나머지는 정상
        var inbox = await _rec.InboxAsync(now.Date, refreshRecommendations);
        var recCodes = inbox.Items.Where(i => i.Block.Watch != null).Select(i => i.Block.Watch!.StockCode).Distinct().ToList();
        var prices = recCodes.Count == 0
            ? new Dictionary<string, PositionPrice>()
            : await _db.PositionPrices.AsNoTracking().Where(p => recCodes.Contains(p.StockCode)).ToDictionaryAsync(p => p.StockCode);

        return new WatchlistViewModel
        {
            Watching = cards.Where(c => c.W.Status == Models.Watchlist.StatusWatching).OrderBy(c => c.W.CreatedAt).ThenBy(c => c.W.Id).ToList(),
            Bought = cards.Where(c => c.W.Status == Models.Watchlist.StatusBought).OrderByDescending(c => c.W.UpdatedAt).ToList(),
            Dropped = cards.Where(c => c.W.Status == Models.Watchlist.StatusDropped).OrderByDescending(c => c.W.ClosedAt).ToList(),
            Inbox = inbox,
            Prices = prices,
            Text = TempData["TjDraft"] as string ?? "",   // 우량주 추천 [관찰 목록에 올리기]에서 넘어온 블록 초안
            Message = TempData["TjMsg"] as string,
            Error = TempData["TjErr"] as string,
        };
    }

    // 두 화면이 같이 쓰는 계산: 동기화 → 보유 행 → 지표 → 경고
    private async Task<PortfolioViewModel> BuildPortfolioAsync()
    {
        var now = KoreaNow();
        var today = now.Date;

        var report = await _db.Positions.AnyAsync()
            ? await _sync.SyncUnassignedAsync(now)
            : await _sync.SyncAllAsync(now);

        // 포지션 동기화 직후 관찰 목록 연결 (새로 산 관찰 종목 → 매수됨, 추천 계획을 포지션으로)
        await _watch.LinkAsync(now);

        var segments = await _sync.SegmentsByPositionAsync();
        var openPositions = await _db.Positions.AsNoTracking().Where(p => p.Status == Models.Position.StatusOpen).ToListAsync();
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

        var open = openPositions
            .Where(p => segments.ContainsKey(p.Id))
            .Select(p => (p, segments[p.Id], prices.GetValueOrDefault(p.StockCode), lowered.GetValueOrDefault(p.Id)));
        var rows = PortfolioCalculator.Holdings(open, cash, today);

        return new PortfolioViewModel
        {
            Rows = rows,
            Kpis = PortfolioCalculator.Kpis(rows, segments.Values, cash, today),
            Warnings = PortfolioCalculator.Merge(PortfolioCalculator.Warnings(rows, cash, today), await _watch.WarningsAsync(today)),
            Cash = cash,
            PricesAsOf = openPositions
                .Select(p => prices.GetValueOrDefault(p.StockCode)?.PricedAt)
                .Where(d => d.HasValue)
                .Max(),
            Report = report.InitialRun ? report : null,
            LastRefresh = TempData["TjRefresh"] is string json ? JsonSerializer.Deserialize<RefreshResult>(json) : null,
            Message = TempData["TjMsg"] as string,
            Today = today,
        };
    }

    // [보유·관찰 현재가 갱신]: 보유·관찰·북마크(사고 싶은 가격 있는 것) 종목의 외부 시세를 받아 PositionPrices에 저장
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefreshPrices(string? returnTo)
    {
        var result = await _prices.RefreshOpenPositionsAsync(KoreaNow(), HttpContext.RequestAborted);
        TempData["TjRefresh"] = JsonSerializer.Serialize(result);
        return RedirectToAction(BackTo(returnTo));
    }

    // 예수금 입력: 이력을 남기려고 매번 새 행으로 저장 (가장 최근 행을 씀)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCash(decimal? amount, string? returnTo)
    {
        var error = CashRules.Validate(ModelState.IsValid ? amount : null);
        if (error != null)
        {
            TempData["TjMsg"] = error;
            return RedirectToAction(BackTo(returnTo));
        }

        _db.CashBalances.Add(new CashBalance
        {
            AsOfDate = KoreaToday(),
            Amount = Math.Floor(amount.Value),
            CreatedAt = KoreaNow(),
        });
        await _db.SaveChangesAsync();
        TempData["TjMsg"] = $"예수금 {Math.Floor(amount.Value):N0}원을 저장했어요.";
        return RedirectToAction(BackTo(returnTo));
    }

    // 돌아갈 화면 (정해 둔 화면만 허용)
    private static string BackTo(string? returnTo) => returnTo == nameof(Portfolio) ? nameof(Portfolio) : nameof(Index);

    // 체결이 바뀐 종목의 포지션을 다시 계산
    private Task SyncCodesAsync(params string?[] codes)
        => _sync.SyncStocksAsync(codes.Select(CodeKey).Where(c => c.Length > 0), KoreaNow());

    // 포지션 목록: [보유 중] 탭은 포트폴리오 표와 같은 행, [정리됨] 탭은 최근 정리 순
    public async Task<IActionResult> Positions(string? tab)
    {
        var portfolio = await BuildPortfolioAsync();   // 동기화 포함
        var segments = await _sync.SegmentsByPositionAsync();
        var closed = await _db.Positions.AsNoTracking()
            .Where(p => p.Status == Models.Position.StatusClosed)
            .ToListAsync();

        var closedRows = closed
            .Select(p =>
            {
                var seg = segments.GetValueOrDefault(p.Id);
                decimal? ret = seg is { SoldCost: > 0 } ? seg.Realized / seg.SoldCost * 100 : null;
                int days = ((p.ClosedAt ?? p.OpenedAt).Date - p.OpenedAt.Date).Days;
                return new ClosedPositionRow(p, seg, ret, days);
            })
            .OrderByDescending(r => r.Position.ClosedAt).ThenByDescending(r => r.Position.Id)
            .ToList();

        return View(new PositionListViewModel
        {
            Tab = tab == PositionListViewModel.TabClosed ? PositionListViewModel.TabClosed : PositionListViewModel.TabOpen,
            Portfolio = portfolio,
            Closed = closedRows,
            OpenCount = portfolio.Rows.Count,
            ClosedCount = closedRows.Count,
        });
    }

    // 포지션 상세
    public async Task<IActionResult> Position(int id)
    {
        var vm = await BuildPositionAsync(id);
        if (vm == null) return NotFound();
        vm.Message = TempData["TjMsg"] as string;
        return View(vm);
    }

    // 계획 수정: 실패하면 같은 화면에 오류 목록과 입력값을 다시 보여 줌
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditPlan(int id, PlanInput input)
    {
        var p = await _db.Positions.FindAsync(id);
        if (p == null) return NotFound();

        // 숫자 칸에 숫자로 못 바꾸는 값이 오면 바인딩이 null로 넘겨 "비움"으로 저장될 수 있어 먼저 막는다
        var formatErrors = PlanRules.FormatErrors(ModelState.Where(kv => kv.Value?.Errors.Count > 0).Select(kv => kv.Key));
        var result = formatErrors.Count > 0
            ? new PlanEditResult(false, formatErrors, Array.Empty<PositionPlanChange>())
            : PlanRules.Apply(p, input, KoreaNow());
        if (!result.Ok)
        {
            var vm = (await BuildPositionAsync(id))!;
            vm.Errors = result.Errors;
            vm.Input = input;
            return View(nameof(Position), vm);
        }

        _db.PositionPlanChanges.AddRange(result.Changes);
        await _db.SaveChangesAsync();
        TempData["TjMsg"] = result.Changes.Count > 0 ? $"계획을 고쳤어요 ({result.Changes.Count}개 항목)." : "바뀐 항목이 없어요.";
        return RedirectToAction(nameof(Position), new { id });
    }

    // [확인했음]: 초안 계획을 대표가 확인함
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPlan(int id)
    {
        var p = await _db.Positions.FindAsync(id);
        if (p == null) return NotFound();

        if (p.Status == Models.Position.StatusClosed)
        {
            TempData["TjMsg"] = "정리된 포지션은 계획을 확인할 수 없어요.";
        }
        else if (p.PlanStatus != Models.Position.PlanConfirmed)
        {
            _db.PositionPlanChanges.Add(PlanRules.Confirm(p, KoreaNow()));
            await _db.SaveChangesAsync();
            TempData["TjMsg"] = "계획을 확인했어요.";
        }
        return RedirectToAction(nameof(Position), new { id });
    }

    private async Task<PositionDetailViewModel?> BuildPositionAsync(int id)
    {
        var p = await _db.Positions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return null;

        var segments = await _sync.SegmentsByPositionAsync(p.StockCode);
        var seg = segments.GetValueOrDefault(id);
        var fills = seg == null
            ? new List<TradeJournal>()
            : await _db.TradeJournals.AsNoTracking().Where(t => seg.FillIds.Contains(t.Id)).ToListAsync();
        var steps = fills.Count == 0
            ? new Dictionary<int, TradeJournalAnalysis.Step>()
            : TradeJournalAnalysis.Build(fills).Stocks.SelectMany(s => s.Steps).ToDictionary(s => s.Record.Id);

        HoldingRow? row = null;
        if (p.Status == Models.Position.StatusOpen)
            row = (await BuildPortfolioAsync()).RowOf(id);

        return new PositionDetailViewModel
        {
            Position = p,
            Segment = seg,
            Row = row,
            Groups = FillGrouping.Group(fills),
            Steps = steps,
            Changes = await _db.PositionPlanChanges.AsNoTracking()
                .Where(c => c.PositionId == id)
                .OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.Id)
                .ToListAsync(),
            SameStock = await _db.Positions.AsNoTracking()
                .Where(x => x.StockCode == p.StockCode && x.Id != id)
                .OrderByDescending(x => x.OpenedAt)
                .ToListAsync(),
            Watch = await _db.Watchlists.AsNoTracking().Include(w => w.Tranches)
                .Where(w => w.PositionId == id)
                .OrderByDescending(w => w.Id)
                .FirstOrDefaultAsync(),
            Alerts = await _db.PriceAlerts.AsNoTracking()
                .Where(a => a.StockCode == p.StockCode.Trim())
                .OrderBy(a => a.AlertPrice)
                .ToListAsync(),
            AlertPrice = await _db.PositionPrices.AsNoTracking().FirstOrDefaultAsync(x => x.StockCode == p.StockCode.Trim()),
            Today = KoreaToday(),
        };
    }

    // ── 가격 알림: 포지션 화면에서 알림 가격을 걸고, 근처에 오면 홈 오늘 할 일에 나온다 ──

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AlertAdd(int positionId, decimal? alertPrice, decimal? bandPct, string? memo)
    {
        var p = await _db.Positions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == positionId);
        if (p == null) return NotFound();
        var code = p.StockCode.Trim();

        var error = PriceAlert.Validate(alertPrice, bandPct);
        if (error == null && await _db.PriceAlerts.CountAsync(a => a.StockCode == code) >= PriceAlert.MaxPerStock)
            error = $"한 종목에 알림은 {PriceAlert.MaxPerStock}개까지 걸 수 있어요.";
        if (error == null && await _db.PriceAlerts.AnyAsync(a => a.StockCode == code && a.AlertPrice == Math.Floor(alertPrice!.Value)))
            error = "같은 알림 가격이 이미 있어요.";
        if (error != null)
        {
            TempData["TjMsg"] = error;
            return RedirectToAction(nameof(Position), null, new { id = positionId }, "jr-alert-h");
        }

        memo = memo?.Trim();
        _db.PriceAlerts.Add(new PriceAlert
        {
            StockCode = code,
            StockName = p.StockName,
            AlertPrice = Math.Floor(alertPrice!.Value),
            BandPct = Math.Round(bandPct ?? PriceAlert.DefaultBandPct, 2),
            Memo = string.IsNullOrEmpty(memo) ? null : (memo.Length > PriceAlert.MemoMax ? memo[..PriceAlert.MemoMax] : memo),
            IsActive = true,
            CreatedAt = KoreaNow(),
        });
        await _db.SaveChangesAsync();
        TempData["TjMsg"] = $"{p.StockName} 알림 가격 {Math.Floor(alertPrice.Value):N0}원을 걸었어요. 근처에 오면 홈 오늘 할 일에 나와요.";
        return RedirectToAction(nameof(Position), null, new { id = positionId }, "jr-alert-h");
    }

    // 알림 끄기·켜기 (지우지 않고 잠시 멈춤)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AlertToggle(int id, int positionId)
    {
        var a = await _db.PriceAlerts.FindAsync(id);
        if (a != null)
        {
            a.IsActive = !a.IsActive;
            await _db.SaveChangesAsync();
            TempData["TjMsg"] = $"알림 {a.AlertPrice:N0}원을 {(a.IsActive ? "다시 켰어요" : "껐어요")}.";
        }
        return RedirectToAction(nameof(Position), null, new { id = positionId }, "jr-alert-h");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AlertRemove(int id, int positionId)
    {
        var a = await _db.PriceAlerts.FindAsync(id);
        if (a != null)
        {
            _db.PriceAlerts.Remove(a);
            await _db.SaveChangesAsync();
            TempData["TjMsg"] = $"알림 {a.AlertPrice:N0}원을 지웠어요.";
        }
        return RedirectToAction(nameof(Position), null, new { id = positionId }, "jr-alert-h");
    }

    // 체결 장부: 체결 기록 목록
    public async Task<IActionResult> Ledger(string? type)
    {
        var all = await _db.TradeJournals
            .OrderByDescending(j => j.TradeDate)
            .ThenByDescending(j => j.Id)
            .ToListAsync();

        ViewBag.Type = type;
        ViewBag.Today = KoreaToday();
        ViewBag.AllCount = all.Count;
        ViewBag.BuyCount = all.Count(j => j.TradeType == "매수");
        ViewBag.SellCount = all.Count(j => j.TradeType == "매도");
        ViewBag.BuyTotal = all.Where(j => j.TradeType == "매수").Sum(j => j.Amount);
        ViewBag.SellTotal = all.Where(j => j.TradeType == "매도").Sum(j => j.Amount);

        var list = (type == "매수" || type == "매도") ? all.Where(j => j.TradeType == type).ToList() : all;
        return View(list);
    }

    // ── 매수 북마크: 사려고 기다리는 종목. 보유 중이면 가리고, 다 팔면 다시 보여 줌 ──

    // 종목 통째로 삭제: 그 종목의 매매 내역을 전부 지움 (되돌릴 수 없음, 화면에서 확인 창을 거침)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteStock(string? code, string? returnTo)
    {
        // 삭제한 뒤 돌아갈 화면 (정해 둔 화면만 허용)
        const string backTo = nameof(Ledger);

        code = CodeKey(code);
        if (code.Length == 0) return RedirectToAction(backTo);

        var all = await _db.TradeJournals.ToListAsync();
        var mine = all.Where(j => CodeKey(j.StockCode) == code).ToList();
        if (mine.Count > 0)
        {
            string name = mine.OrderByDescending(j => j.TradeDate).ThenByDescending(j => j.Id).First().StockName;
            _db.TradeJournals.RemoveRange(mine);
            await _db.SaveChangesAsync();
            await SyncCodesAsync(code);
            TempData["TjMsg"] = $"{name} 매매 내역 {mine.Count:N0}건을 모두 삭제했어요.";
        }
        return RedirectToAction(backTo);
    }

    // 종목코드 비교용: 앞뒤 공백을 뺀 값 (가져온 코드에 공백이 붙어 있어도 같은 종목으로 묶음)
    private static string CodeKey(string? code) => (code ?? "").Trim();

    public IActionResult Create(string? type)
    {
        return View(new TradeJournal
        {
            TradeDate = KoreaToday(),
            TradeType = type == "매도" ? "매도" : "매수"
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(TradeJournal model)
    {
        Normalize(model);
        if (!ModelState.IsValid) return View(model);

        model.Id = 0;
        model.CreatedAt = DateTime.UtcNow.AddHours(9);
        _db.TradeJournals.Add(model);
        await _db.SaveChangesAsync();
        await SyncCodesAsync(model.StockCode);
        return RedirectToAction(nameof(Ledger));
    }

    public async Task<IActionResult> Edit(int id)
    {
        var item = await _db.TradeJournals.FindAsync(id);
        if (item == null) return NotFound();
        await FillStockCountAsync(item.StockCode);
        return View(item);
    }

    // 수정 화면의 "이 종목 거래 내역 모두 삭제" 확인 창에 보여 줄 건수
    private async Task FillStockCountAsync(string? code)
    {
        string key = CodeKey(code);
        ViewBag.StockCount = key.Length == 0 ? 0 : await _db.TradeJournals.CountAsync(j => j.StockCode.Trim() == key);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(TradeJournal model)
    {
        Normalize(model);
        if (!ModelState.IsValid)
        {
            await FillStockCountAsync(model.StockCode);
            return View(model);
        }

        var item = await _db.TradeJournals.FindAsync(model.Id);
        if (item == null) return NotFound();

        string oldCode = item.StockCode;   // 종목을 바꿨으면 원래 종목도 다시 계산
        item.TradeDate = model.TradeDate;
        item.TradeType = model.TradeType;
        item.StockCode = model.StockCode;
        item.StockName = model.StockName;
        item.Quantity = model.Quantity;
        item.UnitPrice = model.UnitPrice;
        item.TargetPrice = model.TargetPrice;
        item.StopPrice = model.StopPrice;
        item.Reason = model.Reason;
        item.Emotion = model.Emotion;
        item.Review = model.Review;
        item.UpdatedAt = DateTime.UtcNow.AddHours(9);
        await _db.SaveChangesAsync();
        await SyncCodesAsync(oldCode, item.StockCode);
        return RedirectToAction(nameof(Ledger));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await _db.TradeJournals.FindAsync(id);
        if (item != null)
        {
            _db.TradeJournals.Remove(item);
            await _db.SaveChangesAsync();
            await SyncCodesAsync(item.StockCode);
        }
        return RedirectToAction(nameof(Ledger));
    }

    // 종목 재설정: 이 종목의 거래 내역을 모두 지우고, 입력한 일자·단가·수량으로 매수 1건만 새로 만든다.
    // (매수 종목 정보가 실제와 달라 처음부터 다시 맞출 때 사용. 되돌릴 수 없고 화면에서 확인 창을 거친다)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetStockTrades(int id, DateTime? date, decimal? price, int? qty)
    {
        var item = await _db.TradeJournals.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
        if (item == null) return NotFound();

        string code = CodeKey(item.StockCode);
        string? error =
            date == null || date.Value.Date > KoreaToday() ? "매수 일자를 오늘 이전 날짜로 입력해 주세요." :
            price is null or < 1 ? "매수 단가는 1원 이상으로 입력해 주세요." :
            qty is null or < 1 ? "수량은 1주 이상으로 입력해 주세요." : null;
        if (error != null)
        {
            TempData["TjErr"] = error;
            return RedirectToAction(nameof(Edit), new { id });
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        var all = await _db.TradeJournals.ToListAsync();
        var mine = all.Where(j => CodeKey(j.StockCode) == code).ToList();
        int removed = mine.Count;
        _db.TradeJournals.RemoveRange(mine);
        var fresh = new TradeJournal
        {
            TradeDate = date!.Value.Date,
            TradeType = "매수",
            StockCode = code,
            StockName = item.StockName,
            Quantity = qty!.Value,
            UnitPrice = price!.Value,
            Reason = "재설정으로 새로 입력",
            CreatedAt = KoreaNow(),
        };
        _db.TradeJournals.Add(fresh);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        await SyncCodesAsync(code);

        TempData["TjMsg"] = $"{item.StockName} 거래 {removed:N0}건을 지우고 {fresh.TradeDate:yyyy-MM-dd} {qty:N0}주 × {price:N0}원 매수 1건으로 다시 만들었어요.";
        return RedirectToAction(nameof(Edit), new { id = fresh.Id });
    }

    // 입력값 정리: 구분은 매수/매도만, 빈 글자는 null, 0 이하 목표가·손절가는 비움
    private void Normalize(TradeJournal m)
    {
        if (m.TradeType != "매도") m.TradeType = "매수";
        m.StockCode = (m.StockCode ?? "").Trim();
        m.StockName = (m.StockName ?? "").Trim();
        m.Reason = string.IsNullOrWhiteSpace(m.Reason) ? null : m.Reason.Trim();
        m.Emotion = string.IsNullOrWhiteSpace(m.Emotion) ? null : m.Emotion.Trim();
        m.Review = string.IsNullOrWhiteSpace(m.Review) ? null : m.Review.Trim();
        if (m.TargetPrice <= 0) m.TargetPrice = null;
        if (m.StopPrice <= 0) m.StopPrice = null;
        if (m.TradeDate == default) ModelState.AddModelError(nameof(m.TradeDate), "일자를 입력해 주세요.");
    }
}
