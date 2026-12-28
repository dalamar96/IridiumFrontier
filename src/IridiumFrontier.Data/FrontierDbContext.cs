using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace IridiumFrontier.Data;

public sealed class FrontierDbContext(DbContextOptions<FrontierDbContext> options) : DbContext(options)
{
    public DbSet<GameEntity> Games => Set<GameEntity>();
    public DbSet<PlayerEntity> Players => Set<PlayerEntity>();
    public DbSet<GameSnapshotEntity> GameSnapshots => Set<GameSnapshotEntity>();
    public DbSet<PlayerDecisionEntity> PlayerDecisions => Set<PlayerDecisionEntity>();
    public DbSet<GameEventEntity> GameEvents => Set<GameEventEntity>();
    public DbSet<MarketOrderEntity> MarketOrders => Set<MarketOrderEntity>();
    public DbSet<MarketTransactionEntity> MarketTransactions => Set<MarketTransactionEntity>();
    public DbSet<EconomicFlowEntity> EconomicFlows => Set<EconomicFlowEntity>();
    public DbSet<PriceHistoryEntity> PriceHistory => Set<PriceHistoryEntity>();
    public DbSet<RoundMetricEntity> RoundMetrics => Set<RoundMetricEntity>();
    public DbSet<ExperimentEntity> Experiments => Set<ExperimentEntity>();
    public DbSet<ExperimentRunEntity> ExperimentRuns => Set<ExperimentRunEntity>();
    public DbSet<ModelCallEntity> ModelCalls => Set<ModelCallEntity>();
    public DbSet<LessonEntity> Lessons => Set<LessonEntity>();
    public DbSet<GameLessonEntity> GameLessons => Set<GameLessonEntity>();
    public DbSet<ReviewEntity> Reviews => Set<ReviewEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<GameEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.HasMany(x => x.Players).WithOne().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UpdatedUtc);
        });
        model.Entity<PlayerEntity>().HasKey(x => new { x.GameId, x.Seat });

        Child<GameSnapshotEntity>(model).HasKey(x => new { x.GameId, x.PhaseSequence });
        var decisions = Child<PlayerDecisionEntity>(model);
        decisions.HasKey(x => x.Id);
        decisions.HasIndex(x => new { x.GameId, x.PhaseSequence, x.Seat }).IsUnique().HasFilter("\"Accepted\" = 1");
        decisions.HasIndex(x => new { x.GameId, x.DecisionId }).IsUnique().HasFilter("\"Accepted\" = 1");
        Child<GameEventEntity>(model).HasKey(x => new { x.GameId, x.PhaseSequence, x.Sequence });
        Child<MarketOrderEntity>(model).HasKey(x => new { x.GameId, x.Round, x.OrderId });
        Child<MarketTransactionEntity>(model).HasKey(x => new { x.GameId, x.Round, x.Sequence });
        var flows = Child<EconomicFlowEntity>(model);
        flows.HasKey(x => x.Id);
        flows.HasIndex(x => new { x.GameId, x.Round });
        Child<PriceHistoryEntity>(model).HasKey(x => new { x.GameId, x.Round, x.Commodity });
        Child<RoundMetricEntity>(model).HasKey(x => new { x.GameId, x.Round, x.Seat });

        model.Entity<LessonEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Model);
        });
        Child<GameLessonEntity>(model).HasKey(x => new { x.GameId, x.Seat, x.LessonId });
        Child<ReviewEntity>(model).HasKey(x => new { x.GameId, x.Seat });
        model.Entity<ExperimentEntity>().HasKey(x => x.Id);
        model.Entity<ExperimentRunEntity>(e =>
        {
            e.HasKey(x => new { x.ExperimentId, x.RunIndex });
            e.HasOne<ExperimentEntity>().WithMany().HasForeignKey(x => x.ExperimentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<GameEntity>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<ModelCallEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne<GameEntity>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> Child<T>(ModelBuilder model)
        where T : class
    {
        var entity = model.Entity<T>();
        entity.HasOne<GameEntity>().WithMany().HasForeignKey("GameId").OnDelete(DeleteBehavior.Cascade);
        return entity;
    }

    public static DbContextOptions<FrontierDbContext> OptionsFor(string databasePath) =>
        new DbContextOptionsBuilder<FrontierDbContext>().UseFrontierSqlite(databasePath).Options;
}

public static class FrontierSqlite
{
    public const int BusyTimeoutMilliseconds = 5000;

    public static TBuilder UseFrontierSqlite<TBuilder>(this TBuilder builder, string databasePath)
        where TBuilder : DbContextOptionsBuilder
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            DefaultTimeout = BusyTimeoutMilliseconds / 1000,
        }.ToString();
        builder.UseSqlite(connection);
        builder.AddInterceptors(new PragmaInterceptor());
        return builder;
    }

    private sealed class PragmaInterceptor : DbConnectionInterceptor
    {
        private const string Sql = "PRAGMA busy_timeout = 5000;";

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = Sql;
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}

/// <summary>Used only by the dotnet-ef tool to author migrations.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FrontierDbContext>
{
    public FrontierDbContext CreateDbContext(string[] args) =>
        new(FrontierDbContext.OptionsFor("design-time.db"));
}
