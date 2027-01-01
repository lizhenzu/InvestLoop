namespace MyAsset.Common;

public static class MoneyFormat
{
    // 전체 원 단위 표기. 예: 2,234,525 → "2,234,525원"
    public static string ToMillionUp(decimal won) => $"{won:N0}원";
}
