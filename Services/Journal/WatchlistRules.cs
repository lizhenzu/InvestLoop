using System.Globalization;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

// 관찰 카드의 손절가 표시: Main = 크게 보여 줄 값, Recommended = 옆에 작게 "(추천 …)" (Main과 다를 때만)
public record StopView(decimal? Main, decimal? Recommended);

// 관찰 목록 판정 (DB와 분리된 순수 계산, 설계서 5절): 매수 연결·계획 이탈·가격 도달·경고
public static class WatchlistRules
{
    // "매수됨"이고 연결된 포지션에 손절가가 있으면 포지션 손절가(실제 값), 추천값은 다를 때만 곁들임.
    // 그 밖에는(관찰, 포지션 손절가 없음) 추천값만
    public static StopView StopView(Watchlist w, Position? linked)
    {
        if (w.Status == Watchlist.StatusBought && linked?.StopPrice is decimal actual)
            return new StopView(actual, w.StopPrice is decimal rec && rec != actual ? rec : null);
        return new StopView(w.StopPrice, null);
    }

    public const decimal MinStopGapPct = 5;   // 차수 가격과 손절가의 간격이 이보다 좁으면 경고

    // 손절가가 너무 가까운 차수마다 한 줄. 손절가가 없으면 빈 목록
    public static IReadOnlyList<string> StopGapWarnings(IEnumerable<(int Seq, decimal Price)> tranches, decimal? stop)
    {
        if (stop is not > 0) return Array.Empty<string>();
        return tranches
            .Where(t => t.Price > 0 && (t.Price - stop.Value) / t.Price * 100 < MinStopGapPct)
            .OrderBy(t => t.Seq)
            .Select(t => t.Price <= stop.Value
                ? $"손절 간격 경고: {t.Seq}차 {t.Price.ToString("N0", Inv)}원이 손절가 {stop.Value.ToString("N0", Inv)}원 이하예요"
                : $"손절 간격 좁음: {t.Seq}차 {t.Price.ToString("N0", Inv)}원 → 손절가 {stop.Value.ToString("N0", Inv)}원 ({((t.Price - stop.Value) / t.Price * 100).ToString("0.0", Inv)}%)")
            .ToList();
    }

    public const string FieldDeviation = "계획이탈";
    public const string LinkNote = "관찰 목록에서 가져옴";
    public const int AddConditionMax = 300;

    public const int BuyScore = 20;     // criteria.md 2-1: 20점 이상만 "관심"(조건 충족 시 매수)
    public const int WatchScore = 15;   // 15~19점 "관찰", 14점 이하 "제외" (둘 다 매수 금지)

    public static string GradeLabel(int score)
        => score >= BuyScore ? "관심" : score >= WatchScore ? "관찰 (매수 금지)" : "제외 (매수 금지)";

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // [이 차수 샀음] 표시를 되돌릴 수 있는지. 샀음 표시는 "표시"일 뿐이라 매매 기록은 건드리지 않는다.
    // 단, 포지션과 연결된 1차는 실제 매수가 근거(연결할 때 자동 표시)라서 되돌리지 못하게 막는다.
    public static (bool Ok, string Message) CanUndoTrancheDone(Watchlist w, WatchlistTranche t)
    {
        if (t.DoneAt == null) return (false, $"{t.Seq}차는 샀음 표시가 없어요.");
        if (w.Status == Watchlist.StatusDropped) return (false, "내린 항목은 바꿀 수 없어요.");
        if (t.Seq == 1 && w.Status == Watchlist.StatusBought && w.PositionId.HasValue)
            return (false, "1차는 실제 매수 기록과 연결돼 있어서 되돌릴 수 없어요.");
        return (true, $"{t.Seq}차 샀음 표시를 되돌렸어요.");
    }

    // 같은 종목의 보유 중 포지션 중 OpenedAt ≥ 기준일인 것 가운데 가장 이른 것. 없으면 null (기준일 전에 산 포지션은 연결 안 함)
    public static Position? PickLinkTarget(Watchlist w, IEnumerable<Position> openPositionsSameCode)
        => openPositionsSameCode
            .Where(p => p.Status == Position.StatusOpen && p.OpenedAt.Date >= w.BasisDate.Date)
            .OrderBy(p => p.OpenedAt).ThenBy(p => p.Id)
            .FirstOrDefault();

