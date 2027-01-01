using System.Globalization;
using MyAsset.Models;

namespace MyAsset.Services.Journal;

// 계획 수정 화면에서 넘어오는 값 (빈 칸은 null)
public class PlanInput
{
    public string? Thesis { get; set; }
    public string? LynchType { get; set; }
    public byte? Score { get; set; }
    public decimal? StopPrice { get; set; }
    public decimal? TargetPrice { get; set; }
    public decimal? MaxWeightPct { get; set; }
    public string? AddCondition { get; set; }
    public string? Note { get; set; }
}

public record PlanEditResult(bool Ok, IReadOnlyList<string> Errors, IReadOnlyList<PositionPlanChange> Changes);

// 초안 계획과 계획 수정 규칙 (DB와 분리된 순수 계산, 스펙 5절·7.4)
public static class PlanRules
{
    public static readonly IReadOnlyList<string> LynchTypes = new[] { "저성장", "대형우량", "고성장", "경기순환", "회생", "자산주" };

    public const decimal DraftStopRatio = 0.9m;
    public const decimal DraftMaxWeightPct = 20m;

    // 초안: 손절가 = 평균단가 x 0.9 원 단위 내림, 최대 비중 20%, 나머지는 비움
    public static void ApplyDraft(Position p, decimal avgPrice, DateTime now)
    {
        p.StopPrice = Math.Floor(avgPrice * DraftStopRatio);
        p.MaxWeightPct = DraftMaxWeightPct;
        p.TargetPrice = null;
        p.Thesis = null;
        p.LynchType = null;
        p.Score = null;
        p.AddCondition = null;
        p.PlanStatus = Position.PlanDraft;
        p.UpdatedAt = now;
    }

    public static PositionPlanChange DraftChange(Position p, DateTime now) => new()
    {
        PositionId = p.Id,
        ChangedAt = now,
        Field = nameof(Position.PlanStatus),
        OldValue = Position.PlanNone,
        NewValue = Position.PlanDraft,
        Note = $"자동 초안: 손절가 {Format(p.StopPrice)}, 최대 비중 {Format(p.MaxWeightPct)}%",
    };

