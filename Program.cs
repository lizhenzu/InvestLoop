using Microsoft.EntityFrameworkCore;
using MyAsset.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews();
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddScoped<MyAsset.Services.Journal.PositionSyncService>();
builder.Services.AddHttpClient<MyAsset.Services.Journal.IPriceSource, MyAsset.Services.Journal.NaverPriceSource>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
});
builder.Services.AddScoped<MyAsset.Services.Journal.PriceRefreshService>();
builder.Services.AddScoped<MyAsset.Services.Journal.WatchlistService>();
// 자동 추천: GitHub 추천 브랜치 읽기 (토큰은 appsettings 의 Recommendations:GitHubToken, git 제외)
builder.Services.AddMemoryCache();
builder.Services.Configure<MyAsset.Services.Journal.RecommendationOptions>(builder.Configuration.GetSection("Recommendations"));
builder.Services.AddHttpClient<MyAsset.Services.Journal.IRecommendationSource, MyAsset.Services.Journal.GitHubRecommendationSource>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddScoped<MyAsset.Services.Journal.RecommendationService>();
// 주간 리포트: GitHub main 의 research/ 읽기 (토큰은 추천과 같은 것)
builder.Services.AddHttpClient<MyAsset.Services.Reports.IReportSource, MyAsset.Services.Reports.GitHubReportSource>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.Timeout = TimeSpan.FromSeconds(5);
});
// 홈 "오늘 할 일": 매매일지 경고·추천·직접 할 일을 모아 단계별로 보여 줌
builder.Services.AddScoped<MyAsset.Services.Home.TodayService>();

// 로그인 (Auth:Password 가 설정돼 있을 때만 켜짐)
MyAsset.Services.Auth.SiteAuth.AddSiteAuth(builder.Services, builder.Configuration);

var app = builder.Build();

// 빈 DB 면 모델대로 표를 만든다 (표가 하나라도 있으면 아무것도 바꾸지 않음).
// 실패해도 앱은 띄우고 /health 에 오류 종류와 번호만 보여 준다 (접속 정보·메시지는 내보내지 않음)
string dbStatus = "ok";
try
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
    // EnsureCreated 는 표가 하나라도 있으면 새 표를 만들지 않으므로 나중에 생긴 표는 직접 만든다
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID('StockCodes','U') IS NULL
        CREATE TABLE [StockCodes] (
            [Code] nvarchar(6) NOT NULL CONSTRAINT [PK_StockCodes] PRIMARY KEY,
            [StandardCode] nvarchar(20) NULL,
            [Name] nvarchar(100) NOT NULL,
            [FullName] nvarchar(150) NULL,
            [Market] nvarchar(30) NULL,
            [Kind] nvarchar(30) NULL,
            [UploadedAt] datetime2 NOT NULL
        )");
}
catch (Exception ex)
{
    var root = ex.GetBaseException();
    dbStatus = root is Microsoft.Data.SqlClient.SqlException sql ? $"SqlException {sql.Number}" : root.GetType().Name;
    app.Logger.LogError(ex, "DB 준비 실패");
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}
app.UseRouting();
MyAsset.Services.Auth.SiteAuth.UseSiteAuth(app);

app.UseAuthorization();

app.MapStaticAssets();
// 값은 내보내지 않고 있음/없음만
app.MapGet("/health", () => Results.Text(string.Join("\n",
    "db: " + dbStatus,
    "environment: " + app.Environment.EnvironmentName,
    "production 설정 파일: " + (Directory.EnumerateFiles(app.Environment.ContentRootPath, "appsettings*.json")
        .Any(f => Path.GetFileName(f).Equals("appsettings.Production.json", StringComparison.OrdinalIgnoreCase)) ? "있음" : "없음"),
    "DefaultConnection: " + (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("DefaultConnection")) ? "없음" : "있음"))));

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();
