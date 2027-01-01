using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

public record SyncReport(int Created, int Closed, int Deleted, int Conflicts, bool InitialRun);

// 체결(TradeJournals)을 PositionBuilder로 묶어 Positions에 반영한다.
// 계획 값(Thesis, StopPrice 등)은 건드리지 않고, 새로 열린 포지션에만 초안을 넣는다.
public class PositionSyncService
{
    private readonly AppDbContext _db;

    public PositionSyncService(AppDbContext db)
    {
        _db = db;
    }

    // 최초(Positions 0건)면 전체를 변환하고 IsLegacy = true
    public Task<SyncReport> SyncAllAsync(DateTime now) => SyncAsync(null, now);

    public Task<SyncReport> SyncStocksAsync(IEnumerable<string> codes, DateTime now)
        => SyncAsync(codes.Select(c => (c ?? "").Trim()).Where(c => c != "").Distinct().ToList(), now);

    // PositionId가 비어 있는 체결(키움 가져오기 SQL 등)의 종목만
    public async Task<SyncReport> SyncUnassignedAsync(DateTime now)
    {
        var codes = await _db.TradeJournals
            .Where(t => t.PositionId == null)
            .Select(t => t.StockCode)
            .Distinct()
            .ToListAsync();
        return await SyncStocksAsync(codes, now);
    }

    // 화면용: 포지션 Id → 구간 (BoundaryConflict 플래그 포함)
    public async Task<Dictionary<int, Segment>> SegmentsByPositionAsync(string? code = null)
    {
        var query = _db.TradeJournals.AsNoTracking();
        if (code != null)
        {
            var c = code.Trim();
            query = query.Where(t => t.StockCode.Trim() == c);
        }
        var fills = await query.ToListAsync();

        var result = new Dictionary<int, Segment>();
        foreach (var g in fills.GroupBy(t => t.StockCode.Trim()))
            foreach (var seg in PositionBuilder.Build(g.Select(ToFill)))
                if (seg.ExistingPositionId is int id && !result.ContainsKey(id))
                    result[id] = seg;
        return result;
    }

    private async Task<SyncReport> SyncAsync(List<string>? codes, DateTime now)
    {
        bool initialRun = !await _db.Positions.AnyAsync();
        if (initialRun) codes = null;   // 최초 변환은 어떤 경로로 불려도 전체를 한 번에 한다
        if (codes != null && codes.Count == 0) return new SyncReport(0, 0, 0, 0, false);

        // SQL Server에서는 한 트랜잭션으로 묶는다 (InMemory 테스트는 트랜잭션을 지원하지 않음)
        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null;

        var fillQuery = _db.TradeJournals.AsQueryable();
        var positionQuery = _db.Positions.AsQueryable();
        if (codes != null)
        {
            fillQuery = fillQuery.Where(t => codes.Contains(t.StockCode.Trim()));
            positionQuery = positionQuery.Where(p => codes.Contains(p.StockCode));
        }
        var fills = await fillQuery.ToListAsync();
        var positions = await positionQuery.ToListAsync();

        var fillsByCode = fills.GroupBy(t => t.StockCode.Trim()).ToDictionary(g => g.Key, g => g.ToList());
        var positionsById = positions.ToDictionary(p => p.Id);
        var allCodes = fillsByCode.Keys.Union(positions.Select(p => p.StockCode)).Union(codes ?? new List<string>());

        int created = 0, closed = 0, conflicts = 0;
        var used = new HashSet<int>();
        var pending = new List<(Position p, List<TradeJournal> fills, Segment seg)>();   // 새 포지션 (Id는 저장 뒤 정해짐)
        var drafts = new List<(Position p, decimal avg)>();

        foreach (var code in allCodes)
        {
            if (!fillsByCode.TryGetValue(code, out var stockFills)) continue;
            var byId = stockFills.ToDictionary(t => t.Id);

            foreach (var seg in PositionBuilder.Build(stockFills.Select(ToFill)))
            {
                var segFills = seg.FillIds.Select(id => byId[id]).ToList();

                if (seg.ExistingPositionId is int existingId && positionsById.TryGetValue(existingId, out var p))
                {
                    used.Add(existingId);

                    // 경계가 어긋난 구간은 대표가 확인할 때까지 그대로 둔다
                    if (seg.BoundaryConflict)
                    {
                        conflicts++;
                        continue;
                    }

                    bool wasOpen = p.Status == Position.StatusOpen;
                    ApplySegment(p, seg, now);
                    if (wasOpen && p.Status == Position.StatusClosed) closed++;
                    foreach (var t in segFills.Where(t => t.PositionId != p.Id)) t.PositionId = p.Id;
                    if (p.Status == Position.StatusOpen && p.PlanStatus == Position.PlanNone) drafts.Add((p, seg.AvgPrice));
                    continue;
                }

                var fresh = new Position
                {
                    StockCode = code,
                    StockName = segFills[^1].StockName,
                    PlanStatus = Position.PlanNone,
                    IsLegacy = initialRun,
                    CreatedAt = now,
                };
                ApplySegment(fresh, seg, now);
                _db.Positions.Add(fresh);
                pending.Add((fresh, segFills, seg));
                created++;
                if (fresh.Status == Position.StatusOpen) drafts.Add((fresh, seg.AvgPrice));
            }
        }

        // 체결이 하나도 연결되지 않은 포지션은 계획 이력과 함께 지운다.
        // 외래키(NO ACTION) 때문에 이력을 먼저 지워 저장한 뒤 포지션을 지운다.
        var orphanIds = positions.Where(p => !used.Contains(p.Id)).Select(p => p.Id).ToList();
        if (orphanIds.Count > 0)
        {
            _db.PositionPlanChanges.RemoveRange(await _db.PositionPlanChanges.Where(c => orphanIds.Contains(c.PositionId)).ToListAsync());
            await _db.SaveChangesAsync();
            _db.Positions.RemoveRange(positions.Where(p => orphanIds.Contains(p.Id)));
        }

        await _db.SaveChangesAsync();

        foreach (var (p, segFills, _) in pending)
            foreach (var t in segFills) t.PositionId = p.Id;

        foreach (var (p, avg) in drafts)
        {
            PlanRules.ApplyDraft(p, avg, now);
            _db.PositionPlanChanges.Add(PlanRules.DraftChange(p, now));
        }

        await _db.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();

        return new SyncReport(created, closed, orphanIds.Count, conflicts, initialRun);
    }

    // 구간 결과를 포지션 상태에 반영 (계획 값은 건드리지 않음)
    private static void ApplySegment(Position p, Segment seg, DateTime now)
    {
        var status = seg.ClosedAt.HasValue ? Position.StatusClosed : Position.StatusOpen;
        bool changed = p.OpenedAt != seg.OpenedAt || p.ClosedAt != seg.ClosedAt
                       || p.Status != status || p.HasShortage != seg.HasShortage;
        p.OpenedAt = seg.OpenedAt;
        p.ClosedAt = seg.ClosedAt;
        p.Status = status;
        p.HasShortage = seg.HasShortage;
        if (changed) p.UpdatedAt = now;
    }

    private static Fill ToFill(TradeJournal t)
        => new(t.Id, t.TradeDate, t.TradeType != "매도", t.Quantity, t.UnitPrice, t.PositionId);
}