    // (첫 매수가 ÷ 1차 가격 − 1) × 100, 소수 둘째 자리 반올림. 1차가 없으면 null
    public static decimal? DeviationPct(decimal firstBuyPrice, decimal? firstTranchePrice)
        => firstTranchePrice is > 0
            ? Math.Round((firstBuyPrice / firstTranchePrice.Value - 1) * 100, 2, MidpointRounding.AwayFromZero)
            : null;

    // 2차 이후 차수와 손절조건 요약 (포지션 AddCondition용, 300자 제한).
    // 조건은 바로 앞 차수와 다를 때만 붙인다 (같은 조건을 반복하지 않게).
    public static string AddConditionSummary(Watchlist w)
    {
        var parts = new List<string>();
        string? prevCondition = w.Tranches.FirstOrDefault(t => t.Seq == 1)?.Condition;
        foreach (var t in w.Tranches.Where(t => t.Seq >= 2).OrderBy(t => t.Seq))
        {
            bool showCondition = !string.IsNullOrWhiteSpace(t.Condition) && t.Condition != prevCondition;
            parts.Add($"{t.Seq}차 {t.Price.ToString("N0", Inv)}" + (showCondition ? $"({t.Condition})" : ""));
            prevCondition = t.Condition;
        }
        if (!string.IsNullOrWhiteSpace(w.StopCondition))
            parts.Add($"손절조건: {w.StopCondition}");

        var summary = string.Join(" · ", parts);
        return summary.Length <= AddConditionMax ? summary : summary[..(AddConditionMax - 1)] + "…";
    }

    // 설계서 5.1의 1~5: 관찰 항목을 포지션에 연결하고, 계획이 "확인"이 아니면 추천 계획을 옮긴다.
    // 돌려준 이력은 호출자가 저장한다.
    public static IReadOnlyList<PositionPlanChange> ApplyLink(Watchlist w, Position p, decimal firstBuyPrice, DateTime now)
    {
        var changes = new List<PositionPlanChange>();
        var first = w.Tranches.FirstOrDefault(t => t.Seq == 1);

        // 1~3. 연결, 첫 매수가·이탈 %, 1차 완료
        w.Status = Watchlist.StatusBought;
        w.PositionId = p.Id;
        w.FirstBuyPrice = firstBuyPrice;
        w.DeviationPct = DeviationPct(firstBuyPrice, first?.Price);
        if (first is { DoneAt: null }) first.DoneAt = now;
        w.UpdatedAt = now;

        string? keptStopNote = null;

        // 4. 대표가 확인한 계획은 덮어쓰지 않는다. 추천에 값이 있는 항목만 옮긴다(비어 있으면 기존 초안 유지)
        if (p.PlanStatus != Position.PlanConfirmed)
        {
            void Track(string field, string? oldValue, string? newValue)
            {
                if (oldValue == newValue) return;
                changes.Add(Change(p, now, field, oldValue, newValue, LinkNote));
            }

            if (w.StopPrice.HasValue)
            {
                // 계획보다 비싸게 산 종목은 더 엄격한(높은) 손절가를 쓴다: max(기존, 추천)
                if (w.DeviationPct > 0 && p.StopPrice > w.StopPrice)
                {
                    keptStopNote = $"손절가는 기존 {p.StopPrice.Value.ToString("N0", Inv)}원 유지(추천 {w.StopPrice.Value.ToString("N0", Inv)}원)";
                }
                else
                {
                    Track(nameof(Position.StopPrice), Num(p.StopPrice), Num(w.StopPrice));
                    p.StopPrice = w.StopPrice;
                }
            }
            if (w.MaxWeightPct.HasValue)
            {
                Track(nameof(Position.MaxWeightPct), Num(p.MaxWeightPct), Num(w.MaxWeightPct));
                p.MaxWeightPct = w.MaxWeightPct;
            }
            if (!string.IsNullOrWhiteSpace(w.Thesis))
            {
                Track(nameof(Position.Thesis), p.Thesis, w.Thesis);
                p.Thesis = w.Thesis;
            }
            if (!string.IsNullOrWhiteSpace(w.LynchType))
            {
                Track(nameof(Position.LynchType), p.LynchType, w.LynchType);
                p.LynchType = w.LynchType;
            }
            Track(nameof(Position.Score), p.Score?.ToString(Inv), w.Score.ToString(Inv));
            p.Score = w.Score;

            var add = AddConditionSummary(w);
            if (add.Length > 0)
            {
                Track(nameof(Position.AddCondition), p.AddCondition, add);
                p.AddCondition = add;
            }

            if (p.PlanStatus != Position.PlanDraft)
            {
                Track(nameof(Position.PlanStatus), p.PlanStatus, Position.PlanDraft);
                p.PlanStatus = Position.PlanDraft;
            }
            if (changes.Count > 0) p.UpdatedAt = now;
        }

        // 5. 계획보다 비싸게 산 경우 이탈 기록
        if (w.DeviationPct > 0 && first != null)
        {
            changes.Add(Change(p, now, FieldDeviation, Num(first.Price), Num(firstBuyPrice),
                $"1차 {first.Price.ToString("N0", Inv)}원 계획, {firstBuyPrice.ToString("N0", Inv)}원 매수 ({SignedPct1(w.DeviationPct.Value)})"
                + (keptStopNote != null ? " · " + keptStopNote : "")));
        }

        return changes;
    }

