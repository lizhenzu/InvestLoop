using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Options;

namespace MyAsset.Services.Auth;

// appsettings 의 "Auth" 섹션 (값은 git 에 넣지 않는다). Password 가 비어 있으면 로그인 기능이 꺼진다
public class SiteAuthOptions
{
    public string? Password { get; set; }
    public string? ReadKey { get; set; }   // 토요일 추천 작업용 읽기 전용 키 (X-Read-Key 헤더)
    public bool Enabled => !string.IsNullOrWhiteSpace(Password);
}

// 대표 한 명용 로그인. 켜져 있으면 모든 화면(컨트롤러)이 로그인해야 열린다. 정적 파일은 그대로
public static class SiteAuth
{
    public const string ReadKeyHeader = "X-Read-Key";

    public static bool SecretMatches(string? expected, string? given)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrEmpty(given)) return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(given)));
    }

    // 로그인 없이 통과시킬지. 읽기 키는 포트폴리오·관찰 목록의 GET 만 연다
    public static bool AllowsAnonymous(SiteAuthOptions opt, string controller, string action, string method, string? readKey)
    {
        if (!opt.Enabled) return true;
        if (controller == "Account" || (controller == "Home" && action == "Error")) return true;
        return method == "GET"
            && controller == "TradeJournal" && action is "Portfolio" or "Watchlist"
            && SecretMatches(opt.ReadKey, readKey);
    }

    // 로그인이 켜져 있으면 비밀번호·쿠키가 평문으로 가지 않게 https 만 쓴다 (PC 개발용 localhost 는 제외)
    public static bool NeedsHttps(SiteAuthOptions opt, bool isHttps, string host)
        => opt.Enabled && !isHttps && host is not ("localhost" or "127.0.0.1");

    public static IServiceCollection AddSiteAuth(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<SiteAuthOptions>(config.GetSection("Auth"));
        services.AddSingleton<LoginThrottle>();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.LoginPath = "/Account/Login";
            o.ExpireTimeSpan = TimeSpan.FromDays(30);
            o.SlidingExpiration = true;
            o.Cookie.Name = "MyAsset.Auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;   // https 강제는 UseSiteAuth 에서
        });
        return services;
    }

    // UseRouting 과 UseAuthorization 사이에 둔다
    public static IApplicationBuilder UseSiteAuth(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        return app.Use(async (context, next) =>
        {
            var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var opt = context.RequestServices.GetRequiredService<IOptionsMonitor<SiteAuthOptions>>().CurrentValue;
            var req = context.Request;
            if (NeedsHttps(opt, req.IsHttps, req.Host.Host))
            {
                if (HttpMethods.IsGet(req.Method))
                    context.Response.Redirect($"https://{req.Host.Host}{req.PathBase}{req.Path}{req.QueryString}", permanent: false);
                else
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (action == null
                || context.User.Identity?.IsAuthenticated == true
                || AllowsAnonymous(opt, action.ControllerName, action.ActionName, context.Request.Method, context.Request.Headers[ReadKeyHeader]))
            {
                await next();
                return;
            }

            // 화면 안의 fetch 저장은 로그인 화면으로 넘기면 성공으로 착각하므로 401
            if (!HttpMethods.IsGet(context.Request.Method) && !context.Request.Headers.Accept.ToString().Contains("text/html"))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                await context.ChallengeAsync();
        });
    }
}

// 비밀번호 대입 막기: 같은 주소에서 5번 틀리면 5분 잠금 (메모리에만 보관)
public class LoginThrottle
{
    public const int MaxFails = 5;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, (int Fails, DateTime Last)> _fails = new();

    public bool IsLocked(string key, DateTime now)
    {
        lock (_fails)
            return _fails.TryGetValue(key, out var f) && f.Fails >= MaxFails && now - f.Last < LockFor;
    }

    public void Fail(string key, DateTime now)
    {
        lock (_fails)
        {
            int prev = _fails.TryGetValue(key, out var f) && now - f.Last < LockFor ? f.Fails : 0;
            _fails[key] = (prev + 1, now);
        }
    }

    public void Reset(string key)
    {
        lock (_fails) _fails.Remove(key);
    }
}
