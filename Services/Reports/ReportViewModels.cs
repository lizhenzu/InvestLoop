namespace MyAsset.Services.Reports;

// 홈 카드·목록의 한 줄
public record ReportSummary(ReportFile File, ReportDocument? Document);

public record ReportIndexViewModel(IReadOnlyList<ReportSummary> Latest, IReadOnlyList<ReportFile> All, string? Error);

public record ReportPageViewModel(string Heading, ReportDocument? Document, string? Error);

public static class ReportSummaries
{
    // 토요 복기·다음 주 준비 각각의 가장 최근 것
    public static async Task<IReadOnlyList<ReportSummary>> LatestAsync(IReportSource source, ReportList list, CancellationToken ct)
    {
        var latest = list.Files.GroupBy(f => f.Kind).Select(g => g.First())
            .OrderBy(f => f.Kind, StringComparer.Ordinal).ToList();
        var texts = await Task.WhenAll(latest.Select(f => source.ReadAsync($"{GitHubReportSource.ReportDir}/{f.Name}", ct)));
        return latest.Select((f, i) => new ReportSummary(f, texts[i].Document)).ToList();
    }
}
