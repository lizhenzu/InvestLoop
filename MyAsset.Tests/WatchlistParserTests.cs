using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class WatchlistParserTests
{
    // 설계서 3절 블록 그대로
    const string LinoBlock = """
        [관찰목록]
        종목: 예시테크 (900020)
        기준일: 2026-10-02
        점수: 16 (버핏 4, 그레이엄 1, 린치 3, 피셔 5, 큰손 3)
        린치유형: 고성장
        논리: 반도체 테스트 소켓, 영업이익률 47%, ROE 19~25%
        1차: 75000 | 2.5 | 당일 10% 이상 상승 시 제외
        2차: 68000 | 2.5 | 당일 10% 이상 상승 시 제외
        3차: 61000 | 2.5 | 3분기 영업이익 전년 대비 증가 확인 후
        4차: 54000 | 2.5 | 3분기 영업이익 전년 대비 증가 확인 후
        손절가: 50000
        손절조건: 분기 영업이익 전년 동기 대비 감소 시 매도 검토
        목표: 성장률 둔화 신호 시 재평가
        최대비중: 10
        [끝]
        """;

    // 계획 Task 6의 우리금융 블록 (차수 없음)
    const string WooriBlock = """
        [관찰목록]
        종목: 예시금융 (900010)
        기준일: 2026-10-02
        점수: 15 (버핏 3, 그레이엄 4, 린치 3, 피셔 2, 큰손 3)
        린치유형: 저성장
        논리: 4대 지주 중 PBR 최저, 총 주주환원 약 1조 9천억 원
        손절조건: 주주환원 축소 발표 또는 첫 매수가 -15%
        목표: PBR이 하나·신한 수준이면 재평가
        최대비중: 15
        [끝]
        """;

    // 필수 항목만 있는 최소 블록 (바꿀 줄을 끼워 넣어 오류를 만든다)
    static string Minimal(string extraLines = "", string code = "900020", string basis = "2026-10-02", string score = "16") =>
        "[관찰목록]\n" +
        (code == "" ? "" : $"종목: 예시테크 ({code})\n") +
        (basis == "" ? "" : $"기준일: {basis}\n") +
        (score == "" ? "" : $"점수: {score}\n") +
        extraLines +
        "[끝]\n";

    static ParseBlockResult Single(string text) => Assert.Single(WatchlistParser.Parse(text));

    [Fact]
    public void Parse_LinoBlock_AllFields()
    {
        var r = Single(LinoBlock);

        Assert.Empty(r.Errors);
        var w = Assert.IsType<ParsedWatch>(r.Watch);
        Assert.Equal(1, r.StartLine);
        Assert.Equal("900020", w.StockCode);
        Assert.Equal("예시테크", w.StockName);
        Assert.Equal(new DateTime(2026, 10, 2), w.BasisDate);
        Assert.Equal((byte)16, w.Score);
        Assert.Equal(new byte?[] { 4, 1, 3, 5, 3 }, new[] { w.Buffett, w.Graham, w.Lynch, w.Fisher, w.BigHand });
        Assert.Equal("고성장", w.LynchType);
        Assert.Equal("반도체 테스트 소켓, 영업이익률 47%, ROE 19~25%", w.Thesis);
        Assert.Equal(new decimal[] { 75000, 68000, 61000, 54000 }, w.Tranches.Select(t => t.Price));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, w.Tranches.Select(t => t.Seq));
        Assert.All(w.Tranches, t => Assert.Equal(2.5m, t.WeightPct));
        Assert.Equal("당일 10% 이상 상승 시 제외", w.Tranches[0].Condition);
        Assert.Equal("3분기 영업이익 전년 대비 증가 확인 후", w.Tranches[3].Condition);
        Assert.Equal(50000m, w.StopPrice);
        Assert.Equal("분기 영업이익 전년 동기 대비 감소 시 매도 검토", w.StopCondition);
        Assert.Equal("성장률 둔화 신호 시 재평가", w.TargetNote);
        Assert.Equal(10m, w.MaxWeightPct);
        Assert.StartsWith("[관찰목록]", w.RawText);
        Assert.EndsWith("[끝]", w.RawText);
        Assert.Contains("1차: 75000 | 2.5 | 당일 10% 이상 상승 시 제외", w.RawText);
    }

    [Fact]
    public void Parse_MultipleBlocks()
    {
        var results = WatchlistParser.Parse(LinoBlock + "\n" + WooriBlock);

        Assert.Equal(2, results.Count);
        Assert.Equal(new[] { "900020", "900010" }, results.Select(r => r.Watch!.StockCode));
        Assert.Equal(16, results[1].StartLine);   // 리노 블록 15줄 다음 줄
        Assert.All(results, r => Assert.Empty(r.Errors));
    }

    [Fact]
    public void Parse_StripsCommasWonPercent()
    {
        var w = Single(Minimal("1차: 75,000원 | 2.5% | x\n손절가: 50,000원\n최대비중: 10%\n")).Watch!;

        var t = Assert.Single(w.Tranches);
        Assert.Equal(75000m, t.Price);
        Assert.Equal(2.5m, t.WeightPct);
        Assert.Equal("x", t.Condition);
        Assert.Equal(50000m, w.StopPrice);
        Assert.Equal(10m, w.MaxWeightPct);
    }

    [Fact]
    public void Parse_IgnoresTextOutsideBlocks_AndMarkdownNoise()
    {
        var text = """
            예시테크은 반도체 테스트 소켓 1위 회사예요. 아래 블록을 관찰 목록에 붙여 넣으세요.

            ```
            [관찰목록]
            - 종목: 예시테크 (900020)
            - 기준일: 2026-10-02
            * 점수: 16
            - 1차: 75,000 | 2.5 | 당일 10% 이상 상승 시 제외
            - 손절가: 50000
            [끝]
            ```

            분할 매수는 조건을 꼭 확인하세요. 손절가: 1 (블록 밖이라 무시)
            """;

        var r = Single(text);

        Assert.Empty(r.Errors);
        Assert.Equal("900020", r.Watch!.StockCode);
        Assert.Equal(50000m, r.Watch.StopPrice);
        Assert.Equal(75000m, Assert.Single(r.Watch.Tranches).Price);
    }

    [Fact]
    public void Parse_MissingRequired_Errors()
    {
        var noStock = Single(Minimal(code: ""));
        var noBasis = Single(Minimal(basis: ""));
        var noScore = Single(Minimal(score: ""));

        Assert.Null(noStock.Watch);
        Assert.Contains(noStock.Errors, e => e.Contains("종목"));
        Assert.Null(noBasis.Watch);
        Assert.Contains(noBasis.Errors, e => e.Contains("기준일"));
        Assert.Null(noScore.Watch);
        Assert.Contains(noScore.Errors, e => e.Contains("점수"));
        Assert.All(new[] { noStock, noBasis, noScore }, r => Assert.All(r.Errors, e => Assert.StartsWith("1번째 줄: ", e)));
    }

    [Fact]
    public void Parse_ScoreDetailMismatch_Error()
    {
        var r = Single(Minimal(score: "16 (버핏 4, 그레이엄 1, 린치 3, 피셔 5, 큰손 2)"));

        Assert.Null(r.Watch);
        Assert.Equal("4번째 줄: 관점별 점수 합(15)이 합계(16)와 달라요", Assert.Single(r.Errors));
    }

    [Fact]
    public void Parse_BadLynchType_Error()
    {
        var r = Single(Minimal("린치유형: 테마주\n"));

        Assert.Null(r.Watch);
        var e = Assert.Single(r.Errors);
        Assert.StartsWith("5번째 줄: ", e);
        Assert.Contains("린치유형", e);
    }

    [Fact]
    public void Parse_BadTrancheLine_Error()
    {
        var noPrice = Single(Minimal("1차:  | 2.5 | 조건\n"));
        var seven = Single(Minimal("7차: 40000 | 2.5\n"));

        Assert.Null(noPrice.Watch);
        Assert.StartsWith("5번째 줄: ", Assert.Single(noPrice.Errors));
        Assert.Contains("가격", noPrice.Errors[0]);
        Assert.Null(seven.Watch);
        Assert.StartsWith("5번째 줄: ", Assert.Single(seven.Errors));
        Assert.Contains("1~6차", seven.Errors[0]);
    }

    [Fact]
    public void Parse_CodeNotSixDigits_Error()
    {
        var r = Single(Minimal(code: "58470"));

        Assert.Null(r.Watch);
        var e = Assert.Single(r.Errors);
        Assert.StartsWith("2번째 줄: ", e);
        Assert.Contains("6자리", e);
    }

    [Fact]
    public void Parse_UnknownField_WarningNotError()
    {
        var r = Single(Minimal("분석근거: 영업이익률 업계 최고\n손절가: 50000\n"));

        Assert.Empty(r.Errors);
        Assert.NotNull(r.Watch);
        Assert.Equal(50000m, r.Watch!.StopPrice);
        Assert.Equal("5번째 줄: 알 수 없는 항목이라 무시했어요 (분석근거)", Assert.Single(r.Warnings));
    }

    [Fact]
    public void Parse_PartialScoreDetail_Error()
    {
        var r = Single(Minimal(score: "8 (버핏 4, 린치 4)"));

        Assert.Null(r.Watch);
        Assert.Equal("4번째 줄: 관점별 점수는 다섯 개를 모두 적어 주세요", Assert.Single(r.Errors));
    }

    [Fact]
    public void Parse_NoTranches_Ok()
    {
        var r = Single(WooriBlock);

        Assert.Empty(r.Errors);
        var w = r.Watch!;
        Assert.Equal("예시금융", w.StockName);
        Assert.Empty(w.Tranches);
        Assert.Null(w.StopPrice);
        Assert.Equal("주주환원 축소 발표 또는 첫 매수가 -15%", w.StopCondition);
        Assert.Equal(15m, w.MaxWeightPct);
        Assert.Equal("저성장", w.LynchType);
    }
}
