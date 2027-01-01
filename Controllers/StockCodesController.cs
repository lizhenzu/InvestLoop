using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Services.Stocks;

namespace MyAsset.Controllers;

public record StockCodesViewModel(int Count, DateTime? UploadedAt, string? Message, string? Error);

public class StockCodesController : Controller
{
    private const long MaxFileBytes = 10 * 1024 * 1024;

    private readonly AppDbContext _db;

    public StockCodesController(AppDbContext db) => _db = db;

    public async Task<IActionResult> Index() => View(new StockCodesViewModel(
        await _db.StockCodes.CountAsync(),
        await _db.StockCodes.MaxAsync(s => (DateTime?)s.UploadedAt),
        TempData["ScMsg"] as string,
        TempData["ScErr"] as string));

    // 기존 목록을 모두 지우고 파일의 목록으로 바꾼다. 중간에 실패하면 기존 목록이 그대로 남는다
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> Upload(IFormFile? file)
    {
        if (file == null || file.Length == 0) return Fail("파일을 골라 주세요.");
        if (file.Length > MaxFileBytes) return Fail("10MB보다 큰 파일은 올릴 수 없어요.");

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        stream.Position = 0;
        var parsed = StockCodeExcel.Parse(stream, DateTime.UtcNow.AddHours(9));
        if (parsed.Error != null) return Fail(parsed.Error);

        await using (var tx = await _db.Database.BeginTransactionAsync())
        {
            await _db.StockCodes.ExecuteDeleteAsync();
            _db.StockCodes.AddRange(parsed.Items);
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        TempData["ScMsg"] = $"기존 목록을 지우고 {parsed.Items.Count:N0}종목을 저장했어요."
            + (parsed.Skipped > 0 ? $" 형식이 맞지 않아 {parsed.Skipped:N0}줄은 건너뛰었어요." : "");
        return RedirectToAction(nameof(Index));
    }

    // 체결 입력의 종목 검색
    public async Task<IActionResult> Search(string? q)
    {
        q = (q ?? "").Trim();
        if (q.Length == 0 || q.Length > 50) return Json(Array.Empty<object>());
        var found = await _db.StockCodes.AsNoTracking()
            .Where(s => s.Name.Contains(q) || s.Code.StartsWith(q))
            .OrderByDescending(s => s.Name == q || s.Code == q)
            .ThenByDescending(s => s.Name.StartsWith(q))
            .ThenBy(s => s.Name)
            .Take(20)
            .Select(s => new { s.Code, s.Name, s.Market })
            .ToListAsync();
        return Json(found);
    }

    private IActionResult Fail(string message)
    {
        TempData["ScErr"] = message;
        return RedirectToAction(nameof(Index));
    }
}
