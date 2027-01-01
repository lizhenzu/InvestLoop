using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MyAsset.Services.Journal;

namespace MyAsset.Services.Reports;

// 주간 리포트 파일 하나. Kind = sat_review(토요 복기) | sun_plan(다음 주 준비)
public record ReportFile(string Name, DateTime Date, string Kind)
{
    private static readonly Regex Pattern = new(@"\A(\d{4}-\d{2}-\d{2})_(sat_review|sun_plan)\.md\z");

    public string Id => Name[..^3];
    public string KindName => Kind == "sat_review" ? "토요일 복기" : "다음 주 준비";

    // 이름 규칙에 맞는 파일만 (시험 발행 _test 등은 제외)
    public static ReportFile? FromName(string name)
    {
        var m = Pattern.Match(name);
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? new ReportFile(name, d, m.Groups[2].Value)
            : null;
    }
}

public record ReportList(IReadOnlyList<ReportFile> Files, string? Error);
public record ReportText(ReportDocument? Document, string? Error);

public interface IReportSource
{
    // 예외를 던지지 않는다
    Task<ReportList> ListAsync(CancellationToken ct);              // 최신이 앞
    Task<ReportText> ReadAsync(string path, CancellationToken ct);  // 저장소 안 경로
}

// GitHub main 브랜치의 research/ 를 읽는다. 토큰·저장소는 추천 설정(Recommendations)을 같이 쓴다. 읽기 전용, 10분 캐시
public class GitHubReportSource : IReportSource
{
    public const string Branch = "main";
    public const string ReportDir = "research/reports";

    static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    static readonly TimeSpan FailCacheFor = TimeSpan.FromMinutes(1);

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly RecommendationOptions _opt;

    public GitHubReportSource(HttpClient http, IMemoryCache cache, IOptions<RecommendationOptions> options)
    {
        _http = http;
        _cache = cache;
        _opt = options.Value;
    }

    public async Task<ReportList> ListAsync(CancellationToken ct)
    {
        const string key = "reports:list";
        if (_cache.TryGetValue(key, out ReportList? cached) && cached != null) return cached;

        var (json, error) = await GetAsync(ReportDir, raw: false, ct);
        var list = json == null ? new ReportList(Array.Empty<ReportFile>(), error) : ParseList(json);
        _cache.Set(key, list, list.Error == null ? CacheFor : FailCacheFor);
        return list;
    }

    public async Task<ReportText> ReadAsync(string path, CancellationToken ct)
    {
        var key = "reports:file:" + path;
        if (_cache.TryGetValue(key, out ReportText? cached) && cached != null) return cached;

        var (text, error) = await GetAsync(path, raw: true, ct);
        var result = new ReportText(text == null ? null : ReportDocument.Parse(text), error);
        _cache.Set(key, result, error == null ? CacheFor : FailCacheFor);
        return result;
    }

    private static ReportList ParseList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new ReportList(Array.Empty<ReportFile>(), "리포트 폴더가 없어요");
            var files = doc.RootElement.EnumerateArray()
                .Select(x => x.TryGetProperty("name", out var n) ? ReportFile.FromName(n.GetString() ?? "") : null)
                .OfType<ReportFile>()
                .OrderByDescending(f => f.Date).ThenBy(f => f.Kind, StringComparer.Ordinal)
                .ToList();
            return new ReportList(files, null);
        }
        catch (JsonException)
        {
            return new ReportList(Array.Empty<ReportFile>(), "GitHub 응답을 읽지 못했어요");
        }
    }

    private async Task<(string? Body, string? Error)> GetAsync(string path, bool raw, CancellationToken ct)
    {
        var url = $"repos/{Uri.EscapeDataString(_opt.Owner)}/{Uri.EscapeDataString(_opt.Repo)}/contents/{path}?ref={Branch}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // 공개 저장소는 토큰 없이도 읽는다 (비공개로 바꾸면 Recommendations:GitHubToken 설정)
        if (!string.IsNullOrWhiteSpace(_opt.GitHubToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.GitHubToken);
        request.Headers.UserAgent.ParseAdd("MyAsset");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.Accept.ParseAdd(raw ? "application/vnd.github.raw" : "application/vnd.github+json");
        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return (await response.Content.ReadAsStringAsync(ct), null);
            return (null, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "토큰이 만료됐거나 권한이 없어요",
                HttpStatusCode.NotFound => "파일이 없어요",
                _ => $"GitHub 응답 오류 (HTTP {(int)response.StatusCode})",
            });
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "GitHub 응답이 5초 안에 오지 않았어요");
        }
        catch (HttpRequestException)
        {
            return (null, "GitHub에 연결하지 못했어요");
        }
    }
}
