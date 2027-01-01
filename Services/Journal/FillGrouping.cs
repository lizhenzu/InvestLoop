using MyAsset.Models;

namespace MyAsset.Services.Journal;

// 같은 날·같은 방향으로 이어진 체결 묶음 (포지션 상세의 체결 목록용)
public record FillGroup(DateTime Date, bool IsBuy, int Count, int Qty, decimal AvgPrice, IReadOnlyList<TradeJournal> Fills);

public static class FillGrouping
{
    // (일자, Id) 순으로 훑으며 날짜나 매수/매도가 바뀌면 새 묶음. AvgPrice = 수량 가중 평균 체결가
    public static IReadOnlyList<FillGroup> Group(IEnumerable<TradeJournal> fills)
    {
        var groups = new List<FillGroup>();
        var current = new List<TradeJournal>();

        void Flush()
        {
            if (current.Count == 0) return;
            int qty = current.Sum(f => f.Quantity);
            decimal avg = qty > 0 ? current.Sum(f => f.UnitPrice * f.Quantity) / qty : 0;
            groups.Add(new FillGroup(current[0].TradeDate.Date, IsBuy(current[0]), current.Count, qty, avg, current.ToList()));
            current.Clear();
        }

        foreach (var f in fills.OrderBy(f => f.TradeDate).ThenBy(f => f.Id))
        {
            if (current.Count > 0 && (current[0].TradeDate.Date != f.TradeDate.Date || IsBuy(current[0]) != IsBuy(f)))
                Flush();
            current.Add(f);
        }
        Flush();
        return groups;
    }

    private static bool IsBuy(TradeJournal f) => f.TradeType != "매도";
}
