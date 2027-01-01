using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

public record RefreshResult(int Saved, IReadOnlyList<string> FailedNames, IReadOnlyList<string> SkippedNames);

// 보유 중 포지션의 종목, 관찰 목록의 "관찰" 종목, 사고 싶은 가격이 있는 북마크 종목, 켜 둔 가격 알림 종목의 현재가를 받아 PositionPrices에 덮어쓴다.
// 한 종목이 실패해도 나머지는 저장한다. 임시코드(X-)는 조회하지 않는다.
public class PriceRefreshService
{
    public const string TemporaryCodePrefix = "X-";

    private readonly AppDbContext _db;
    private readonly IPriceSource _source;

    public PriceRefreshService(AppDbContext db, IPriceSource source)
    {
        _db = db;
        _source = source;
    }

    // 외부 요청 사이 간격 (테스트에서는 0)
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(300);

    public async Task<RefreshResult> RefreshOpenPositionsAsync(DateTime now, CancellationToken ct)
    {
        // 대상 = 보유 포지션 종목 ∪ 관찰 목록의 "관찰" 종목 (코드 중복 제거, 보유 쪽 이름 우선)
        var held = await _db.Positions
            .Where(p => p.Status == Position.StatusOpen)
            .Select(p => new { p.StockCode, p.StockName })
            .ToListAsync(ct);
        var watching = await _db.Watchlists
            .Where(w => w.Status == Watchlist.StatusWatching)
            .Select(w => new { w.StockCode, w.StockName })
            .ToListAsync(ct);
        // 사고 싶은 가격을 적어 둔 매수 북마크 종목 (홈 "북마크 가격 도달" 할 일에 씀)
        var bookmarked = await _db.StockBookmarks
            .Where(b => b.WaitPrice > 0)
            .Select(b => new { b.StockCode, b.StockName })
            .ToListAsync(ct);
        // 켜 둔 가격 알림 종목 (보통 보유 종목이지만, 다 판 뒤에도 알림이 남아 있으면 받는다)
        var alerted = await _db.PriceAlerts
            .Where(a => a.IsActive)
            .Select(a => new { a.StockCode, a.StockName })
            .ToListAsync(ct);
        var stocks = held.Concat(watching).Concat(bookmarked).Concat(alerted)
            .GroupBy(p => p.StockCode.Trim())
            .Select(g => (Code: g.Key, Name: g.First().StockName))
            .OrderBy(s => s.Code)
            .ToList();

        var existing = await _db.PositionPrices.ToDictionaryAsync(p => p.StockCode, ct);
        var failed = new List<string>();
        var skipped = new List<string>();
        int saved = 0;
        bool first = true;

        foreach (var (code, name) in stocks)
        {
            if (code.StartsWith(TemporaryCodePrefix, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(name);
                continue;
            }

            if (!first && Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            first = false;

            PriceQuote? quote;
            try
            {
                quote = await _source.GetPriceAsync(code, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                quote = null;   // 네트워크 오류·시간 초과 등은 그 종목만 실패로 센다
            }

            if (quote is not { Price: > 0 })
            {
                failed.Add(name);
                continue;
            }

            if (!existing.TryGetValue(code, out var row))
            {
                row = new PositionPrice { StockCode = code };
                _db.PositionPrices.Add(row);
                existing[code] = row;
            }
            row.Price = quote.Price;
            row.PricedAt = quote.TradedAt ?? now;   // 거래 시각을 주면 그 시각 (휴장일에 갱신해도 실제 가격 날짜)
            row.Source = _source.Name;
            saved++;
        }

        await _db.SaveChangesAsync(ct);
        return new RefreshResult(saved, failed, skipped);
    }
}
