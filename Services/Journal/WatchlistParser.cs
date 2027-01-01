using System.Globalization;
using System.Text.RegularExpressions;

namespace MyAsset.Services.Journal;

public record ParsedTranche(byte Seq, decimal Price, decimal? WeightPct, string? Condition);

public record ParsedWatch(string StockCode, string StockName, DateTime BasisDate, byte Score,
    byte? Buffett, byte? Graham, byte? Lynch, byte? Fisher, byte? BigHand, string? LynchType,
    string? Thesis, IReadOnlyList<ParsedTranche> Tranches, decimal? StopPrice, string? StopCondition,
    string? TargetNote, decimal? MaxWeightPct, string RawText);

// 블록 하나의 결과. 오류가 하나라도 있으면 Watch = null. 경고(모르는 항목 등)만 있으면 등록할 수 있다.
// StartLine = [관찰목록] 줄 번호(1부터)
public record ParseBlockResult(int StartLine, ParsedWatch? Watch, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

// 추천 방의 등록용 블록([관찰목록] ~ [끝]) 읽기 (설계서 3절). 블록 밖 글자는 무시한다
public static class WatchlistParser
{
    const string BlockStart = "[관찰목록]";
    const string BlockEnd = "[끝]";

    static readonly Regex StockRx = new(@"^(?<name>.+?)\s*\((?<code>[^)]*)\)$");
    static readonly Regex SixDigits = new(@"^\d{6}$");
    static readonly Regex ScoreRx = new(@"^(?<total>\d+)\s*(\((?<detail>.*)\))?$");
    static readonly Regex DetailRx = new(@"^(?<who>\D+?)\s*(?<n>\d+)$");
    static readonly Regex TrancheNameRx = new(@"^(?<n>\d+)차$");
    static readonly string[] DateFormats = { "yyyy-MM-dd", "yyyy-M-d", "yyyy.MM.dd", "yyyy.M.d", "yyyy/MM/dd", "yyyy/M/d" };

    public static IReadOnlyList<ParseBlockResult> Parse(string text)
    {
        var results = new List<ParseBlockResult>();
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        List<(int No, string Raw, string Clean)>? block = null;
        int start = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string clean = CleanLine(lines[i]);
            if (clean == BlockStart)
            {
                if (block != null)   // [끝] 없이 새 블록이 시작됨
                    results.Add(new ParseBlockResult(start, null, new[] { Err(start, "[끝] 줄이 없어요") }, Array.Empty<string>()));
                block = new() { (i + 1, lines[i], clean) };
                start = i + 1;
                continue;
            }
            if (block == null) continue;   // 블록 밖은 무시

            block.Add((i + 1, lines[i], clean));
            if (clean == BlockEnd)
            {
                results.Add(ParseBlock(start, block));
                block = null;
            }
        }

        if (block != null)
            results.Add(new ParseBlockResult(start, null, new[] { Err(start, "[끝] 줄이 없어요") }, Array.Empty<string>()));

        return results;
    }

    static ParseBlockResult ParseBlock(int start, List<(int No, string Raw, string Clean)> block)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var seen = new HashSet<string>();
        string? code = null, name = null, lynch = null, thesis = null, stopCond = null, target = null;
        DateTime? basis = null;
        byte? score = null;
        byte?[] detail = new byte?[5];
        decimal? stop = null, maxWeight = null;
        var tranches = new List<ParsedTranche>();

        // 첫 줄([관찰목록])과 끝 줄([끝])을 뺀 안쪽 줄
        foreach (var (no, _, clean) in block.Skip(1).Take(block.Count - 2))
        {
            if (clean.Length == 0) continue;

            int colon = clean.IndexOfAny(new[] { ':', '：' });
            if (colon < 0)
            {
                errors.Add(Err(no, "'이름: 값' 형식이 아니에요"));
                continue;
            }
            string key = clean[..colon].Replace(" ", "").Trim('*', '`');
            string value = clean[(colon + 1)..].Trim();

            if (!seen.Add(key))
            {
                errors.Add(Err(no, $"'{key}'이(가) 두 번 나왔어요"));
                continue;
            }

            var tm = TrancheNameRx.Match(key);
            if (tm.Success)
            {
                ParseTranche(no, int.Parse(tm.Groups["n"].Value, CultureInfo.InvariantCulture), value, tranches, errors);
                continue;
            }

            switch (key)
            {
                case "종목":
                    var sm = StockRx.Match(value);
                    if (!sm.Success)
                        errors.Add(Err(no, "종목은 '종목명 (6자리 코드)' 형식이어야 해요"));
                    else if (!SixDigits.IsMatch(sm.Groups["code"].Value.Trim()))
                        errors.Add(Err(no, "종목코드는 6자리 숫자여야 해요"));
                    else
                    {
                        name = sm.Groups["name"].Value.Trim();
                        code = sm.Groups["code"].Value.Trim();
                    }
                    break;

                case "기준일":
                    if (DateTime.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        basis = d.Date;
                    else
                        errors.Add(Err(no, "기준일은 2026-10-02 형식이어야 해요"));
                    break;

                case "점수":
                    score = ParseScore(no, value, detail, errors);
                    break;

                case "린치유형":
                    if (value.Length == 0) break;
                    if (PlanRules.LynchTypes.Contains(value)) lynch = value;
                    else errors.Add(Err(no, $"린치유형은 {string.Join("·", PlanRules.LynchTypes)} 중 하나여야 해요"));
                    break;

                case "논리":
                    thesis = Text(no, value, 500, "논리", errors);
                    break;

                case "손절가":
                    if (value.Length == 0) break;
                    var sp = Number(value);
                    if (sp is > 0) stop = sp;
                    else errors.Add(Err(no, "손절가는 0보다 큰 숫자여야 해요"));
                    break;

                case "손절조건":
                    stopCond = Text(no, value, 300, "손절조건", errors);
                    break;

                case "목표":
                    target = Text(no, value, 300, "목표", errors);
                    break;

                case "최대비중":
                    if (value.Length == 0) break;
                    var mw = Number(value);
                    if (mw is > 0 and <= 100) maxWeight = mw;
                    else errors.Add(Err(no, "최대비중은 0보다 크고 100 이하여야 해요"));
                    break;

                default:
                    // 모르는 이름은 무시하되 경고로 알려 줌 (추천 방 답에 설명 줄이 섞여도 등록되게)
                    warnings.Add(Err(no, $"알 수 없는 항목이라 무시했어요 ({key})"));
                    break;
            }
        }

        if (!seen.Contains("종목")) errors.Add(Err(start, "종목이 없어요"));
        if (!seen.Contains("기준일")) errors.Add(Err(start, "기준일이 없어요"));
        if (!seen.Contains("점수")) errors.Add(Err(start, "점수가 없어요"));

        if (errors.Count > 0)
            return new ParseBlockResult(start, null, errors, warnings);

        var raw = string.Join("\n", block.Select(b => b.Raw.Trim()));
        var watch = new ParsedWatch(code!, name!, basis!.Value, score!.Value,
            detail[0], detail[1], detail[2], detail[3], detail[4], lynch,
            thesis, tranches.OrderBy(t => t.Seq).ToList(), stop, stopCond, target, maxWeight, raw);
        return new ParseBlockResult(start, watch, Array.Empty<string>(), warnings);
    }

    // 점수: "16" 또는 "16 (버핏 4, 그레이엄 1, 린치 3, 피셔 5, 큰손 3)"
    static byte? ParseScore(int no, string value, byte?[] detail, List<string> errors)
    {
        var m = ScoreRx.Match(value);
        if (!m.Success || !int.TryParse(m.Groups["total"].Value, out int total))
        {
            errors.Add(Err(no, "점수는 '16 (버핏 4, 그레이엄 1, 린치 3, 피셔 5, 큰손 3)' 형식이어야 해요"));
            return null;
        }
        if (total is < 5 or > 25)
        {
            errors.Add(Err(no, "점수 합계는 5~25여야 해요"));
            return null;
        }

        if (m.Groups["detail"].Success)
        {
            int sum = 0;
            foreach (var part in m.Groups["detail"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dm = DetailRx.Match(part);
                int idx = dm.Success ? Array.IndexOf(new[] { "버핏", "그레이엄", "린치", "피셔", "큰손" }, dm.Groups["who"].Value.Trim()) : -1;
                if (idx < 0)
                {
                    errors.Add(Err(no, $"관점별 점수 '{part}'를 읽을 수 없어요 (버핏·그레이엄·린치·피셔·큰손)"));
                    return null;
                }
                int n = int.Parse(dm.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (n is < 1 or > 5)
                {
                    errors.Add(Err(no, $"관점별 점수는 1~5여야 해요 ({part})"));
                    return null;
                }
                if (detail[idx].HasValue)
                {
                    errors.Add(Err(no, $"관점별 점수 '{dm.Groups["who"].Value.Trim()}'이(가) 두 번 나왔어요"));
                    return null;
                }
                detail[idx] = (byte)n;
                sum += n;
            }
            // 다섯 개를 모두 쓰거나 하나도 쓰지 않아야 한다 (빈 괄호는 안 쓴 것으로 봄)
            int written = detail.Count(d => d.HasValue);
            if (written is > 0 and < 5)
            {
                Array.Clear(detail);
                errors.Add(Err(no, "관점별 점수는 다섯 개를 모두 적어 주세요"));
                return null;
            }
            if (written == 5 && sum != total)
            {
                errors.Add(Err(no, $"관점별 점수 합({sum})이 합계({total})와 달라요"));
                return null;
            }
        }
        return (byte)total;
    }

    // 차수: "가격 | 비중% | 조건" (가격 필수)
    static void ParseTranche(int no, int seq, string value, List<ParsedTranche> tranches, List<string> errors)
    {
        if (seq is < 1 or > 6)
        {
            errors.Add(Err(no, "차수는 1~6차만 쓸 수 있어요"));
            return;
        }
        var parts = value.Split('|');
        var price = Number(parts[0]);
        if (price is not > 0)
        {
            errors.Add(Err(no, $"{seq}차 가격이 없거나 숫자가 아니에요"));
            return;
        }
        decimal? weight = null;
        if (parts.Length > 1 && parts[1].Trim().Length > 0)
        {
            weight = Number(parts[1]);
            if (weight is not (> 0 and <= 100))
            {
                errors.Add(Err(no, $"{seq}차 비중은 0보다 크고 100 이하인 숫자여야 해요"));
                return;
            }
        }
        string? condition = parts.Length > 2 ? string.Join("|", parts[2..]).Trim() : null;
        if (condition?.Length > 200)
        {
            errors.Add(Err(no, $"{seq}차 조건은 200자 이내로 적어 주세요"));
            return;
        }
        tranches.Add(new ParsedTranche((byte)seq, price.Value, weight, string.IsNullOrEmpty(condition) ? null : condition));
    }

    static string? Text(int no, string value, int max, string label, List<string> errors)
    {
        if (value.Length == 0) return null;
        if (value.Length > max)
        {
            errors.Add(Err(no, $"{label}은(는) {max}자 이내로 적어 주세요"));
            return null;
        }
        return value;
    }

    // 쉼표·'원'·'%'·공백을 지우고 숫자로
    static decimal? Number(string s)
    {
        var t = s.Replace(",", "").Replace("원", "").Replace("%", "").Replace(" ", "").Trim();
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    // 마크다운 잡음 제거: 앞뒤 공백, 줄 앞 "- " "* " "> ", 코드펜스(```) 줄은 빈 줄로
    static string CleanLine(string line)
    {
        var s = line.Trim();
        if (s.StartsWith("```")) return "";
        while (s.Length >= 2 && (s[0] == '-' || s[0] == '*' || s[0] == '>') && s[1] == ' ')
            s = s[2..].TrimStart();
        return s;
    }

    static string Err(int line, string reason) => $"{line}번째 줄: {reason}";
}
