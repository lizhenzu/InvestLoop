namespace MyAsset.Services.Journal;

// appsettings 의 "Recommendations" 섹션 (GitHubToken 은 git 에 넣지 않는다)
public class RecommendationOptions
{
    public string Owner { get; set; } = "lizhenzu";
    public string Repo { get; set; } = "investloop";
    public string Branch { get; set; } = "recommendations";
    public string Dir { get; set; } = "recommendations";
    public int WindowDays { get; set; } = 14;
    public string? GitHubToken { get; set; }
}
