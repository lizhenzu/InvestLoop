namespace MyAsset.Models;

// 예수금 입력 이력 (가장 최근 행을 쓴다)
public class CashBalance
{
    public int Id { get; set; }

    public DateTime AsOfDate { get; set; }

    public decimal Amount { get; set; }

    public DateTime CreatedAt { get; set; }
}
