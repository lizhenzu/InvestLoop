using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

public class RecommendationSourceTests
{
    static readonly DateTime Today = new(2026, 10, 10);
    const string Token = "test-token-value";

    // 주소별로 정해 둔 응답을 돌려주고 받은 요청을 기록하는 가짜 핸들러
    sealed class FakeHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } = new();
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var key = request.RequestUri!.PathAndQuery;
            var (status, body) = Responses.TryGetValue(key, out var r) ? r : (HttpStatusCode.NotFound, "{}");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    const string ListPath = "/repos/lizhenzu/investloop/contents/recommendations?ref=recommendations";
    static string FilePath(string name) => $"/repos/lizhenzu/investloop/contents/recommendations/{name}?ref=recommendations";

    static string Listing(params string[] names)
        => "[" + string.Join(",", names.Select(n => $"{{\"name\":\"{n}\",\"type\":\"file\"}}")) + "]";

    static (GitHubRecommendationSource Source, FakeHandler Handler) Create(string? token = Token, MemoryCache? cache = null)
    {
        var handler = new FakeHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") };
        var options = Options.Create(new RecommendationOptions { GitHubToken = token });
        return (new GitHubRecommendationSource(http, cache ?? new MemoryCache(new MemoryCacheOptions()), options), handler);
    }

    [Fact]
    public async Task Get_ListsAndReadsFilesWithinWindow()
    {
        var (source, handler) = Create();
        handler.Responses[ListPath] = (HttpStatusCode.OK, Listing("2026-09-01.md", "2026-10-10-initial.md", "2026-10-03.md"));
        handler.Responses[FilePath("2026-10-10-initial.md")] = (HttpStatusCode.OK, "initial text");
        handler.Responses[FilePath("2026-10-03.md")] = (HttpStatusCode.OK, "week text");

        var feed = await source.GetAsync(Today, refresh: false, CancellationToken.None);

        Assert.Null(feed.Error);
        Assert.Equal(new[] { "2026-10-10-initial.md", "2026-10-03.md" }, feed.Files.Select(f => f.Name));
        Assert.Equal(new DateTime(2026, 10, 10), feed.Files[0].Date);
        Assert.Equal("initial text", feed.Files[0].Text);
        Assert.Equal(new DateTime(2026, 10, 10), feed.LastDate);
        Assert.Equal(3, handler.Requests.Count);   // 목록 1 + 창 안 파일 2 (09-01 은 받지 않음)
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("Bearer", r.Headers.Authorization?.Scheme);
            Assert.Equal(Token, r.Headers.Authorization?.Parameter);
            Assert.Contains("MyAsset", r.Headers.UserAgent.ToString());
        });
        Assert.Contains("application/vnd.github.raw", handler.Requests[1].Headers.Accept.ToString());
    }

    [Fact]
    public async Task Get_SameDate_HigherNumberIsNewer()
    {
        // 같은 날짜: -initial(가장 오래됨) < 접미사 없음 < -2 < -3 < -10 (번호는 숫자로 비교). 최신이 앞
        var names = new[] { "2026-10-10-initial.md", "2026-10-10-10.md", "2026-10-10.md", "2026-10-10-3.md", "2026-10-10-2.md" };
        var (source, handler) = Create();
        handler.Responses[ListPath] = (HttpStatusCode.OK, Listing(names));
        foreach (var n in names)
            handler.Responses[FilePath(n)] = (HttpStatusCode.OK, n);

        var feed = await source.GetAsync(Today, false, CancellationToken.None);

        Assert.Equal(new[] { "2026-10-10-10.md", "2026-10-10-3.md", "2026-10-10-2.md", "2026-10-10.md", "2026-10-10-initial.md" },
            feed.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task Get_IgnoresNonDateFileNames()
    {
        var (source, handler) = Create();
        handler.Responses[ListPath] = (HttpStatusCode.OK,
            "[{\"name\":\"README.md\",\"type\":\"file\"},{\"name\":\"notes.md\",\"type\":\"file\"},{\"name\":\"2026-13-40.md\",\"type\":\"file\"}," +
            "{\"name\":\"2026-10-09.txt\",\"type\":\"file\"},{\"name\":\"2026-10-08\",\"type\":\"dir\"},{\"name\":\"2026-10-09.md\",\"type\":\"file\"}]");
        handler.Responses[FilePath("2026-10-09.md")] = (HttpStatusCode.OK, "ok");

        var feed = await source.GetAsync(Today, false, CancellationToken.None);

        Assert.Null(feed.Error);
        Assert.Equal("2026-10-09.md", Assert.Single(feed.Files).Name);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Get_NoToken_ReturnsErrorWithoutRequest()
    {
        var (source, handler) = Create(token: "  ");

        var feed = await source.GetAsync(Today, false, CancellationToken.None);

        Assert.Equal("추천 읽기 토큰이 설정되지 않았어요", feed.Error);
        Assert.Empty(feed.Files);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Get_401_ReturnsTokenError()
    {
        var (source, handler) = Create();
        handler.Responses[ListPath] = (HttpStatusCode.Unauthorized, "{\"message\":\"Bad credentials\"}");

        var feed = await source.GetAsync(Today, false, CancellationToken.None);

        Assert.Equal("토큰이 만료됐거나 권한이 없어요", feed.Error);
        Assert.DoesNotContain(Token, feed.Error);
    }

    [Fact]
    public async Task Get_404_ReturnsBranchError()
    {
        var (source, _) = Create();   // 응답을 정하지 않은 주소는 404

        var feed = await source.GetAsync(Today, false, CancellationToken.None);

        Assert.Equal("추천 브랜치나 폴더가 없어요", feed.Error);
    }

    [Fact]
    public async Task Get_UsesCacheUntilRefresh()
    {
        var (source, handler) = Create();
        handler.Responses[ListPath] = (HttpStatusCode.OK, Listing("2026-10-10.md"));
        handler.Responses[FilePath("2026-10-10.md")] = (HttpStatusCode.OK, "v1");

        await source.GetAsync(Today, false, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);

        var cached = await source.GetAsync(Today, false, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);   // 캐시
        Assert.Equal("v1", cached.Files[0].Text);

        handler.Responses[FilePath("2026-10-10.md")] = (HttpStatusCode.OK, "v2");
        var refreshed = await source.GetAsync(Today, true, CancellationToken.None);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("v2", refreshed.Files[0].Text);
    }
}
