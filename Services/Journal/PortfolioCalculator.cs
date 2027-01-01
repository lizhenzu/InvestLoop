using MyAsset.Models;

namespace MyAsset.Services.Journal;

// 화면에 쓰는 가격. Source: "갱신"(PositionPrices) | "체결"(마지막 체결가)
public record Quote(decimal Price, DateTime AsOf, string Source);

// 보유 포지션 표의 한 줄
public record HoldingRow(Position Position, int Qty, decimal AvgPrice, Quote? Quote,
    decimal MarketValue, decimal? UnrealizedPct, decimal? WeightPct,
    decimal? ToStopPct, decimal? ToTargetPct, int DaysHeld, bool PriceStale, int StopLoweredCount,
    string WeightBasis);

// 포트폴리오 지표 6개 (+ 가격 없는 종목 수, 비중 기준)
public record PortfolioKpis(decimal TotalValue, decimal Unrealized, decimal? UnrealizedPct,
    decimal RealizedThisYear, decimal? CashPct, decimal? WinRate, decimal? PayoffRatio, int NoPriceCount,
    string WeightBasis, int WinSellCount, int SellCount);

// 표시 순서도 이 순서 (Red → Yellow → Info). Info = 관찰 목록 가격 도달 같은 "기회"
public enum WarnLevel { Red, Yellow, Info }

public record Warning(WarnLevel Level, string Kind, int? PositionId, string Text);

// 가격 선택·보유 행·지표·경고 (DB와 분리된 순수 계산, 스펙 6절·7.2)
public static class PortfolioCalculator
{
    public const int PriceStaleDays = 3;
    public const int CashStaleDays = 7;
    public const decimal NearStopPct = 5m;

    public const string SourceRefresh = "갱신";
    public const string SourceFill = "체결";

    // 비중 분모: 예수금이 있으면 계좌 총액(주식 + 예수금), 없으면 주식 평가금액 합계
    public const string WeightBasisAccount = "계좌";
    public const string WeightBasisStocks = "주식";

    public static string WeightBasisOf(CashBalance? cash) => cash != null ? WeightBasisAccount : WeightBasisStocks;

    // 갱신 가격과 마지막 체결가 중 날짜가 더 최근인 쪽. 같은 날이면 갱신 가격
    public static Quote? PickPrice(PositionPrice? refreshed, decimal lastFillPrice, DateTime lastFillDate)
    {
        bool hasFill = lastFillPrice > 0;
        if (refreshed != null && (!hasFill || refreshed.PricedAt.Date >= lastFillDate.Date))
            return new Quote(refreshed.Price, refreshed.PricedAt, SourceRefresh);
        if (hasFill)
            return new Quote(lastFillPrice, lastFillDate, SourceFill);
        return null;
    }

    public static bool IsStale(DateTime asOf, DateTime today) => (today.Date - asOf.Date).TotalDays > PriceStaleDays;

    // 평가금액 큰 순 (= 비중 큰 순)
    public static IReadOnlyList<HoldingRow> Holdings(IEnumerable<(Position p, Segment s, PositionPrice? price, int stopLowered)> open,
                                                     CashBalance? cash, DateTime today)
    {
        var items = open.Select(o =>
        {
            var quote = PickPrice(o.price, o.s.LastFillPrice, o.s.LastFillDate);
            decimal value = (quote?.Price ?? o.s.AvgPrice) * o.s.HoldQty;
            return (o.p, o.s, quote, value, o.stopLowered);
        }).ToList();

        decimal total = items.Sum(i => i.value) + (cash?.Amount ?? 0);
        string basis = WeightBasisOf(cash);

        return items
            .Select(i =>
            {
                decimal? price = i.quote?.Price;
                decimal avg = i.s.AvgPrice;
                return new HoldingRow(
                    i.p, i.s.HoldQty, avg, i.quote, i.value,
                    UnrealizedPct: price.HasValue && avg > 0 ? (price.Value - avg) / avg * 100 : null,
                    WeightPct: total > 0 ? i.value / total * 100 : null,
                    ToStopPct: price > 0 && i.p.StopPrice.HasValue ? (price.Value - i.p.StopPrice.Value) / price.Value * 100 : null,
                    ToTargetPct: price > 0 && i.p.TargetPrice.HasValue ? (i.p.TargetPrice.Value - price.Value) / price.Value * 100 : null,
                    DaysHeld: (today.Date - i.p.OpenedAt.Date).Days,
                    PriceStale: i.quote != null && IsStale(i.quote.AsOf, today),
                    StopLoweredCount: i.stopLowered,
                    WeightBasis: basis);
            })
            .OrderByDescending(r => r.MarketValue)
            .ToList();
    }

