using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MyAsset.Services.Reports;

// 리포트 파일 하나: 맨 앞 --- 데이터 블록의 한 줄 값 + 본문(마크다운)
public record ReportDocument(IReadOnlyDictionary<string, string> Meta, string Body)
{
    public string? Get(string key) => Meta.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

    private static readonly Regex MetaLine = new(@"^([A-Za-z_]+):\s*(.*)$");

    // 원문 HTML 은 글자로만 보여 준다 (리포트는 웹 자료를 옮겨 적은 글이라 스크립트가 섞이면 안 됨)
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UseEmphasisExtras().DisableHtml().Build();

    public static ReportDocument Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").TrimStart('\uFEFF').Split('\n');
        var meta = new Dictionary<string, string>();
        int body = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---") { body = i + 1; break; }
                var m = MetaLine.Match(lines[i]);   // 들여 쓴 줄(목록)은 건너뜀
                if (m.Success) meta[m.Groups[1].Value] = Unquote(m.Groups[2].Value.Trim());
            }
            if (body == 0) meta.Clear();   // 닫는 --- 가 없으면 데이터 블록이 아님
        }
        return new ReportDocument(meta, string.Join("\n", lines.Skip(body)));
    }

    private static string Unquote(string v)
    {
        if (v.StartsWith('"'))
        {
            int end = v.LastIndexOf('"');
            return end > 0 ? v[1..end].Replace("\\\"", "\"") : v;
        }
        int comment = v.IndexOf(" #", StringComparison.Ordinal);
        return comment >= 0 ? v[..comment].TrimEnd() : v;
    }

    public string ToHtml()
    {
        var doc = Markdown.Parse(Body, Pipeline);
        foreach (var link in doc.Descendants<LinkInline>())
            if (!IsWebUrl(link.Url)) link.Url = "#";
        foreach (var auto in doc.Descendants<AutolinkInline>().ToList())
            if (!auto.IsEmail && !IsWebUrl(auto.Url)) auto.Url = "#";
        return doc.ToHtml(Pipeline);
    }

    private static bool IsWebUrl(string? url) =>
        url != null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
}
