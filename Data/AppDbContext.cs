using Microsoft.EntityFrameworkCore;
using MyAsset.Models;

namespace MyAsset.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<StockCode> StockCodes => Set<StockCode>();
    public DbSet<TradeJournal> TradeJournals => Set<TradeJournal>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<PositionPlanChange> PositionPlanChanges => Set<PositionPlanChange>();
    public DbSet<CashBalance> CashBalances => Set<CashBalance>();
    public DbSet<PositionPrice> PositionPrices => Set<PositionPrice>();
    public DbSet<Watchlist> Watchlists => Set<Watchlist>();
    public DbSet<WatchlistTranche> WatchlistTranches => Set<WatchlistTranche>();
    public DbSet<HomeTask> HomeTasks => Set<HomeTask>();
    public DbSet<HomeTaskCheck> HomeTaskChecks => Set<HomeTaskCheck>();
    public DbSet<StockBookmark> StockBookmarks => Set<StockBookmark>();
    public DbSet<PriceAlert> PriceAlerts => Set<PriceAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TradeJournal>().Property(e => e.UnitPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<TradeJournal>().Property(e => e.TargetPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<TradeJournal>().Property(e => e.StopPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<TradeJournal>().Property(e => e.TradeDate).HasColumnType("date");
        modelBuilder.Entity<TradeJournal>().HasIndex(e => e.TradeDate);
        modelBuilder.Entity<TradeJournal>().HasIndex(e => e.PositionId);

        modelBuilder.Entity<Position>().Property(e => e.OpenedAt).HasColumnType("date");
        modelBuilder.Entity<Position>().Property(e => e.ClosedAt).HasColumnType("date");
        modelBuilder.Entity<Position>().Property(e => e.StopPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<Position>().Property(e => e.TargetPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<Position>().Property(e => e.MaxWeightPct).HasColumnType("decimal(5,2)");
        modelBuilder.Entity<Position>().HasIndex(e => new { e.StockCode, e.Status });
        // 운영 DB와 같은 외래키 (Program.cs DDL: ON DELETE NO ACTION) → 포지션을 지우기 전에 이력을 먼저 지워야 한다
        modelBuilder.Entity<PositionPlanChange>()
            .HasOne<Position>().WithMany()
            .HasForeignKey(e => e.PositionId)
            .HasConstraintName("FK_PositionPlanChanges_Positions")
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CashBalance>().Property(e => e.AsOfDate).HasColumnType("date");
        modelBuilder.Entity<CashBalance>().Property(e => e.Amount).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<Watchlist>().Property(e => e.BasisDate).HasColumnType("date");
        modelBuilder.Entity<Watchlist>().Property(e => e.StopPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<Watchlist>().Property(e => e.MaxWeightPct).HasColumnType("decimal(5,2)");
        modelBuilder.Entity<Watchlist>().Property(e => e.FirstBuyPrice).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<Watchlist>().Property(e => e.DeviationPct).HasColumnType("decimal(7,2)");
        modelBuilder.Entity<Watchlist>().HasIndex(e => new { e.StockCode, e.Status }).HasDatabaseName("IX_Watchlists_StockCode_Status");
        modelBuilder.Entity<WatchlistTranche>().Property(e => e.Price).HasColumnType("decimal(18,0)");
        modelBuilder.Entity<WatchlistTranche>().Property(e => e.WeightPct).HasColumnType("decimal(5,2)");
        // DDL(Program.cs, SQL/Watchlist_20261010.sql)과 같은 외래키. 관찰 항목을 지우려면 차수를 먼저 지운다
        modelBuilder.Entity<WatchlistTranche>()
            .HasOne<Watchlist>().WithMany(w => w.Tranches)
            .HasForeignKey(e => e.WatchlistId)
            .HasConstraintName("FK_WatchlistTranches_Watchlists")
            .OnDelete(DeleteBehavior.NoAction);

        // 홈 오늘 할 일
        modelBuilder.Entity<HomeTask>().Property(e => e.StartDate).HasColumnType("date");
        modelBuilder.Entity<HomeTaskCheck>().Property(e => e.TaskDate).HasColumnType("date");
        modelBuilder.Entity<HomeTaskCheck>().HasIndex(e => new { e.TaskDate, e.TaskKey }).IsUnique();

        // 매수 북마크 (기다리는 종목)
        modelBuilder.Entity<StockBookmark>(e =>
        {
            e.Property(x => x.StockCode).HasMaxLength(20);
            e.Property(x => x.StockName).HasMaxLength(100);
            e.Property(x => x.Memo).HasMaxLength(300);
            e.Property(x => x.WaitPrice).HasColumnType("decimal(18,0)");
            e.HasIndex(x => x.StockCode).IsUnique();
        });

        // 가격 알림 (매수한 종목의 알림 가격)
        modelBuilder.Entity<PriceAlert>(e =>
        {
            e.Property(x => x.StockCode).HasMaxLength(20);
            e.Property(x => x.StockName).HasMaxLength(100);
            e.Property(x => x.Memo).HasMaxLength(PriceAlert.MemoMax);
            e.Property(x => x.AlertPrice).HasColumnType("decimal(18,0)");
            e.Property(x => x.BandPct).HasColumnType("decimal(5,2)");
            e.HasIndex(x => x.StockCode);
        });

        modelBuilder.Entity<PositionPrice>().HasKey(e => e.StockCode);
        modelBuilder.Entity<PositionPrice>().Property(e => e.Price).HasColumnType("decimal(18,0)");
    }
}
