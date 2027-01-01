using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

// 추천 블록 하나의 상태 (설계서 4.2)
public enum RecState
{
    Pending,          // 대기: [관찰 시작] [보류]
    Done,             // 처리함: 같은 종목코드·같은 기준일 행이 Watchlists 에 있음 (상태 무관)
    AlreadyWatching,  // 이미 관찰 중: 같은 종목이 관찰/매수됨 (기준일 다름)
    Replaced,         // 대체됨: 같은 종목이 더 최신 파일에서 대기
    Error,            // 형식 오류
}

public record RecItem(string File, DateTime FileDate, string? Summary, ParseBlockResult Block, RecState State, bool Holding, string? Note);

// 블록이 하나도 없는 추천 파일 ("이번 주 추천 없음" + 요약으로 표시)
public record RecEmptyFile(RecommendationFile File, string? Summary);

public record RecInbox(IReadOnlyList<RecItem> Items, string? Error, DateTime? LastDate, IReadOnlyList<RecommendationFile> Files,
    IReadOnlyList<RecEmptyFile> EmptyFiles)
{
    public IReadOnlyList<RecItem> Pending => Items.Where(i => i.State == RecState.Pending).ToList();
    public int PendingCount => Items.Count(i => i.State == RecState.Pending);
}

public record RecResult(bool Ok, string Message);

// 추천 파일(GitHub) + 관찰 목록·포지션(DB) → 블록별 상태 판정, [관찰 시작]·[보류]
public class RecommendationService
{
    public const string NotFoundMessage = "추천을 찾지 못했어요";
    public const string HoldPrefix = "추천 보류: ";
    const int CloseReasonMax = 200;   // Watchlists.CloseReason 컬럼 길이

    private readonly AppDbContext _db;
    private readonly IRecommendationSource _source;
    private readonly WatchlistService _watch;

    public RecommendationService(AppDbContext db, IRecommendationSource source, WatchlistService watch)
    {
        _db = db;
        _source = source;
        _watch = watch;
    }

    public async Task<RecInbox> InboxAsync(DateTime today, bool refresh)
    {
        var feed = await _source.GetAsync(today, refresh, CancellationToken.None);
        if (feed.Files.Count == 0)
            return new RecInbox(Array.Empty<RecItem>(), feed.Error, feed.LastDate, feed.Files, Array.Empty<RecEmptyFile>());

        var rows = await _db.Watchlists.AsNoTracking()
            .Select(w => new { w.StockCode, w.BasisDate, w.Status })
            .ToListAsync();
        var done = rows.Select(r => (Code: r.StockCode.Trim(), r.BasisDate.Date)).ToHashSet();
        var active = rows.Where(r => r.Status is Watchlist.StatusWatching or Watchlist.StatusBought)
            .Select(r => r.StockCode.Trim()).ToHashSet();
        var holding = (await _db.Positions.AsNoTracking()
                .Where(p => p.Status == Position.StatusOpen)
                .Select(p => p.StockCode)
                .ToListAsync())
            .Select(c => c.Trim()).ToHashSet();

        // 파일은 최신 순으로 훑는다 → 먼저 대기가 된 종목이 최신 추천 (소스 순서와 상관없이 같은 규칙으로 다시 정렬)
        var pendingCodes = new HashSet<string>();
        var items = new List<RecItem>();
        var emptyFiles = new List<RecEmptyFile>();
        foreach (var file in RecommendationOrder.NewestFirst(feed.Files, f => f.Name, f => f.Date))
        {
            string? summary = Summary(file.Text);
            var blocks = WatchlistParser.Parse(file.Text);
            if (blocks.Count == 0) emptyFiles.Add(new RecEmptyFile(file, summary));   // 블록 0개도 정상 (추천 없음)
            foreach (var block in blocks)
            {
                var w = block.Watch;
                if (w == null)
                {
                    items.Add(new RecItem(file.Name, file.Date, summary, block, RecState.Error, false, string.Join(" / ", block.Errors)));
                    continue;
                }

                RecState state;
                string? note = null;
                if (done.Contains((w.StockCode, w.BasisDate.Date))) state = RecState.Done;
                else if (active.Contains(w.StockCode)) { state = RecState.AlreadyWatching; note = "이미 관찰 목록에 있는 종목이에요"; }
                else if (pendingCodes.Contains(w.StockCode)) { state = RecState.Replaced; note = "새 추천으로 대체됨"; }
                else { state = RecState.Pending; pendingCodes.Add(w.StockCode); }

                items.Add(new RecItem(file.Name, file.Date, summary, block, state, holding.Contains(w.StockCode), note));
            }
        }

        return new RecInbox(items, feed.Error, feed.LastDate, feed.Files, emptyFiles);
    }

