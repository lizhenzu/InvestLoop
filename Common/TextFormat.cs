using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace MyAsset.Common;

public static partial class TextFormat
{
    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.Compiled)]
    private static partial Regex UrlRegex();

    // 텍스트 안의 http(s) URL을 클릭 가능한 링크로 변환. 나머지 부분은 HTML 인코딩해 XSS 방지.
    public static IHtmlContent Linkify(string? text)
    {
        if (string.IsNullOrEmpty(text)) return HtmlString.Empty;

        var sb = new StringBuilder();
        int lastIndex = 0;

        foreach (Match m in UrlRegex().Matches(text))
        {
            sb.Append(WebEncoders(text[lastIndex..m.Index]));

            // URL 끝에 붙은 문장부호(.,)는 링크에서 제외
            var url = m.Value.TrimEnd('.', ',', ')', ']');
            var trailing = m.Value[url.Length..];

            var encodedUrl = WebEncoders(url);
            sb.Append($"<a href=\"{encodedUrl}\" target=\"_blank\" rel=\"noopener noreferrer\">{encodedUrl}</a>");
            sb.Append(WebEncoders(trailing));

            lastIndex = m.Index + m.Length;
        }
        sb.Append(WebEncoders(text[lastIndex..]));

        return new HtmlString(sb.ToString());
    }

    private static string WebEncoders(string s) => WebUtility.HtmlEncode(s);
}
