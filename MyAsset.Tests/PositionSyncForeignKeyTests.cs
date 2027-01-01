using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyAsset.Data;
using MyAsset.Models;
using MyAsset.Services.Journal;
using Xunit;

namespace MyAsset.Tests;

// 운영 DB에는 FK_PositionPlanChanges_Positions(ON DELETE NO ACTION)가 있다.
// InMemory는 외래키를 검사하지 않으므로, 외래키를 실제로 지키는 SQLite로 삭제 순서를 확인한다.
public sealed class PositionSyncForeignKeyTests : IDisposable
{
    static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0);

    readonly SqliteConnection _conn;
    readonly DbContextOptions<AppDbContext> _options;

    public PositionSyncForeignKeyTests()
    {
        _conn = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        _conn.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _conn.Dispose();

    AppDbContext NewDb() => new(_options);

    static TradeJournal Fill(string code, DateTime date, string type, int qty, decimal price) => new()
    {
        TradeDate = date, TradeType = type, StockCode = code, StockName = code, Quantity = qty, UnitPrice = price, CreatedAt = Now,
    };

    [Fact]
    public void Model_DeclaresPlanChangeForeignKey_NoAction()
    {
        using var db = NewDb();
        var fk = Assert.Single(db.Model.FindEntityType(typeof(PositionPlanChange))!.GetForeignKeys());

        Assert.Equal(typeof(Position), fk.PrincipalEntityType.ClrType);
        Assert.Equal("FK_PositionPlanChanges_Positions", fk.GetConstraintName());
        Assert.Equal(DeleteBehavior.NoAction, fk.DeleteBehavior);
    }

    [Fact]
    public async Task Sync_DeletesOrphanPositionAndHistory_WithForeignKeyEnforced()
    {
        using (var db = NewDb())
        {
            db.TradeJournals.AddRange(
                Fill("A", new DateTime(2026, 1, 1), "매수", 10, 1_000),
                Fill("B", new DateTime(2026, 1, 2), "매수", 5, 2_000));
            await db.SaveChangesAsync();
            await new PositionSyncService(db).SyncAllAsync(Now);
        }

        using (var db = NewDb())
        {
            // 외래키가 실제로 걸려 있는지: 이력이 있는 포지션을 바로 지우면 실패해야 한다
            Assert.Equal(2, await db.PositionPlanChanges.CountAsync());
            db.TradeJournals.RemoveRange(db.TradeJournals.Where(t => t.StockCode == "A"));
            await db.SaveChangesAsync();
        }

        SyncReport report;
        using (var db = NewDb())
            report = await new PositionSyncService(db).SyncStocksAsync(new[] { "A" }, Now);

        Assert.Equal(1, report.Deleted);
        using var check = NewDb();
        Assert.Equal(new[] { "B" }, await check.Positions.Select(p => p.StockCode).ToListAsync());
        Assert.Equal(1, await check.PositionPlanChanges.CountAsync());
    }

    [Fact]
    public async Task ForeignKey_IsEnforced_ByThisTestDatabase()
    {
        using var db = NewDb();
        db.PositionPlanChanges.Add(new PositionPlanChange { PositionId = 999, ChangedAt = Now, Field = "PlanStatus" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