    // 오늘 점검 "새 추천 N개" 줄: 캐시를 쓰고(소스가 10분 캐시), 읽기 실패·예외면 0 (화면은 정상)
    public async Task<int> PendingCountAsync(DateTime today)
    {
        try
        {
            var inbox = await InboxAsync(today, refresh: false);
            return inbox.Error == null ? inbox.PendingCount : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // [관찰 시작]: 서버가 추천 파일을 다시 읽어 그 블록 원문으로 기존 등록 → 연결 (5개 제한·중복 규칙 그대로)
    public async Task<RecResult> AcceptAsync(string file, string code, DateTime now)
    {
        var (item, refusal) = await FindPendingAsync(file, code, now);
        if (item == null) return new RecResult(false, refusal!);

        var w = item.Block.Watch!;
        var result = await _watch.RegisterAsync(w.RawText, now);
        if (result.Registered == 0)
        {
            var why = result.Errors.Count > 0 ? string.Join(" / ", result.Errors)
                : result.Skipped.Count > 0 ? WatchlistService.DuplicateMessage
                : "등록하지 못했어요";
            return new RecResult(false, $"{w.StockName}: {why}");
        }

        int linked = await _watch.LinkAsync(now);
        return new RecResult(true, $"{w.StockName}을(를) 관찰 목록에 올렸어요." + (linked > 0 ? " 이미 보유 중이라 매수됨으로 연결했어요." : ""));
    }

    // [보류]: 같은 블록으로 "내림" 행을 남긴다 (5개 제한에 세지 않음)
    public async Task<RecResult> HoldAsync(string file, string code, string reason, DateTime now)
    {
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) return new RecResult(false, "보류 사유를 적어 주세요.");
        if (reason.Length > 200) return new RecResult(false, "보류 사유는 200자 이내로 적어 주세요.");

        var (item, refusal) = await FindPendingAsync(file, code, now);
        if (item == null) return new RecResult(false, refusal!);

        var entity = WatchlistService.ToEntity(item.Block.Watch!, now);
        entity.Status = Watchlist.StatusDropped;
        entity.ClosedAt = now;
        var closeReason = HoldPrefix + reason;
        entity.CloseReason = closeReason.Length <= CloseReasonMax ? closeReason : closeReason[..(CloseReasonMax - 1)] + "…";
        _db.Watchlists.Add(entity);
        await _db.SaveChangesAsync();
        return new RecResult(true, $"{item.Block.Watch!.StockName} 추천을 보류했어요.");
    }

    private async Task<(RecItem? Item, string? Refusal)> FindPendingAsync(string file, string code, DateTime now)
    {
        var inbox = await InboxAsync(now.Date, refresh: false);
        var item = inbox.Items.FirstOrDefault(i => i.File == file && i.Block.Watch?.StockCode == (code ?? "").Trim());
        if (item == null) return (null, NotFoundMessage);
        return item.State switch
        {
            RecState.Pending => (item, null),
            RecState.Done => (null, "이미 처리한 추천이에요"),
            RecState.AlreadyWatching => (null, "이미 관찰 목록에 있는 종목이에요"),
            RecState.Replaced => (null, "더 새 추천이 있어요. 최신 추천에서 눌러 주세요"),
            _ => (null, "형식 오류가 있는 추천이에요"),
        };
    }

    // 파일의 "요약:" 줄 (없으면 null)
    internal static string? Summary(string text)
    {
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("요약:") || line.StartsWith("요약 :"))
            {
                var v = line[(line.IndexOf(':') + 1)..].Trim();
                return v.Length > 0 ? v : null;
            }
        }
        return null;
    }
}