    // 아직 사지 않은(DoneAt 없음) 차수 중 화면 가격 ≤ 차수 가격인 것 가운데 가장 깊은(가장 싼) 차수. 가격이 없으면 null
    public static WatchlistTranche? DeepestHit(Watchlist w, Quote? quote)
    {
        if (quote is not { Price: > 0 }) return null;
        return w.Tranches
            .Where(t => t.DoneAt == null && quote.Price <= t.Price)
            .OrderBy(t => t.Price).ThenByDescending(t => t.Seq)
            .FirstOrDefault();
    }

    // 설계서 5.2: 가격 도달(Info, 종목당 1줄)과 계획 이탈(Yellow). Yellow → Info 순서
    public static IReadOnlyList<Warning> Warnings(IEnumerable<(Watchlist w, Quote? quote, Position? linked)> items)
    {
        var list = new List<Warning>();
        foreach (var (w, quote, linked) in items)
        {
            bool active = w.Status is Watchlist.StatusWatching or Watchlist.StatusBought;

            if (w.Status == Watchlist.StatusBought && w.DeviationPct > 0
                && linked is { Status: Position.StatusOpen } && linked.PlanStatus != Position.PlanConfirmed)
            {
                var first = w.Tranches.FirstOrDefault(t => t.Seq == 1);
                list.Add(new Warning(WarnLevel.Yellow, "PlanDeviation", linked.Id,
                    $"{w.StockName}: 1차 계획보다 {SignedPct1(w.DeviationPct.Value)} 비싸게 삼 " +
                    $"({first?.Price.ToString("N0", Inv) ?? "–"} → {w.FirstBuyPrice?.ToString("N0", Inv) ?? "–"})"));
            }

            var hit = active ? DeepestHit(w, quote) : null;
            if (hit != null)
            {
                string text = $"{w.StockName} {hit.Seq}차 {hit.Price.ToString("N0", Inv)}원 도달 (현재 {quote!.Price.ToString("N0", Inv)})";
                // 20점 미만은 가격에 닿아도 매수 신호가 아니다. " (현재" 뒤에 붙여야 홈 할 일 키가 유지된다
                if (w.Score < BuyScore) text += $" · {w.Score}/25 {GradeLabel(w.Score)}, 재평가 필요";
                if (!string.IsNullOrWhiteSpace(hit.Condition)) text += $" · 조건: {hit.Condition}";
                list.Add(new Warning(WarnLevel.Info, "WatchPriceHit", linked?.Id, text));
            }
        }
        return PortfolioCalculator.Merge(list);
    }

    static PositionPlanChange Change(Position p, DateTime now, string field, string? oldValue, string? newValue, string note) => new()
    {
        PositionId = p.Id,
        ChangedAt = now,
        Field = field,
        OldValue = oldValue,
        NewValue = newValue,
        Note = note,
        IsStopLowered = false,   // 추천 계획을 옮긴 것이라 손절가 하향으로 세지 않는다
    };

    static string? Num(decimal? v) => v?.ToString("0.##", Inv);

    static string SignedPct1(decimal v)
    {
        var r = Math.Round(v, 1, MidpointRounding.AwayFromZero);
        return (r > 0 ? "+" : "") + r.ToString("0.0", Inv) + "%";
    }
}
