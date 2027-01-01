namespace MyAsset.Services.Journal;

// 체결 한 줄 (TradeJournals에서 계산에 필요한 값만)
public record Fill(int Id, DateTime Date, bool IsBuy, int Qty, decimal Price, int? PositionId);

// 매도 체결 하나의 실현 손익 (기록보다 많이 판 부족분은 제외). MatchedQty = 부족분을 뺀 매도 수량
public record SellResult(int FillId, DateTime Date, decimal Realized, int MatchedQty);

// 포지션 구간 = 보유 0주에서 시작해 다시 0주가 될 때까지의 체결 묶음
public record Segment(
    IReadOnlyList<int> FillIds, DateTime OpenedAt, DateTime? ClosedAt,
    int HoldQty, decimal AvgPrice, decimal Realized, decimal SoldCost, bool HasShortage,
    int? ExistingPositionId, bool BoundaryConflict,
    IReadOnlyList<SellResult> Sells, decimal LastFillPrice, DateTime LastFillDate);

// 한 종목의 체결을 포지션 구간으로 나눈다 (DB와 분리된 순수 계산)
// 평균단가·실현손익은 TradeJournalAnalysis.Build와 같은 이동평균법이다.
public static class PositionBuilder
{
    public static IReadOnlyList<Segment> Build(IEnumerable<Fill> fills)
    {
        var drafts = new List<Draft>();
        Draft? open = null;
        int hold = 0;
        decimal avg = 0;

        foreach (var f in fills.OrderBy(f => f.Date).ThenBy(f => f.Id))
        {
            // 규칙 1·5: 보유 0주에서 들어온 체결은 새 구간을 연다
            if (open == null)
            {
                open = new Draft { OpenedAt = f.Date };
                drafts.Add(open);
            }

            open.Fills.Add(f);

            if (f.IsBuy)
            {
                avg = (avg * hold + f.Price * f.Qty) / (hold + f.Qty);
                hold += f.Qty;
            }
            else
            {
                // 규칙 4: 보유보다 많이 팔면 보유분만 손익에 넣고 부족 표시
                int matched = Math.Min(f.Qty, hold);
                decimal realized = (f.Price - avg) * matched;
                if (f.Qty > matched) open.HasShortage = true;
                open.Realized += realized;
                open.SoldCost += avg * matched;   // 판 수량의 매수 원가 (정리된 포지션 수익률 분모)
                open.Sells.Add(new SellResult(f.Id, f.Date, realized, matched));
                hold -= matched;
                if (hold == 0) avg = 0;
            }

            open.HoldQty = hold;
            open.AvgPrice = avg;

            // 규칙 3: 보유가 0주가 되면 그 날 정리
            if (hold == 0)
            {
                open.ClosedAt = f.Date;
                open = null;
            }
        }

        MarkPositionIds(drafts);

        return drafts.Select(d =>
        {
            var last = d.Fills[^1];
            return new Segment(
                d.Fills.Select(f => f.Id).ToList(), d.OpenedAt, d.ClosedAt,
                d.HoldQty, d.AvgPrice, d.Realized, d.SoldCost, d.HasShortage,
                d.ExistingPositionId, d.BoundaryConflict,
                d.Sells, last.Price, last.Date);
        }).ToList();
    }

    // 구간에 이미 붙어 있는 PositionId를 찾고, 경계가 어긋난 구간을 표시한다
    static void MarkPositionIds(List<Draft> drafts)
    {
        foreach (var d in drafts)
        {
            var ids = d.Fills.Where(f => f.PositionId.HasValue).Select(f => f.PositionId!.Value).Distinct().ToList();
            if (ids.Count > 0) d.ExistingPositionId = ids[0];
            if (ids.Count > 1) d.BoundaryConflict = true;
        }

        // 같은 PositionId가 두 구간 이상에 나타나면 모두 경계 확인 필요
        var split = drafts
            .SelectMany(d => d.Fills.Where(f => f.PositionId.HasValue).Select(f => f.PositionId!.Value).Distinct().Select(id => (id, d)))
            .GroupBy(x => x.id)
            .Where(g => g.Select(x => x.d).Distinct().Count() > 1)
            .SelectMany(g => g.Select(x => x.d));
        foreach (var d in split) d.BoundaryConflict = true;
    }

    sealed class Draft
    {
        public List<Fill> Fills { get; } = new();
        public List<SellResult> Sells { get; } = new();
        public DateTime OpenedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public int HoldQty { get; set; }
        public decimal AvgPrice { get; set; }
        public decimal Realized { get; set; }
        public decimal SoldCost { get; set; }
        public bool HasShortage { get; set; }
        public int? ExistingPositionId { get; set; }
        public bool BoundaryConflict { get; set; }
    }
}
