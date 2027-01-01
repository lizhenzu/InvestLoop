namespace MyAsset.Models;

// 매매일지 분석: 종목별 모아 보기 · 이동평균법 실현 손익 · 매도 감정별 결과
public class TradeJournalAnalysis
{
    public const string NoEmotion = "선택 안 함";
    public static readonly string[] Emotions = { "평온", "확신", "불안", "조급", "욕심" };

    public int RecordCount { get; set; }
    public decimal RealizedTotal { get; set; }
    public int SellCount { get; set; }       // 손익이 계산된 매도 수
    public int WinCount { get; set; }        // 그중 이긴(>0) 매도 수
    public List<StockSummary> Stocks { get; set; } = new();
    public List<EmotionSummary> EmotionResults { get; set; } = new();

    public int HoldingStockCount => Stocks.Count(s => s.HoldQty > 0);

    public class Step
    {
        public TradeJournal Record { get; set; } = null!;
        public decimal AvgAfter { get; set; }      // 이 거래 뒤 평균단가
        public int HoldAfter { get; set; }         // 이 거래 뒤 보유 수량
        public decimal? AvgBefore { get; set; }    // 매도 때 쓴 평균단가
        public decimal? Realized { get; set; }     // 매도 실현 손익
        public int Shortage { get; set; }          // 보유보다 많이 판 수량 (매수 기록 부족)
    }

    public class StockSummary
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public int BuyCount { get; set; }
        public int SellCount { get; set; }
        public int BuyQty { get; set; }          // 총 매수 수량
        public decimal BuyAmount { get; set; }   // 매수 총액
        public int SellQty { get; set; }         // 총 매도 수량
        public decimal SellAmount { get; set; }  // 매도 총액
        public int HoldQty { get; set; }
        public decimal AvgPrice { get; set; }
        public decimal Realized { get; set; }
        public bool HasShortage { get; set; }
        public DateTime LastDate { get; set; }
        public List<Step> Steps { get; set; } = new();
    }

    public class EmotionSummary
    {
        public string Emotion { get; set; } = "";
        public int Count { get; set; }
        public int WinCount { get; set; }
        public decimal Realized { get; set; }
    }

    public static TradeJournalAnalysis Build(IEnumerable<TradeJournal> records)
    {
        var list = records.ToList();
        var result = new TradeJournalAnalysis { RecordCount = list.Count };
        var sellSteps = new List<Step>();

        foreach (var g in list.GroupBy(r => (r.StockCode ?? "").Trim()))
        {
            var s = new StockSummary { Code = g.Key };
            int hold = 0;
            decimal avg = 0;

            foreach (var r in g.OrderBy(r => r.TradeDate).ThenBy(r => r.Id))
            {
                s.Name = r.StockName;
                var step = new Step { Record = r };

                if (r.TradeType == "매도")
                {
                    s.SellCount++;
                    s.SellQty += r.Quantity;
                    s.SellAmount += r.UnitPrice * r.Quantity;
                    int matched = Math.Min(r.Quantity, hold);
                    step.Shortage = r.Quantity - matched;
                    if (matched > 0)
                    {
                        step.AvgBefore = avg;
                        step.Realized = (r.UnitPrice - avg) * matched;
                        s.Realized += step.Realized.Value;
                        sellSteps.Add(step);
                    }
                    hold -= matched;
                    if (hold == 0) avg = 0;
                    if (step.Shortage > 0) s.HasShortage = true;
                }
                else
                {
                    s.BuyCount++;
                    s.BuyQty += r.Quantity;
                    s.BuyAmount += r.UnitPrice * r.Quantity;
                    avg = (avg * hold + r.UnitPrice * r.Quantity) / (hold + r.Quantity);
                    hold += r.Quantity;
                }

                step.AvgAfter = avg;
                step.HoldAfter = hold;
                s.Steps.Add(step);
                s.LastDate = r.TradeDate;
            }

            s.HoldQty = hold;
            s.AvgPrice = avg;
            result.Stocks.Add(s);
        }

        // 기본 순서 = 매매순: 가장 최근에 거래한 종목이 먼저 (화면에서 종목명순으로 바꿀 수 있음)
        result.Stocks = result.Stocks
            .OrderByDescending(s => s.LastDate)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();

        result.RealizedTotal = sellSteps.Sum(x => x.Realized!.Value);
        result.SellCount = sellSteps.Count;
        result.WinCount = sellSteps.Count(x => x.Realized > 0);

        foreach (var e in Emotions.Append(NoEmotion))
        {
            var mine = sellSteps.Where(x => (string.IsNullOrEmpty(x.Record.Emotion) ? NoEmotion : x.Record.Emotion) == e).ToList();
            result.EmotionResults.Add(new EmotionSummary
            {
                Emotion = e,
                Count = mine.Count,
                WinCount = mine.Count(x => x.Realized > 0),
                Realized = mine.Sum(x => x.Realized!.Value)
            });
        }

        return result;
    }
}
