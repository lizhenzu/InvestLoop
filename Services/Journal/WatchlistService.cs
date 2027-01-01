using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

public record RegisterResult(int Registered, IReadOnlyList<string> Skipped, IReadOnlyList<string> Errors);

// 관찰 목록 DB 작업: 미리보기·등록·연결·내림·차수 완료·경고 (판정은 WatchlistParser/WatchlistRules)
public class WatchlistService
{
    public const string DuplicateMessage = "이미 관찰 목록에 있어요";
    public const string LimitMessage = "관찰 중인 종목이 5개예요. 하나를 내린 뒤 등록해 주세요.";

    private readonly AppDbContext _db;

    public WatchlistService(AppDbContext db)
    {
        _db = db;
    }

    // 블록별 읽은 결과. 이미 관찰/매수됨인 종목(또는 같은 글 안에서 두 번 나온 종목)은 오류 "이미 관찰 목록에 있어요"
    public async Task<IReadOnlyList<ParseBlockResult>> PreviewAsync(string text)
    {
        var parsed = WatchlistParser.Parse(text);
        var codes = parsed.Where(r => r.Watch != null).Select(r => r.Watch!.StockCode).Distinct().ToList();
        var active = (await _db.Watchlists.AsNoTracking()
                .Where(w => codes.Contains(w.StockCode) && (w.Status == Watchlist.StatusWatching || w.Status == Watchlist.StatusBought))
                .Select(w => w.StockCode)
                .ToListAsync())
            .ToHashSet();

        var seen = new HashSet<string>();
        return parsed.Select(r =>
        {
            if (r.Watch == null) return r;
            if (active.Contains(r.Watch.StockCode) || !seen.Add(r.Watch.StockCode))
                return r with { Watch = null, Errors = new[] { $"{r.StartLine}번째 줄: {r.Watch.StockName} ({r.Watch.StockCode}) {DuplicateMessage}" } };
            return r;
        }).ToList();
    }

    // 오류 없는 블록만 저장. 등록 후 "관찰"이 5개를 넘게 되면 하나도 등록하지 않는다
    public async Task<RegisterResult> RegisterAsync(string text, DateTime now)
    {
        var parsed = WatchlistParser.Parse(text);
        var preview = await PreviewAsync(text);

        var skipped = new List<string>();
        var errors = new List<string>();
        var ok = new List<ParsedWatch>();
        for (int i = 0; i < preview.Count; i++)
        {
            if (preview[i].Watch != null) ok.Add(preview[i].Watch!);
            else if (parsed[i].Watch != null) skipped.Add(parsed[i].Watch!.StockName);   // 중복이라 건너뜀
            else errors.AddRange(preview[i].Errors);
        }

        if (ok.Count == 0)
            return new RegisterResult(0, skipped, errors);

        int watching = await _db.Watchlists.CountAsync(w => w.Status == Watchlist.StatusWatching);
        if (watching + ok.Count > Watchlist.MaxWatching)
            return new RegisterResult(0, skipped, errors.Append(LimitMessage).ToList());

        foreach (var p in ok)
            _db.Watchlists.Add(ToEntity(p, now));
        await _db.SaveChangesAsync();
        return new RegisterResult(ok.Count, skipped, errors);
    }

    // 읽은 블록 → "관찰" 상태 엔티티 (등록·추천 보류가 같이 씀)
    public static Watchlist ToEntity(ParsedWatch p, DateTime now) => new()
    {
        StockCode = p.StockCode,
        StockName = p.StockName,
        Status = Watchlist.StatusWatching,
        BasisDate = p.BasisDate,
        Score = p.Score,
        ScoreBuffett = p.Buffett,
        ScoreGraham = p.Graham,
        ScoreLynch = p.Lynch,
        ScoreFisher = p.Fisher,
        ScoreBigHand = p.BigHand,
        LynchType = p.LynchType,
        Thesis = p.Thesis,
        StopPrice = p.StopPrice,
        StopCondition = p.StopCondition,
        TargetNote = p.TargetNote,
        MaxWeightPct = p.MaxWeightPct,
        RawText = p.RawText.Length <= 4000 ? p.RawText : p.RawText[..4000],
        CreatedAt = now,
        UpdatedAt = now,
        Tranches = p.Tranches.Select(t => new WatchlistTranche
        {
            Seq = t.Seq,
            Price = t.Price,
            WeightPct = t.WeightPct,
            Condition = t.Condition,
        }).ToList(),
    };

    // 설계서 5.1: "관찰" 항목을 기준일 이후 열린 보유 포지션과 연결하고 추천 계획을 옮긴다. 연결한 개수
    public async Task<int> LinkAsync(DateTime now)
    {
        var watching = await _db.Watchlists.Include(w => w.Tranches)
            .Where(w => w.Status == Watchlist.StatusWatching)
            .ToListAsync();
        if (watching.Count == 0) return 0;

        var codes = watching.Select(w => w.StockCode.Trim()).Distinct().ToList();
        var openPositions = await _db.Positions
            .Where(p => p.Status == Position.StatusOpen && codes.Contains(p.StockCode))
            .ToListAsync();

        int linked = 0;
        foreach (var w in watching)
        {
            var target = WatchlistRules.PickLinkTarget(w, openPositions.Where(p => p.StockCode == w.StockCode.Trim()));
            if (target == null) continue;

            // 그 포지션의 첫 매수 체결가 (가장 이른 매수)
            var firstBuy = (await _db.TradeJournals.AsNoTracking()
                    .Where(t => t.PositionId == target.Id && t.TradeType != "매도")
                    .Select(t => new { t.TradeDate, t.Id, t.UnitPrice })
                    .ToListAsync())
                .OrderBy(t => t.TradeDate).ThenBy(t => t.Id)
                .FirstOrDefault();
            if (firstBuy == null) continue;

            _db.PositionPlanChanges.AddRange(WatchlistRules.ApplyLink(w, target, firstBuy.UnitPrice, now));
            linked++;
        }

        if (linked > 0) await _db.SaveChangesAsync();
        return linked;
    }

