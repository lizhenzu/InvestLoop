using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MyAsset.Services.Journal;

// 추천 파일 하나. Date = 파일명 앞 10글자(yyyy-MM-dd)
public record RecommendationFile(string Name, DateTime Date, string Text);

// 추천 파일 순서: 최신이 앞. 날짜 내림차순, 같은 날짜면
// "-initial"(가장 오래됨) < 접미사 없음 < "-2" < "-3" … (번호는 숫자로 비교, 클수록 최신)
public static class RecommendationOrder
{
    public static IOrderedEnumerable<T> NewestFirst<T>(IEnumerable<T> items, Func<T, string> name, Func<T, DateTime> date)
        => items.OrderByDescending(date).ThenByDescending(i => Rank(name(i))).ThenByDescending(name, StringComparer.Ordinal);

    // 같은 날짜 안에서의 순번: -initial = 0, 접미사 없음 = 1, -N = N, 그 밖의 접미사 = 1
    public static int Rank(string name)
    {
        var stem = name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
        if (stem.Length <= 10) return 1;
        var suffix = stem[10..].TrimStart('-');
        if (suffix.Equals("initial", StringComparison.OrdinalIgnoreCase)) return 0;
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 2 ? n : 1;
    }
}

// 창(WindowDays) 안의 추천 파일들. 읽지 못하면 Error 에 사유(토큰 값은 넣지 않음). LastDate = 창 밖까지 포함한 가장 최근 추천 날짜
public record RecommendationFeed(IReadOnlyList<RecommendationFile> Files, string? Error, DateTime? LastDate);

public interface IRecommendationSource
{
    // 예외를 던지지 않는다. refresh = true 면 캐시를 버리고 다시 읽는다
    Task<RecommendationFeed> GetAsync(DateTime today, bool refresh, CancellationToken ct);
}

// GitHub 저장소의 추천 브랜치에서 추천 파일을 읽는다 (설계서 4.1). 읽기 전용, 10분 캐시
public class GitHubRecommendationSource : IRecommendationSource
{
    public const string NoTokenError = "추천 읽기 토큰이 설정되지 않았어요";
    public const string AuthError = "토큰이 만료됐거나 권한이 없어요";
    public const string NotFoundError = "추천 브랜치나 폴더가 없어요";
    public const string TimeoutError = "GitHub 응답이 5초 안에 오지 않았어요";

    const string CacheKey = "recommendations:feed";
    static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly RecommendationOptions _opt;

    public GitHubRecommendationSource(HttpClient http, IMemoryCache cache, IOptions<RecommendationOptions> options)
    {
        _http = http;
        _cache = cache;
        _opt = options.Value;
    }

    public async Task<RecommendationFeed> GetAsync(DateTime today, bool refresh, CancellationToken ct)
    {
        if (refresh) _cache.Remove(CacheKey);
        if (_cache.TryGetValue(CacheKey, out RecommendationFeed? cached) && cached != null) return cached;

        var feed = await ReadAsync(today.Date, ct);
        _cache.Set(CacheKey, feed, CacheFor);   // 실패 결과도 10분 둔다 (오늘 점검이 매번 기다리지 않게). [다시 읽기]로 지움
        return feed;
    }

    private async Task<RecommendationFeed> ReadAsync(DateTime today, CancellationToken ct)
    {
        try
        {
            string dir = $"repos/{Esc(_opt.Owner)}/{Esc(_opt.Repo)}/contents/{EscPath(_opt.Dir)}";
            string refQuery = "?ref=" + Esc(_opt.Branch);

            // 1. 목록
            using var listResponse = await SendAsync(dir + refQuery, raw: false, ct);
            if (!listResponse.IsSuccessStatusCode) return Fail(StatusError(listResponse.StatusCode));

            var dated = new List<(string Name, DateTime Date)>();
            using (var doc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync(ct)))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return Fail(NotFoundError);   // 폴더가 아니라 파일
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var type) && type.GetString() != "file") continue;
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (name != null && TryDate(name, out var date)) dated.Add((name, date));
                }
            }

            DateTime? lastDate = dated.Count > 0 ? dated.Max(d => d.Date) : null;
            var from = today.AddDays(-_opt.WindowDays);

            // 2. 창 안 파일만 raw 로 받기 (최신이 앞: RecommendationOrder)
            var files = new List<RecommendationFile>();
            foreach (var (name, date) in RecommendationOrder.NewestFirst(dated.Where(d => d.Date >= from), d => d.Name, d => d.Date))
            {
                using var fileResponse = await SendAsync($"{dir}/{Esc(name)}{refQuery}", raw: true, ct);
                if (!fileResponse.IsSuccessStatusCode) return Fail(StatusError(fileResponse.StatusCode));
                files.Add(new RecommendationFile(name, date, await fileResponse.Content.ReadAsStringAsync(ct)));
            }

            return new RecommendationFeed(files, null, lastDate);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail(TimeoutError);
        }
        catch (HttpRequestException)
        {
            return Fail("GitHub에 연결하지 못했어요");
        }
        catch (JsonException)
        {
            return Fail("GitHub 응답을 읽지 못했어요");
        }
    }

    private Task<HttpResponseMessage> SendAsync(string relativeUrl, bool raw, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        // 공개 저장소는 토큰 없이도 읽는다 (비공개로 바꾸면 Recommendations:GitHubToken 설정)
        if (!string.IsNullOrWhiteSpace(_opt.GitHubToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.GitHubToken);
        request.Headers.UserAgent.ParseAdd("MyAsset");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.Accept.ParseAdd(raw ? "application/vnd.github.raw" : "application/vnd.github+json");
        return _http.SendAsync(request, ct);
    }

    // 파일명 앞 10글자가 yyyy-MM-dd 이고 .md 로 끝나야 한다 (README.md 등은 무시)
    internal static bool TryDate(string name, out DateTime date)
    {
        date = default;
        return name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && name.Length >= 13
            && DateTime.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string StatusError(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AuthError,
        HttpStatusCode.NotFound => NotFoundError,
        _ => $"GitHub 응답 오류 (HTTP {(int)status})",
    };

    private static RecommendationFeed Fail(string error) => new(Array.Empty<RecommendationFile>(), error, null);

    private static string Esc(string s) => Uri.EscapeDataString(s);
    private static string EscPath(string s) => string.Join("/", s.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
}
