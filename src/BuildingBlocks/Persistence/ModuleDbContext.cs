using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// Base for every module's DbContext: snake_case columns, and a site query filter on every entity with a
/// <c>SiteId</c> as defence in depth behind row-level security (ADR 0006).
/// </summary>
public abstract partial class ModuleDbContext(DbContextOptions options, RequestTransaction? requestTransaction) : DbContext(options)
{
    public const string SiteIdProperty = "SiteId";

    // Read by the query filters each time a query runs, so a scope applied after the context was made still counts.
    private string? ScopeKind => requestTransaction?.Scope?.Kind;

    private Guid? ScopeSiteId => requestTransaction?.Scope?.SiteId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(SnakeCase(property.Name));
            }

            if (entity.FindProperty(SiteIdProperty) is not null)
            {
                Expression<Func<Guid?, bool>> inScope = siteId =>
                    ScopeKind == "all" || ScopeKind == "system" || (ScopeKind == "site" && siteId == ScopeSiteId);
                var row = Expression.Parameter(entity.ClrType, "row");
                var rowSiteId = Expression.Convert(Expression.Property(row, SiteIdProperty), typeof(Guid?));
                var body = ReplacingExpressionVisitor.Replace(inScope.Parameters[0], rowSiteId, inScope.Body);
                modelBuilder.Entity(entity.ClrType).HasQueryFilter(Expression.Lambda(body, row));
            }
        }
    }

    private static string SnakeCase(string name) => WordStart().Replace(name, "_$1").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z0-9])([A-Z])")]
    private static partial Regex WordStart();
}