    // 검증을 모두 통과하면 p를 고치고 바뀐 항목마다 이력 1행을 돌려준다. 하나라도 틀리면 p는 그대로다.
    public static PlanEditResult Apply(Position p, PlanInput input, DateTime now)
    {
        var errors = new List<string>();
        var thesis = Clean(input.Thesis);
        var lynch = Clean(input.LynchType);
        var addCondition = Clean(input.AddCondition);
        var note = Clean(input.Note);

        if (p.Status == Position.StatusClosed)
            return new PlanEditResult(false, new[] { "정리된 포지션은 계획을 고칠 수 없어요." }, Array.Empty<PositionPlanChange>());

        // 손절가를 낮추거나 아예 비우는 것 모두 하향으로 본다
        bool stopLowered = p.StopPrice.HasValue && (!input.StopPrice.HasValue || input.StopPrice < p.StopPrice);
        if (stopLowered && note == null)
            errors.Add("손절가를 낮추려면 이유를 적어 주세요.");
        if (input.StopPrice is <= 0)
            errors.Add("손절가는 0원보다 커야 해요.");
        if (input.TargetPrice is <= 0)
            errors.Add("목표가는 0원보다 커야 해요.");
        if (input.StopPrice.HasValue && input.TargetPrice.HasValue && input.StopPrice >= input.TargetPrice)
            errors.Add("손절가는 목표가보다 낮아야 해요.");
        if (input.MaxWeightPct.HasValue && (input.MaxWeightPct <= 0 || input.MaxWeightPct > 100))
            errors.Add("최대 비중은 0%보다 크고 100% 이하여야 해요.");
        if (input.Score.HasValue && (input.Score < 5 || input.Score > 25))
            errors.Add("25점 평가 점수는 5~25 사이여야 해요.");
        if (lynch != null && !LynchTypes.Contains(lynch))
            errors.Add("린치 유형은 목록에서 골라 주세요.");
        if (thesis?.Length > 500)
            errors.Add("투자 논리는 500자 이내로 적어 주세요.");
        if (addCondition?.Length > 300)
            errors.Add("추가 매수 조건은 300자 이내로 적어 주세요.");
        if (note?.Length > 300)
            errors.Add("메모는 300자 이내로 적어 주세요.");

        if (errors.Count > 0)
            return new PlanEditResult(false, errors, Array.Empty<PositionPlanChange>());

        var changes = new List<PositionPlanChange>();
        void Track(string field, string? oldValue, string? newValue, bool isStopLowered = false)
        {
            if (oldValue == newValue) return;
            changes.Add(new PositionPlanChange
            {
                PositionId = p.Id,
                ChangedAt = now,
                Field = field,
                OldValue = oldValue,
                NewValue = newValue,
                Note = note,
                IsStopLowered = isStopLowered,
            });
        }

        Track(nameof(Position.Thesis), p.Thesis, thesis);
        Track(nameof(Position.LynchType), p.LynchType, lynch);
        Track(nameof(Position.Score), p.Score?.ToString(CultureInfo.InvariantCulture), input.Score?.ToString(CultureInfo.InvariantCulture));
        Track(nameof(Position.StopPrice), Format(p.StopPrice), Format(input.StopPrice), stopLowered);
        Track(nameof(Position.TargetPrice), Format(p.TargetPrice), Format(input.TargetPrice));
        Track(nameof(Position.MaxWeightPct), Format(p.MaxWeightPct), Format(input.MaxWeightPct));
        Track(nameof(Position.AddCondition), p.AddCondition, addCondition);

        p.Thesis = thesis;
        p.LynchType = lynch;
        p.Score = input.Score;
        p.StopPrice = input.StopPrice;
        p.TargetPrice = input.TargetPrice;
        p.MaxWeightPct = input.MaxWeightPct;
        p.AddCondition = addCondition;
        if (changes.Count > 0) p.UpdatedAt = now;

        return new PlanEditResult(true, Array.Empty<string>(), changes);
    }

    // 대표 확인: PlanStatus = 확인
    public static PositionPlanChange Confirm(Position p, DateTime now)
    {
        if (p.Status == Position.StatusClosed)
            throw new InvalidOperationException("정리된 포지션은 계획을 확인할 수 없어요.");

        var change = new PositionPlanChange
        {
            PositionId = p.Id,
            ChangedAt = now,
            Field = nameof(Position.PlanStatus),
            OldValue = p.PlanStatus,
            NewValue = Position.PlanConfirmed,
        };
        p.PlanStatus = Position.PlanConfirmed;
        p.PlanConfirmedAt = now;
        p.UpdatedAt = now;
        return change;
    }

    // 숫자로 못 바꾼 칸(모델 바인딩 오류가 난 키) → 화면 문구. 키는 "Score" 또는 "input.Score"
    public static IReadOnlyList<string> FormatErrors(IEnumerable<string> invalidKeys)
    {
        var messages = new List<string>();
        foreach (var key in invalidKeys)
        {
            var field = key.Contains('.') ? key[(key.LastIndexOf('.') + 1)..] : key;
            var message = field switch
            {
                nameof(PlanInput.Score) => "25점 점수는 숫자로 입력해 주세요.",
                nameof(PlanInput.StopPrice) => "손절가는 숫자로 입력해 주세요.",
                nameof(PlanInput.TargetPrice) => "목표가는 숫자로 입력해 주세요.",
                nameof(PlanInput.MaxWeightPct) => "최대 비중은 숫자로 입력해 주세요.",
                _ => "입력값을 확인해 주세요.",
            };
            if (!messages.Contains(message)) messages.Add(message);
        }
        return messages;
    }

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static string? Format(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture);
}
