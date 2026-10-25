using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>
/// A small host wired like <c>Program</c> (errors, routing, request transaction, idempotency, platform services) with
/// test endpoints on a site-scoped <c>test.note</c> table, so the building blocks are tested without module endpoints.
/// The site scope and actor come from test headers, standing in for sign-in (step 1.3a).
/// </summary>
internal sealed class PlatformHost : IAsyncDisposable
{
    public const string SiteHeader = "X-Test-Site";
    public const string StaffHeader = "X-Test-Staff";

    private readonly WebApplication _app;

    private PlatformHost(WebApplication app) => _app = app;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => _app.Services;

    public TestClock Clock => (TestClock)_app.Services.GetRequiredService<TimeProvider>();

    /// <summary>Released by a test to let <c>POST /api/v1/slow-notes</c> finish.</summary>
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How many times a note handler ran (a replay does not run it).</summary>
    public int HandlerRuns => _handlerRuns;

    private int _handlerRuns;

    public static async Task<PlatformHost> StartAsync(TestDatabase database, Action<IServiceCollection>? services = null)
    {
        await NoteTable.CreateAsync(database.Owner);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["ConnectionStrings:Live"] = database.App;
        builder.Configuration["ConnectionStrings:System"] = database.System;
        builder.Configuration["Outbox:Enabled"] = "false";
        builder.Services.AddSingleton<TimeProvider>(new TestClock());
        builder.Services.AddPersistence(builder.Configuration).AddPlatform(builder.Configuration);
        builder.Services.AddModuleDbContext<NoteDbContext>(NoteDbContext.Schema);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        var host = new PlatformHost(app);
        app.UsePlatformErrors();
        app.UseRouting();
        app.UseRequestTransaction();
        app.Use(async (context, next) =>
        {
            var transaction = context.RequestServices.GetRequiredService<RequestTransaction>();
            if (transaction.IsActive && Guid.TryParse(context.Request.Headers[SiteHeader], out var siteId))
            {
                await transaction.ApplyScopeAsync(siteId == Guid.Empty ? SiteScope.AllSites : SiteScope.Site(siteId), context.RequestAborted);
            }

            if (Guid.TryParse(context.Request.Headers[StaffHeader], out var staffId))
            {
                context.RequestServices.GetRequiredService<RequestActor>().Set(staffId, "Nurse", deviceId: null);
            }

            await next(context);
        });
        app.UseIdempotency();
        host.MapEndpoints(app.MapGroup("/api/v1").RequireRequestTransaction().RequireIdempotency());
        await app.StartAsync();
        host.Client = app.GetTestClient();
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>A write request with the given idempotency key and site scope.</summary>
    public static HttpRequestMessage Write(HttpMethod method, string path, Guid? key, Guid siteId, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (key is { } value)
        {
            request.Headers.Add(IdempotencyHeaders.Key, value.ToString());
        }

        request.Headers.Add(SiteHeader, siteId.ToString());
        return request;
    }

    public static HttpRequestMessage NewNote(Guid key, Guid siteId, string text = "chest pain", Guid? staffId = null)
    {
        var request = Write(HttpMethod.Post, "/api/v1/notes", key, siteId, new NoteBody(text, "Synthetic Person"));
        if (staffId is { } staff)
        {
            request.Headers.Add(StaffHeader, staff.ToString());
        }

        return request;
    }

    private void MapEndpoints(RouteGroupBuilder api)
    {
        api.MapPost("/notes", (NoteBody body, NoteDbContext db, Outbox outbox, IIdGenerator ids, RequestTransaction transaction, CancellationToken cancel) =>
            AddNoteAsync(body, db, outbox, ids, transaction, cancel));

        api.MapPost("/slow-notes", async (NoteBody body, NoteDbContext db, Outbox outbox, IIdGenerator ids, RequestTransaction transaction, CancellationToken cancel) =>
        {
            await Gate.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel);
            return await AddNoteAsync(body, db, outbox, ids, transaction, cancel);
        });

        // Two notes in one SaveChanges: one audit row each.
        api.MapPost("/note-pairs", async (NoteBody body, NoteDbContext db, IIdGenerator ids, RequestTransaction transaction) =>
        {
            var siteId = transaction.Scope!.SiteId!.Value;
            db.Notes.AddRange(new Note { Id = ids.NewId(), SiteId = siteId, Text = body.Text, Patient = body.Patient },
                new Note { Id = ids.NewId(), SiteId = siteId, Text = body.Text + " (2)", Patient = body.Patient });
            await db.SaveChangesAsync();
            return TypedResults.NoContent();
        });

        api.MapPut("/notes/{id:guid}", async (Guid id, NoteBody body, NoteDbContext db) =>
        {
            var note = await db.Notes.SingleAsync(n => n.Id == id);
            note.Text = body.Text;
            await db.SaveChangesAsync();
            return TypedResults.NoContent();
        });

        api.MapDelete("/notes/{id:guid}", async (Guid id, NoteDbContext db) =>
        {
            db.Notes.Remove(await db.Notes.SingleAsync(n => n.Id == id));
            await db.SaveChangesAsync();
            return TypedResults.NoContent();
        });

        api.MapGet("/notes/{id:guid}", async (Guid id, NoteDbContext db) =>
            await db.Notes.SingleOrDefaultAsync(n => n.Id == id) is { } note ? Results.Ok(new { note.Id, note.Text }) : Results.NotFound());

        // Saves a note, then fails: nothing it did may be committed.
        api.MapPost("/failing-notes", async (NoteBody body, NoteDbContext db, Outbox outbox, IIdGenerator ids, RequestTransaction transaction, CancellationToken cancel) =>
        {
            await AddNoteAsync(body, db, outbox, ids, transaction, cancel);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        api.MapPost("/slow-failing-notes", async (NoteBody body, NoteDbContext db, Outbox outbox, IIdGenerator ids, RequestTransaction transaction, CancellationToken cancel) =>
        {
            await Gate.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel);
            await AddNoteAsync(body, db, outbox, ids, transaction, cancel);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        api.MapPost("/conflicts", () =>
        {
            Interlocked.Increment(ref _handlerRuns);
            return TypedResults.Problem(title: "Disposition already recorded", statusCode: StatusCodes.Status409Conflict);
        });

        api.MapPost("/throws", string () => throw new InvalidOperationException("Synthetic failure with secret detail"));

        api.MapPost("/sign-in", () => TypedResults.NoContent()).AllowWithoutIdempotencyKey();
    }

    private async Task<IResult> AddNoteAsync(
        NoteBody body, NoteDbContext db, Outbox outbox, IIdGenerator ids, RequestTransaction transaction, CancellationToken cancel)
    {
        Interlocked.Increment(ref _handlerRuns);
        var siteId = transaction.Scope!.SiteId!.Value;
        var note = new Note { Id = ids.NewId(), SiteId = siteId, Text = body.Text, Patient = body.Patient };
        db.Notes.Add(note);
        await db.SaveChangesAsync(cancel);
        await outbox.EnqueueAsync(new OutboxEvent(siteId, "NoteAdded", "test.note", note.Id.ToString(), new { note.Id, note.Text }), cancel);
        return TypedResults.Created($"/api/v1/notes/{note.Id}", new { note.Id, note.Text });
    }
}

internal sealed record NoteBody(string Text, string Patient);

internal sealed class Note
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public required string Text { get; set; }

    /// <summary>Identifying: never copied into the audit log.</summary>
    public required string Patient { get; set; }
}

internal sealed class NoteDbContext(DbContextOptions<NoteDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "test";

    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Note>(note =>
        {
            note.ToTable("note");
            note.Property(n => n.Patient).IsIdentifying();
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Creates <c>test.note</c> as the owner, with the same grants and site policies a module migration applies.</summary>
internal static class NoteTable
{
    public static async Task CreateAsync(string ownerConnectionString)
    {
        var migration = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        migration.Sql("create schema if not exists test;");
        migration.GrantSchemaToRuntimeRoles("test");
        migration.Sql("create table if not exists test.note (id uuid primary key, site_id uuid not null, text text not null, patient text not null);");
        migration.Sql("drop policy if exists site_read on test.note; drop policy if exists site_write on test.note;");
        migration.EnableSiteIsolation("test", "note");

        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync();
        foreach (var operation in migration.Operations.OfType<SqlOperation>())
        {
            await using var command = new NpgsqlCommand(operation.Sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>A clock the test sets; starts at a fixed instant so ids and audit times are predictable.</summary>
internal sealed class TestClock : TimeProvider
{
    public static readonly DateTimeOffset Start = new(2026, 10, 25, 4, 30, 0, TimeSpan.Zero);

    public DateTimeOffset Now { get; set; } = Start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Replaces an already registered service in a <see cref="PlatformHost"/>.</summary>
internal static class TestServices
{
    public static IServiceCollection Replace<TService>(this IServiceCollection services, TService instance) where TService : class
    {
        services.RemoveAll<TService>();
        services.AddSingleton(instance);
        return services;
    }
}
