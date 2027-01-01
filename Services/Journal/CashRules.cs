namespace MyAsset.Services.Journal;

// 예수금 입력 검증: 0원 이상 1조 원 미만 (CashBalances.Amount = DECIMAL(18,0))
public static class CashRules
{
    public const decimal Max = 1_000_000_000_000m;   // 이 값 미만만 받음

    // 문제가 없으면 null, 있으면 화면에 보여 줄 문구
    public static string? Validate(decimal? amount) => amount switch
    {
        null => "예수금을 숫자로 입력해 주세요.",
        < 0 => "예수금은 0원 이상으로 입력해 주세요.",
        >= Max => "예수금은 1조 원 미만으로 입력해 주세요.",
        _ => null,
    };
}
