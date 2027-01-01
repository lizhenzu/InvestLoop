using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Home;
using MyAsset.Services.Journal;
using MyAsset.Services.Reports;

namespace MyAsset.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly AppDbContext _db;
        private readonly TodayService _today;
        private readonly PriceRefreshService _prices;

        private readonly IReportSource _reports;

        public HomeController(ILogger<HomeController> logger, AppDbContext db, TodayService today, PriceRefreshService prices, IReportSource reports)
        {
            _reports = reports;
            _logger = logger;
            _db = db;
            _today = today;
            _prices = prices;
        }

        // 한국 표준시 (UTC+9, 서머타임 없음)
        private static DateTime KoreaNow() => DateTime.UtcNow.AddHours(9);

        // 메인 = 오늘 할 일 (C안). 할 일을 못 만들어도 메뉴는 쓸 수 있게 화면은 띄운다
        public async Task<IActionResult> Index()
        {
            TodayPageViewModel vm;
            try
            {
                vm = await _today.BuildAsync(KoreaNow());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "오늘 할 일 계산 실패");
                vm = new TodayPageViewModel { Now = KoreaNow(), LoadError = "오늘 할 일을 불러오지 못했어요. 메뉴(☰)에서 각 화면은 그대로 쓸 수 있어요." };
            }
            vm.Message = TempData["HomeMsg"] as string;
            // 리포트는 못 읽어도 홈은 그대로 뜬다 (카드만 안 보임)
            var ct = HttpContext.RequestAborted;
            vm.Reports = await ReportSummaries.LatestAsync(_reports, await _reports.ListAsync(ct), ct);
            return View(vm);
        }

        // 체크 켜기·끄기 (화면에서 fetch 로 부름, 실패하면 화면이 원래대로 되돌림)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Toggle(string? key, bool done)
        {
            if (!TodayBoardBuilder.IsValidKey(key))
                return BadRequest(new { ok = false, message = "할 일을 찾지 못했어요." });
            try
            {
                await _today.SetCheckAsync(key!.Trim(), done, KoreaNow());
            }
            catch (DbUpdateException)
            {
                // 두 번 빨리 눌러 같은 행이 이미 들어간 경우: 결과는 같으니 성공으로 본다
            }
            return Json(new { ok = true });
        }

        // 내 할 일 추가
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddTask(string? title, byte stage, string? repeat, byte? dow)
        {
            var t = title?.Trim();
            if (string.IsNullOrEmpty(t))
            {
                TempData["HomeMsg"] = "할 일 내용을 적어 주세요.";
                return RedirectToAction(nameof(Index));
            }
            if (t.Length > HomeTask.TitleMax) t = t[..HomeTask.TitleMax];
            var r = HomeTask.RepeatTypes.Contains(repeat) ? repeat! : HomeTask.RepeatOnce;
            var now = KoreaNow();
            _db.HomeTasks.Add(new HomeTask
            {
                Title = t,
                Stage = Math.Min(stage, (byte)TodayStage.Weekend),
                RepeatType = r,
                RepeatDow = r == HomeTask.RepeatWeekly ? (byte)Math.Min(dow ?? (byte)now.DayOfWeek, (byte)6) : null,
                StartDate = now.Date,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
            await _db.SaveChangesAsync();
            TempData["HomeMsg"] = $"'{t}'을(를) 추가했어요.";
            return RedirectToAction(nameof(Index));
        }

        // 내 할 일 빼기 (기록은 남기고 숨김)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveTask(int id)
        {
            var t = await _db.HomeTasks.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
            if (t != null)
            {
                t.IsActive = false;
                t.UpdatedAt = KoreaNow();
                await _db.SaveChangesAsync();
                TempData["HomeMsg"] = $"'{t.Title}'을(를) 목록에서 뺐어요.";
            }
            return RedirectToAction(nameof(Index));
        }

        // [보유·관찰 현재가 갱신]: 매매일지와 같은 서비스, 끝나면 홈으로
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RefreshPrices()
        {
            var r = await _prices.RefreshOpenPositionsAsync(KoreaNow(), HttpContext.RequestAborted);
            TempData["HomeMsg"] = $"현재가를 {r.Saved}종목 저장했어요."
                + (r.FailedNames.Count > 0 ? $" 가져오기 실패 {r.FailedNames.Count}종목: {string.Join(", ", r.FailedNames)}." : "");
            return RedirectToAction(nameof(Index));
        }

        // 예수금 저장: 매매일지와 같은 규칙, 이력을 남기려고 매번 새 행
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveCash(decimal? amount)
        {
            var error = CashRules.Validate(ModelState.IsValid ? amount : null);
            if (error != null)
            {
                TempData["HomeMsg"] = error;
                return RedirectToAction(nameof(Index));
            }
            var now = KoreaNow();
            _db.CashBalances.Add(new CashBalance { AsOfDate = now.Date, Amount = Math.Floor(amount!.Value), CreatedAt = now });
            await _db.SaveChangesAsync();
            TempData["HomeMsg"] = $"예수금 {Math.Floor(amount.Value):N0}원을 저장했어요.";
            return RedirectToAction(nameof(Index));
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
