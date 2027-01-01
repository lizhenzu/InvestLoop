using System.Globalization;
using System.Text.RegularExpressions;
using MyAsset.Models;
using MyAsset.Services.Journal;

namespace MyAsset.Services.Home;

// 하루 흐름 단계 (HomeTask.Stage 와 같은 숫자)
public enum TodayStage { Pre = 0, Market = 1, Post = 2, Weekend = 3 }

// 자동 = 매매일지·추천에서 생김 / 매일 = 기본 반복 / 직접 = 대표가 추가
public enum TaskKind { Auto, Routine, Manual }

public enum TaskTone { None, Risk, Warn, Info }

// 할 일 옆 버튼이 갈 곳 (화면에서 Url.Action 으로 바꾼다)
public record TaskLink(string Controller, string Action, int? Id, string Label, string? Query = null);

// 할 일 한 줄. Inline = 할 일 안에 바로 붙는 입력 ("refresh" 현재가 갱신, "cash" 예수금)
public record TodayTask(string Key, TodayStage Stage, TaskKind Kind, TaskTone Tone, string Tag, string Title, string? Sub,
    bool Done, bool AutoDone, TaskLink? Link, string? Inline, int? ManualId, int WarningCount = 1,
    IReadOnlyList<TaskLink>? MoreLinks = null);   // Link 뒤에 붙는 보조 버튼 (연한 버튼)

// 현재가가 알림 가격 근처(± 범위)에 온 가격 알림. PositionId = 지금 보유 중인 포지션 (없으면 null)
public record PriceAlertHit(int Id, string StockCode, string StockName, decimal AlertPrice, decimal BandPct, decimal Price, DateTime PricedAt,
    string? Memo, int? PositionId);

// 사고 싶은 가격에 닿은 매수 북마크 (보유 중이 아닌 것만)
public record BookmarkHit(int Id, string StockCode, string StockName, decimal WaitPrice, decimal Price, DateTime PricedAt, DateTime CreatedAt);

public record TodayStageView(TodayStage Stage, string Name, string Time, bool IsCurrent, bool IsClosed, IReadOnlyList<TodayTask> Tasks)
{
    public int DoneCount => Tasks.Count(t => t.Done);
    public bool AllDone => Tasks.Count > 0 && DoneCount == Tasks.Count;
}

// 매도 후 복기를 아직 안 쓴 것 (종목·날짜별 하나)
public record PendingReview(int TradeId, string StockName, DateTime TradeDate);

// 토요일 배치 추천 상태
public record RecStatus(int PendingCount, DateTime? LastDate, string? Error);

// 직접 추가한 할 일 + "한번" 할 일을 어제 이전에 이미 끝냈는지
public record ManualTaskInput(HomeTask Task, bool CompletedBefore);

public record TodayInput(
    DateTime Now,
    IReadOnlyList<Warning> Warnings,
    int OpenCount,
    DateTime? PricesAsOf,
    CashBalance? Cash,
    IReadOnlyList<PendingReview> PendingReviews,
    RecStatus? Rec,
    IReadOnlyList<ManualTaskInput> Manual,
    IReadOnlySet<string> CheckedKeys,
    IReadOnlySet<int>? LongTermPositionIds = null,   // 장기 보유(ETF) 포지션: 경고를 할 일로 만들지 않는다
    IReadOnlyDictionary<int, decimal>? OverWeightPp = null,   // 비중 초과 포지션: 최대 비중을 몇 %p 넘었는지
    IReadOnlyList<BookmarkHit>? BookmarkHits = null,          // 사고 싶은 가격에 닿은 매수 북마크
    int BookmarkCount = 0,                                    // 현재가 갱신 대상 북마크 수 (사고 싶은 가격이 있고 보유 중이 아닌 것)
    IReadOnlyList<PriceAlertHit>? AlertHits = null);          // 알림 가격 근처에 온 가격 알림

