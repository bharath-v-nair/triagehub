using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Owns the <c>platform</c> schema (review N6): <c>command_receipt</c>, <c>outbox</c>, <c>change_feed</c>,
/// <c>feed_version</c>, <c>dispatcher_lease</c>. It maps no entities: these tables need explicit locking
/// (<c>on conflict</c>, <c>for update</c>), so the building blocks reach them with SQL, and the migration is SQL too.
/// </summary>
internal sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "platform";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class PlatformDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<PlatformDbContext>(PlatformDbContext.Schema));
}
