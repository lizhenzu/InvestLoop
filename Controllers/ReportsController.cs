using Microsoft.AspNetCore.Mvc;
using MyAsset.Services.Reports;

namespace MyAsset.Controllers
{
    // 주간 리포트 보기 (읽기 전용). 원문은 저장소의 research/ 폴더
    public class ReportsController : Controller
    {
        private readonly IReportSource _source;

        public ReportsController(IReportSource source) => _source = source;

        public Task<IActionResult> Index() => List(null, "리포트 전체");

        public Task<IActionResult> Reviews() => List("sat_review", "① 복기 리포트");

        public Task<IActionResult> Plans() => List("sun_plan", "③ 매매 계획·위험 심사");

        private async Task<IActionResult> List(string? kind, string heading)
        {
            var ct = HttpContext.RequestAborted;
            var list = await _source.ListAsync(ct);
            if (kind != null) list = list with { Files = list.Files.Where(f => f.Kind == kind).ToList() };
            var latest = await ReportSummaries.LatestAsync(_source, list, ct);
            ViewData["Heading"] = heading;
            return View("Index", new ReportIndexViewModel(latest, list.Files, list.Error));
        }

        public async Task<IActionResult> Show(string? id)
        {
            var file = ReportFile.FromName(id + ".md");
            if (file == null) return NotFound();
            return await Page($"{file.Date:yyyy-MM-dd} {file.KindName}", $"{GitHubReportSource.ReportDir}/{file.Name}");
        }

        public Task<IActionResult> Notes() => Page("실수·실패노트", "research/journal/02_trade_journal.md");

        public Task<IActionResult> Principles() => Page("투자 원칙", "research/docs/01_guru_principles.md");

        private async Task<IActionResult> Page(string heading, string path)
        {
            var r = await _source.ReadAsync(path, HttpContext.RequestAborted);
            return View("Show", new ReportPageViewModel(heading, r.Document, r.Error));
        }
    }
}