public record TodayBoard(DateTime Now, TodayStage Current, bool IsWeekend, IReadOnlyList<TodayStageView> Stages, int LongTermCount = 0)
{
    public IEnumerable<TodayTask> All => Stages.SelectMany(s => s.Tasks);
    public int Total => All.Count();
    public int DoneCount => All.Count(t => t.Done);
    // 위험 경고 개수 (매매일지 오늘 점검의 "위험 N"과 같은 수, 묶은 할 일은 묶인 경고 수만큼)
    public int OpenRiskCount => All.Where(t => t.Tone == TaskTone.Risk && !t.Done).Sum(t => t.WarningCount);
    // 위험 할 일 줄 수
    public int OpenRiskTaskCount => All.Count(t => t.Tone == TaskTone.Risk && !t.Done);
    public int Percent => Total == 0 ? 100 : (int)Math.Round(DoneCount * 100.0 / Total, MidpointRounding.AwayFromZero);
}

// 오늘 할 일 계산 (DB와 분리된 순수 계산). 같은 입력이면 항상 같은 결과.
public static class TodayBoardBuilder
{
    public const int ReviewWindowDays = 7;   // 최근 7일 매도만 복기 할 일로
    public const int ReviewListMax = 3;      // 이보다 많으면 한 줄로 묶음
    public const decimal SoftWeightBandPp = 5m;   // 최대 비중을 이만큼(%p)까지 넘은 것은 위험이 아니라 주의
    public const int BelowStopListMax = 5;   // 손절가 아래가 이보다 많으면 한 줄로 묶음
    public static readonly TimeSpan MarketOpen = new(9, 0, 0);
    public static readonly TimeSpan MarketClose = new(15, 30, 0);

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool IsWeekend(DateTime d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public static TodayStage CurrentStage(DateTime now)
    {
        if (IsWeekend(now)) return TodayStage.Weekend;
        var t = now.TimeOfDay;
        if (t < MarketOpen) return TodayStage.Pre;
        if (t < MarketClose) return TodayStage.Market;
        return TodayStage.Post;
    }

    // 이번 주 토요일 배치 기준일: 오늘이 토·일이면 이번 토요일, 평일이면 지난 토요일
    public static DateTime BatchSaturday(DateTime today)
    {
        int back = ((int)today.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
        return today.Date.AddDays(-back);
    }

    public static string StageName(TodayStage s) => s switch
    {
        TodayStage.Pre => "장 전",
        TodayStage.Market => "장중",
        TodayStage.Post => "장 마감 후",
        _ => "주말",
    };

    static string StageTime(TodayStage s) => s switch
    {
        TodayStage.Pre => "~09:00",
        TodayStage.Market => "09:00~15:30",
        TodayStage.Post => "15:30~",
        _ => "토·일",
    };

    public static TodayBoard Build(TodayInput input)
    {
        var now = input.Now;
        var today = now.Date;
        bool weekend = IsWeekend(today);
        var list = new List<TodayTask>();

        // 장기 보유(ETF) 포지션의 경고는 뺀다 (손절·비중·초안 계획 모두. 매매일지 오늘 점검에는 그대로 남음)
        var longTerm = input.LongTermPositionIds ?? new HashSet<int>();
        var warnings = input.Warnings.Where(w => w.PositionId is not int pid || !longTerm.Contains(pid)).ToList();

        // 주말에는 장이 없으니 장 단계에 둘 자동 할 일을 주말 단계로 모은다
        TodayStage On(TodayStage weekday) => weekend ? TodayStage.Weekend : weekday;

        void Add(string key, TodayStage stage, TaskKind kind, TaskTone tone, string tag, string title, string? sub,
            TaskLink? link = null, string? inline = null, bool autoDone = false, int? manualId = null, int warningCount = 1,
            IReadOnlyList<TaskLink>? moreLinks = null)
        {
            if (key.Length > HomeTaskCheck.KeyMax) key = key[..HomeTaskCheck.KeyMax];
            if (list.Any(t => t.Key == key)) return;   // 같은 키는 한 번만
            bool done = autoDone || input.CheckedKeys.Contains(key);
            list.Add(new TodayTask(key, stage, kind, tone, tag, title, sub, done, autoDone, link, inline, manualId, warningCount, moreLinks));
        }

        // ── 장 전 ──
        // 현재가 갱신 = 보유 종목 + 사고 싶은 가격이 있는 북마크 종목. 주말에도 보인다 (금요일 종가로 북마크 도달을 확인할 수 있게)
        if (input.OpenCount > 0 || input.BookmarkCount > 0)
        {
            // 평일은 오늘 받은 가격이면, 주말은 금요일 이후 가격이면 저절로 체크
            var freshFrom = weekend ? today.AddDays(today.DayOfWeek == DayOfWeek.Saturday ? -1 : -2) : today;
            bool fresh = input.PricesAsOf?.Date >= freshFrom;
            string counts = string.Join(" · ", new[]
            {
                input.OpenCount > 0 ? $"보유 {input.OpenCount}종목" : null,
                input.BookmarkCount > 0 ? $"북마크 {input.BookmarkCount}종목" : null,
            }.Where(s => s != null));
            Add("routine:prices", On(TodayStage.Pre), TaskKind.Routine, TaskTone.None, "매일", "보유·관찰 종목 현재가 갱신",
                fresh ? $"{input.PricesAsOf:MM-dd HH:mm} 가격 · {counts}" : $"{counts} · {(weekend ? "금요일 종가 아직 안 받음" : "오늘 아직 안 함")}",
                inline: "refresh", autoDone: fresh);   // 이미 갱신했어도 [현재가 갱신] 버튼은 늘 둔다 (장중에 다시 받을 수 있게)
        }
        // 예수금: 평일은 매일 확인 (입력이 최신이면 저절로 체크), 주말은 입력이 없거나 오래됐을 때만
        var cash = input.Cash;
        bool cashOk = cash != null && (today - cash.AsOfDate.Date).TotalDays <= PortfolioCalculator.CashStaleDays;
        if (!weekend || !cashOk)
        {
            Add("routine:cash", On(TodayStage.Pre), weekend ? TaskKind.Auto : TaskKind.Routine, cashOk ? TaskTone.None : TaskTone.Warn, "예수금",
                cashOk ? "예수금 확인" : "예수금 입력",
                cash == null ? "입력하면 비중 계산이 계좌 기준으로 정확해져요"
                    : cashOk ? $"{cash.AsOfDate:MM-dd} 입력 {cash.Amount.ToString("N0", Inv)}원"
                    : $"마지막 입력 {cash.AsOfDate:MM-dd} ({PortfolioCalculator.CashStaleDays}일 넘음)",
                inline: cashOk ? null : "cash", autoDone: cashOk);
        }

        // 손절가 아래가 많으면 한 줄로 묶는다 (종목별 카드는 매매일지 오늘 점검에 있음)
        var belowStop = warnings.Where(w => w.Kind == "BelowStop").ToList();
        bool groupBelowStop = belowStop.Count > BelowStopListMax;
        if (groupBelowStop)
        {
            var names = belowStop.Select(w => StockNameOf(w.Text)).ToList();
            Add("auto:BelowStop:all", On(TodayStage.Pre), TaskKind.Auto, TaskTone.Risk, "위험",
                $"손절가 아래 {belowStop.Count}종목 — 손절 실행 여부 결정",
                string.Join(" · ", names.Take(6)) + (names.Count > 6 ? $" 외 {names.Count - 6}종목" : ""),
                new TaskLink("TradeJournal", "Index", null, "오늘 점검에서 보기"), warningCount: belowStop.Count);
        }

        // 매매일지 경고 → 할 일 (가격·예수금 경고는 위의 기본 할 일이 대신한다)
        foreach (var w in warnings)
        {
            if (groupBelowStop && w.Kind == "BelowStop") continue;
            string key = $"auto:{w.Kind}:{w.PositionId?.ToString(Inv) ?? StableText(w.Text)}";
            TaskLink? pos = w.PositionId is int id ? new TaskLink("TradeJournal", "Position", id, "포지션 열기") : null;
            switch (w.Kind)
            {
                case "BelowStop":
                    Add(key, On(TodayStage.Pre), TaskKind.Auto, TaskTone.Risk, "위험", w.Text + " — 손절 실행 여부 결정",
                        "손절가에 닿으면 이유를 찾지 말고 실행 (규칙 3)", pos);
                    break;
                case "OverWeight":
                    // 약한 통제: 최대 비중을 조금(SoftWeightBandPp 이내) 넘은 것은 "주의" — 더 사지 않기만.
                    // 크게 넘었거나 얼마나 넘었는지 모르면 "위험" — 줄일지 결정
                    if (input.OverWeightPp?.TryGetValue(w.PositionId ?? 0, out var pp) == true && pp <= SoftWeightBandPp)
                        Add(key, On(TodayStage.Pre), TaskKind.Auto, TaskTone.Warn, "비중 주의",
                            $"비중이 상한을 {pp.ToString("0.#", Inv)}%p 넘음 — 더 사지 않기", w.Text, pos);
                    else
                        Add(key, On(TodayStage.Pre), TaskKind.Auto, TaskTone.Risk, "위험", "비중 초과 — 줄일지 결정", w.Text, pos);
                    break;
                case "WatchPriceHit":
                    Add(key, On(TodayStage.Market), TaskKind.Auto, TaskTone.Info, "기회", "관찰 종목 가격 도달 — 조건 확인", w.Text,
                        new TaskLink("TradeJournal", "Watchlist", null, "관찰 목록"));
                    break;
                case "NearStop":
                    Add(key, On(TodayStage.Market), TaskKind.Auto, TaskTone.Warn, "손절 근접", w.Text, "손절가에 닿으면 바로 실행할 준비", pos);
                    break;
                case "PlanDeviation":
                    Add(key, On(TodayStage.Post), TaskKind.Auto, TaskTone.Warn, "계획 이탈", w.Text, "계획을 확인하거나 고쳐 주세요", pos);
                    break;
                case "StopLowered":
                    Add(key, On(TodayStage.Post), TaskKind.Auto, TaskTone.Warn, "손절가 하향", w.Text, "내린 이유가 아직 맞는지 확인", pos);
                    break;
            }
        }

        var drafts = warnings.Where(w => w.Kind == "Draft").ToList();
        if (drafts.Count > 0)
            Add("auto:Draft", On(TodayStage.Post), TaskKind.Auto, TaskTone.Warn, "계획",
                $"초안 계획 {drafts.Count}종목 확인", "손절가·최대 비중을 보고 [확인]을 눌러 주세요",
                new TaskLink("TradeJournal", "Positions", null, "포지션 목록"));

        // 가격 알림: 알림 가격 근처에 온 것 (알림마다 한 줄, 알림 가격에 가까운 것부터)
        foreach (var a in (input.AlertHits ?? Array.Empty<PriceAlertHit>())
                     .OrderBy(a => Math.Abs(a.Price / a.AlertPrice - 1)).ThenBy(a => a.StockName))
        {
            decimal gap = Math.Round((a.Price / a.AlertPrice - 1) * 100, 1, MidpointRounding.AwayFromZero);
            string where = gap == 0 ? "알림 가격과 같음" : gap > 0 ? $"알림 가격보다 {gap.ToString("0.0", Inv)}% 위" : $"알림 가격보다 {(-gap).ToString("0.0", Inv)}% 아래";
            string basis = a.PricedAt.Date == today ? $"{a.PricedAt:HH:mm} 기준" : $"{a.PricedAt:MM-dd} 가격";
            var links = new List<TaskLink> { new("TradeJournal", "Trades", null, "매매 내역", "code=" + Uri.EscapeDataString(a.StockCode)) };
            Add($"auto:PriceAlert:{a.Id.ToString(Inv)}", On(TodayStage.Market), TaskKind.Auto, TaskTone.Info, "가격 알림",
                $"{a.StockName} — 알림 가격 {a.AlertPrice.ToString("N0", Inv)}원 근처",
                $"현재가 {a.Price.ToString("N0", Inv)}원 · {where} (범위 ±{a.BandPct.ToString("0.##", Inv)}%) · {basis}"
                    + (string.IsNullOrWhiteSpace(a.Memo) ? "" : " · " + a.Memo),
                a.PositionId is int pid ? new TaskLink("TradeJournal", "Position", pid, "포지션 열기") : null,
                moreLinks: links);
        }

        // 매수 북마크 가격 도달 (A안: 종목마다 한 줄, 목표가 아래로 많이 내려간 것부터)
        foreach (var h in (input.BookmarkHits ?? Array.Empty<BookmarkHit>()).OrderBy(h => h.Price / h.WaitPrice).ThenBy(h => h.StockName))
        {
            decimal gap = Math.Round((h.Price / h.WaitPrice - 1) * 100, 1);
            string basis = h.PricedAt.Date == today ? $"{h.PricedAt:HH:mm} 기준" : $"{h.PricedAt:MM-dd} 가격";
            Add($"auto:BookmarkHit:{h.Id.ToString(Inv)}", On(TodayStage.Market), TaskKind.Auto, TaskTone.Info, "기회",
                $"{h.StockName} — 북마크 사고 싶은 가격 도달",
                $"현재가 {h.Price.ToString("N0", Inv)}원 ≤ 목표 {h.WaitPrice.ToString("N0", Inv)}원 ({gap.ToString("0.0", Inv)}%) · {basis} · 북마크 {h.CreatedAt:yy-MM-dd}",
                new TaskLink("TradeJournal", "Create", null, "매수 입력", "type=" + Uri.EscapeDataString("매수")));
        }

        // ── 장중 ──
        if (!weekend)
            Add("routine:planfirst", TodayStage.Market, TaskKind.Routine, TaskTone.None, "매일",
                "살 종목이 있으면 계획(손절가·비중) 먼저 적기", "계획 없는 매수는 경고로 남아요 (규칙 1)",
                new TaskLink("TradeJournal", "Watchlist", null, "관찰 목록"));

        // ── 장 마감 후 ──
        if (!weekend)
            Add("routine:fills", TodayStage.Post, TaskKind.Routine, TaskTone.None, "매일", "오늘 체결 입력 확인",
                "체결 알림과 매매일지 건수 맞추기", new TaskLink("TradeJournal", "Create", null, "+ 체결 입력"));

        var reviews = input.PendingReviews
            .Where(r => (today - r.TradeDate.Date).TotalDays <= ReviewWindowDays)
            .OrderByDescending(r => r.TradeDate).ThenByDescending(r => r.TradeId)
            .ToList();
        if (reviews.Count > ReviewListMax)
            Add("auto:reviews", On(TodayStage.Post), TaskKind.Auto, TaskTone.Warn, "복기",
                $"매도 복기 {reviews.Count}건 밀림", $"최근 {ReviewWindowDays}일 매도 중 복기 메모가 없는 것",
                new TaskLink("TradeJournal", "Ledger", null, "매도 장부", "type=" + Uri.EscapeDataString("매도")));
        else
            foreach (var r in reviews)
                Add($"auto:review:{r.TradeId.ToString(Inv)}", On(TodayStage.Post), TaskKind.Auto, TaskTone.Warn, "복기",
                    $"{r.StockName} 매도 복기 쓰기", $"{r.TradeDate:MM-dd} 매도 · 복기 메모 없음",
                    new TaskLink("TradeJournal", "Edit", r.TradeId, "복기 쓰기"));

        // ── 토요일 배치 추천 ──
        if (input.Rec is { } rec)
        {
            var sat = BatchSaturday(today);
            string key = "rec:" + sat.ToString("yyyy-MM-dd", Inv);
            var link = new TaskLink("TradeJournal", "Watchlist", null, "관찰 목록");
            if (rec.Error != null)
            {
                if (weekend)
                    Add(key, TodayStage.Weekend, TaskKind.Auto, TaskTone.Warn, "추천", "이번 주 추천 확인",
                        "추천을 읽지 못했어요: " + rec.Error, link);
            }
            else if (rec.PendingCount > 0)
            {
                Add(key, weekend ? TodayStage.Weekend : TodayStage.Post, TaskKind.Auto, TaskTone.Info, "추천",
                    $"새 추천 {rec.PendingCount}개 검토", "[관찰 시작] 또는 [보류]를 누르면 저절로 체크돼요", link);
            }
            else if (weekend)
            {
                bool arrived = rec.LastDate?.Date >= sat;
                Add(key, TodayStage.Weekend, TaskKind.Auto, TaskTone.None, "추천", "이번 주 추천 검토",
                    arrived ? "모두 처리했어요"
                        : today == sat ? "배치 결과 대기 중" + (rec.LastDate is { } d ? $" (마지막 {d:MM-dd})" : "")
                        : "이번 주 추천 파일이 없어요",
                    link, autoDone: arrived);
            }
        }

        // ── 직접 추가한 할 일 ──
        foreach (var m in input.Manual)
        {
            var t = m.Task;
            if (!t.IsActive || t.StartDate.Date > today) continue;
            bool show = t.RepeatType switch
            {
                HomeTask.RepeatDaily => true,
                HomeTask.RepeatWeekly => t.RepeatDow == (byte)today.DayOfWeek,
                _ => !m.CompletedBefore,
            };
            if (!show) continue;
            var stage = (TodayStage)Math.Min(t.Stage, (byte)TodayStage.Weekend);
            if (weekend) stage = TodayStage.Weekend;
            string sub = t.RepeatType switch
            {
                HomeTask.RepeatDaily => "매일 반복",
                HomeTask.RepeatWeekly => "매주 " + "일월화수목금토"[t.RepeatDow ?? 0] + "요일",
                _ => t.StartDate.Date < today ? $"{t.StartDate:MM-dd}부터 남아 있음" : "오늘 한 번",
            };
            Add("manual:" + t.Id.ToString(Inv), stage, TaskKind.Manual, TaskTone.None, "직접", t.Title, sub, manualId: t.Id);
        }

        var current = CurrentStage(now);
        var stages = Enum.GetValues<TodayStage>()
            .Select(s => new TodayStageView(s, StageName(s), StageTime(s), s == current,
                weekend && s != TodayStage.Weekend,
                list.Where(t => t.Stage == s).OrderBy(t => t.Done).ThenBy(t => ToneOrder(t.Tone)).ToList()))
            .ToList();
        return new TodayBoard(now, current, weekend, stages, longTerm.Count);
    }

    // "종목명: 손절가 아래 …" → 종목명
    static string StockNameOf(string text)
    {
        int i = text.IndexOf(':');
        return i > 0 ? text[..i] : text;
    }

    // 포지션이 없는 경고(관찰 종목 가격 도달)의 키: 현재가처럼 바뀌는 부분 " (현재 …" 앞까지만 쓴다
    static string StableText(string text)
    {
        int i = text.IndexOf(" (현재", StringComparison.Ordinal);
        return i > 0 ? text[..i] : text;
    }

    static int ToneOrder(TaskTone t) => t switch
    {
        TaskTone.Risk => 0,
        TaskTone.Warn => 1,
        TaskTone.Info => 2,
        _ => 3,
    };

    // 키움 체결알림을 옮겨 적을 때 Review 칸에 넣은 표식. 이것만 있으면 복기를 안 쓴 것으로 본다
    static readonly Regex ImportMarker = new(@"\[키움 체결알림 가져오기[^\]]*\]", RegexOptions.Compiled);

    public static bool HasReview(string? review)
        => !string.IsNullOrWhiteSpace(review) && !string.IsNullOrWhiteSpace(ImportMarker.Replace(review, ""));

    // 체크 키 검사: 화면에서 넘어온 키가 우리가 만드는 모양인지 (아무 문자열이나 저장하지 않게)
    public static bool IsValidKey(string? key)
        => !string.IsNullOrWhiteSpace(key) && key.Length <= HomeTaskCheck.KeyMax
           && (key.StartsWith("routine:", StringComparison.Ordinal) || key.StartsWith("auto:", StringComparison.Ordinal)
               || key.StartsWith("manual:", StringComparison.Ordinal) || key.StartsWith("rec:", StringComparison.Ordinal));
}