    // 내림: 사유 필수, 행은 지우지 않고 상태만 바꾼다
    public async Task DropAsync(int id, string reason, DateTime now)
    {
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) throw new ArgumentException("내림 사유를 적어 주세요.", nameof(reason));
        if (reason.Length > 200) throw new ArgumentException("내림 사유는 200자 이내로 적어 주세요.", nameof(reason));

        var w = await _db.Watchlists.FindAsync(id);
        if (w == null || w.Status == Watchlist.StatusDropped) return;

        w.Status = Watchlist.StatusDropped;
        w.ClosedAt = now;
        w.CloseReason = reason;
        w.UpdatedAt = now;
        await _db.SaveChangesAsync();
    }

    // [이 차수 샀음]
    public async Task MarkTrancheDoneAsync(int trancheId, DateTime now)
    {
        var t = await _db.WatchlistTranches.FindAsync(trancheId);
        if (t == null || t.DoneAt != null) return;

        t.DoneAt = now;
        var w = await _db.Watchlists.FindAsync(t.WatchlistId);
        if (w != null) w.UpdatedAt = now;
        await _db.SaveChangesAsync();
    }

    // [샀음 되돌리기]: 실수로 누른 [이 차수 샀음] 표시를 지운다 (표시만 지움, 매매 기록은 그대로)
    public async Task<(bool Ok, string Message)> UnmarkTrancheDoneAsync(int trancheId, DateTime now)
    {
        var t = await _db.WatchlistTranches.FindAsync(trancheId);
        if (t == null) return (false, "차수를 찾을 수 없어요.");
        var w = await _db.Watchlists.FindAsync(t.WatchlistId);
        if (w == null) return (false, "관찰 항목을 찾을 수 없어요.");

        var check = WatchlistRules.CanUndoTrancheDone(w, t);
        if (!check.Ok) return check;

        t.DoneAt = null;
        w.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return check;
    }

    // 설계서 5.2: 가격 도달(Info)·계획 이탈(Yellow)
    public async Task<IReadOnlyList<Warning>> WarningsAsync(DateTime today)
    {
        var rows = await ItemsAsync(includeDropped: false);
        return rows.Count == 0 ? Array.Empty<Warning>() : WatchlistRules.Warnings(rows);
    }

    // 관찰 항목 + 화면 가격 + 연결 포지션 (관찰 목록 화면과 경고가 같이 씀).
    // 관찰 종목은 갱신 가격만, 매수됨 종목은 1단계 화면 가격(갱신 가격과 마지막 체결가 중 최근 것)
    public async Task<IReadOnlyList<(Watchlist w, Quote? quote, Position? linked)>> ItemsAsync(bool includeDropped)
    {
        var items = await _db.Watchlists.AsNoTracking().Include(w => w.Tranches)
            .Where(w => includeDropped || w.Status == Watchlist.StatusWatching || w.Status == Watchlist.StatusBought)
            .ToListAsync();
        if (items.Count == 0) return Array.Empty<(Watchlist, Quote?, Position?)>();
        foreach (var w in items) w.Tranches = w.Tranches.OrderBy(t => t.Seq).ToList();

        var codes = items.Select(w => w.StockCode.Trim()).Distinct().ToList();
        var prices = await _db.PositionPrices.AsNoTracking().Where(p => codes.Contains(p.StockCode)).ToDictionaryAsync(p => p.StockCode);

        var positionIds = items.Where(w => w.PositionId.HasValue).Select(w => w.PositionId!.Value).Distinct().ToList();
        var positions = await _db.Positions.AsNoTracking().Where(p => positionIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        var lastFills = (await _db.TradeJournals.AsNoTracking()
                .Where(t => t.PositionId != null && positionIds.Contains(t.PositionId.Value))
                .Select(t => new { PositionId = t.PositionId!.Value, t.TradeDate, t.Id, t.UnitPrice })
                .ToListAsync())
            .GroupBy(t => t.PositionId)
            .ToDictionary(g => g.Key, g => g.OrderBy(t => t.TradeDate).ThenBy(t => t.Id).Last());

        var rows = items.Select(w =>
        {
            prices.TryGetValue(w.StockCode.Trim(), out var refreshed);
            Position? linked = w.PositionId.HasValue ? positions.GetValueOrDefault(w.PositionId.Value) : null;
            Quote? quote;
            if (linked != null && lastFills.TryGetValue(linked.Id, out var last))
                quote = PortfolioCalculator.PickPrice(refreshed, last.UnitPrice, last.TradeDate);
            else
                quote = refreshed is { Price: > 0 } ? new Quote(refreshed.Price, refreshed.PricedAt, PortfolioCalculator.SourceRefresh) : null;
            return (w, quote, linked);
        });

        return rows.ToList();
    }
}