    public static PortfolioKpis Kpis(IReadOnlyList<HoldingRow> rows, IEnumerable<Segment> allSegments,
                                     CashBalance? cash, DateTime today)
    {
        var segments = allSegments.ToList();
        decimal total = rows.Sum(r => r.MarketValue) + (cash?.Amount ?? 0);

        // 가격 없는 종목은 평균단가로 평가했으니 평가손익 0으로 들어간다
        decimal unrealized = rows.Where(r => r.Quote != null).Sum(r => (r.Quote!.Price - r.AvgPrice) * r.Qty);
        decimal cost = rows.Sum(r => r.AvgPrice * r.Qty);

        decimal realizedThisYear = segments.SelectMany(s => s.Sells).Where(x => x.Date.Year == today.Year).Sum(x => x.Realized);

        // 승률·손익비 (매도 기준): 모든 포지션(보유 중 포함)의 매도 중 부족분을 뺀 수량이 있는 매도.
        // 기록 부족 매도도 부족분을 뺀 손익으로 포함한다 (분석 화면 TradeJournalAnalysis와 같은 기준)
        var sells = segments.SelectMany(s => s.Sells).Where(x => x.MatchedQty > 0).ToList();
        var wins = sells.Where(x => x.Realized > 0).Select(x => x.Realized).ToList();
        var losses = sells.Where(x => x.Realized < 0).Select(x => x.Realized).ToList();

        return new PortfolioKpis(
            TotalValue: total,
            Unrealized: unrealized,
            UnrealizedPct: cost > 0 ? unrealized / cost * 100 : null,
            RealizedThisYear: realizedThisYear,
            CashPct: cash != null && total > 0 ? cash.Amount / total * 100 : null,
            WinRate: sells.Count > 0 ? (decimal)wins.Count / sells.Count * 100 : null,
            PayoffRatio: wins.Count > 0 && losses.Count > 0 ? wins.Average() / Math.Abs(losses.Average()) : null,
            NoPriceCount: rows.Count(r => r.Quote == null),
            WeightBasis: WeightBasisOf(cash),
            WinSellCount: wins.Count,
            SellCount: sells.Count);
    }

    // 여러 경고 목록을 합쳐 Red → Yellow → Info 순으로 (같은 등급 안에서는 넘겨준 순서 유지)
    public static IReadOnlyList<Warning> Merge(params IEnumerable<Warning>[] lists)
        => lists.SelectMany(l => l).OrderBy(w => w.Level).ToList();

    // Red 먼저, 같은 등급은 표 순서 (가격 오래됨 묶음·예수금 경고는 맨 뒤)
    public static IReadOnlyList<Warning> Warnings(IReadOnlyList<HoldingRow> rows, CashBalance? cash, DateTime today)
    {
        var list = new List<Warning>();

        foreach (var r in rows)
        {
            var p = r.Position;
            string staleNote = r.PriceStale ? " (가격 확인 필요)" : "";
            string basisNote = r.WeightBasis == WeightBasisStocks ? " (예수금 제외, 주식 합계 기준)" : "";

            if (r.ToStopPct <= 0)
                list.Add(new Warning(WarnLevel.Red, "BelowStop", p.Id, $"{p.StockName}: 손절가 아래{staleNote}"));
            if (r.WeightPct.HasValue && p.MaxWeightPct.HasValue && r.WeightPct > p.MaxWeightPct)
                list.Add(new Warning(WarnLevel.Red, "OverWeight", p.Id,
                    $"{p.StockName}: 비중 {r.WeightPct:0.#}%가 최대 비중 {p.MaxWeightPct:0.#}%를 넘었어요{basisNote}{staleNote}"));
            if (r.ToStopPct > 0 && r.ToStopPct <= NearStopPct)
                list.Add(new Warning(WarnLevel.Yellow, "NearStop", p.Id, $"{p.StockName}: 손절가까지 {r.ToStopPct:0.#}%"));
            if (r.StopLoweredCount > 0)
                list.Add(new Warning(WarnLevel.Yellow, "StopLowered", p.Id, $"{p.StockName}: 손절가 하향 {r.StopLoweredCount}회"));
            if (p.PlanStatus == Position.PlanDraft)
                list.Add(new Warning(WarnLevel.Yellow, "Draft", p.Id, $"{p.StockName}: 계획이 초안 상태예요"));
        }

        // 가격 오래됨은 종목마다 띄우지 않고 한 줄로 묶는다
        int staleCount = rows.Count(r => r.PriceStale);
        if (staleCount > 0)
            list.Add(new Warning(WarnLevel.Yellow, "StalePrices", null, $"가격이 오래된 종목 {staleCount}개 (현재가 갱신을 눌러 주세요)"));

        if (cash == null)
            list.Add(new Warning(WarnLevel.Yellow, "NoCash", null, "예수금을 입력해 주세요 (지금 비중은 주식 합계 기준이에요)"));
        else if ((today.Date - cash.AsOfDate.Date).TotalDays > CashStaleDays)
            list.Add(new Warning(WarnLevel.Yellow, "CashStale", null, $"예수금 입력이 {CashStaleDays}일 넘게 지났어요"));

        // OrderBy는 안정 정렬이라 같은 등급 안에서는 넣은 순서가 유지된다
        return list.OrderBy(w => w.Level).ToList();
    }
}
