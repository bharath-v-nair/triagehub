using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

public static class IdempotencyHeaders
{
    public const string Key = "Idempotency-Key";
    public const string Replayed = "Idempotent-Replayed";
}

/// <summary>
/// One result per command (ADR 0005, LLD §2, review S9). Every write carries the client's UUIDv7 command id as
/// <c>Idempotency-Key</c>. The receipt row (<c>platform.command_receipt</c>) is inserted in the request transaction before
/// the handler runs and completed with the response before commit, so it commits or rolls back with the change.
/// <list type="bullet">
/// <item>A resend with the same request (SHA-256 of method, path and body) gets the stored response, with
/// <c>Idempotent-Replayed: true</c>; a stored 2xx is replayed as 200 (OpenAPI <c>Replayed</c>).</item>
/// <item>The same key with a different request, or a key already used at another site, gets 422.</item>
/// <item>A concurrent duplicate's insert waits on the first one's uncommitted row; once that commits it is replayed,
/// and if it rolls back the duplicate runs the command itself.</item>
/// <item>A 5xx or an exception rolls back the receipt with everything else, so a resend runs the command again.</item>
/// <item>Receipts are kept 30 days, longer than any device stays offline, then pruned (<see cref="OutboxDispatcher.PruneAsync"/>).</item>
/// </list>
/// </summary>
public static class Idempotency
{
    public static readonly TimeSpan ReceiptLifetime = TimeSpan.FromDays(30);

    private const string HashItem = "TriageHub.RequestHash";

    /// <summary>Applies to every write (not GET, HEAD or OPTIONS) in the group, except endpoints marked <see cref="AllowWithoutIdempotencyKey"/>.</summary>
    public static TBuilder RequireIdempotency<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(IdempotentEndpoint.Instance).AddEndpointFilter(FilterAsync);

    /// <summary>For the few writes that are not commands from a device outbox (sign-in, resume).</summary>
    public static TBuilder AllowWithoutIdempotencyKey<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(WithoutKey.Instance);

    /// <summary>Hashes the request before model binding reads the body. Place after routing.</summary>
    public static IApplicationBuilder UseIdempotency(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Applies(context))
        {
            context.Items[HashItem] = await HashAsync(context.Request, context.RequestAborted);
        }

        await next(context);
    });

    private static bool Applies(HttpContext context) =>
        !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method)
        && context.GetEndpoint()?.Metadata is { } metadata
        && metadata.GetMetadata<IdempotentEndpoint>() is not null && metadata.GetMetadata<WithoutKey>() is null;

    private static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        if (!Applies(http))
        {
            return await next(invocation);
        }

        if (!Guid.TryParse(http.Request.Headers[IdempotencyHeaders.Key], out var key) || key.Version != 7)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Missing or invalid Idempotency-Key",
                detail: "Every write carries the client's UUIDv7 command id in the Idempotency-Key header.");
        }

        var transaction = http.RequestServices.GetRequiredService<RequestTransaction>();
        if (transaction.Scope is { Kind: "all" })
        {
            // Central roles read every site and write nothing (ADR 0006).
            return Problems.Result(StatusCodes.Status403Forbidden, "read_only", "Central roles cannot change site records");
        }

        if (transaction.Scope is not { Kind: "site", SiteId: { } siteId })
        {
            throw new InvalidOperationException("An idempotent write needs a site scope.");
        }

        var hash = http.Items[HashItem] as byte[] ?? throw new InvalidOperationException("UseIdempotency is missing from the pipeline.");
        var receipts = new Receipts(transaction, http.RequestServices.GetRequiredService<TimeProvider>(), http.RequestAborted);
        var actor = http.RequestServices.GetRequiredService<RequestActor>();
        var commandType = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.ToString();

        if (!await receipts.ClaimAsync(key, siteId, hash, commandType, actor))
        {
            return (IResult?)await receipts.FindAsync(key, hash) ?? TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Idempotency-Key already used", detail: "This key was used for a different request. Send a new command with a new key.");
        }

        var result = await next(invocation);
        if (result is IStatusCodeHttpResult { StatusCode: >= 500 })
        {
            return result;
        }

        var response = await CaptureAsync(result, http);
        if (response.StatusCode < 500)
        {
            await receipts.CompleteAsync(key, response);
        }

        return response;
    }

    private static async Task<byte[]> HashAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{request.Method}\n{request.PathBase}{request.Path}{request.QueryString}\n"));
        request.EnableBuffering();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        request.Body.Position = 0;
        return hash.GetHashAndReset();
    }

    /// <summary>Runs the handler's result against a scratch context so the same bytes can be stored and sent.</summary>
    private static async Task<StoredResponse> CaptureAsync(object? result, HttpContext http)
    {
        var scratch = new DefaultHttpContext { RequestServices = http.RequestServices };
        using var body = new MemoryStream();
        scratch.Response.Body = body;
        var asResult = result switch
        {
            IResult value => value,
            null => Results.Empty,
            string text => Results.Text(text),
            _ => Results.Json(result),
        };
        await asResult.ExecuteAsync(scratch);
        var headers = scratch.Response.Headers.ToDictionary(header => header.Key, header => header.Value.ToString());
        return new StoredResponse(scratch.Response.StatusCode, headers, body.ToArray(), Replayed: false);
    }

    private sealed record StoredResponse(int StatusCode, Dictionary<string, string> Headers, byte[] Body, bool Replayed) : IResult, IStatusCodeHttpResult
    {
        int? IStatusCodeHttpResult.StatusCode => StatusCode;

        public async Task ExecuteAsync(HttpContext http)
        {
            http.Response.StatusCode = Replayed && StatusCode is >= 200 and < 300 ? StatusCodes.Status200OK : StatusCode;
            foreach (var (name, value) in Headers)
            {
                http.Response.Headers[name] = value;
            }

            if (Replayed)
            {
                http.Response.Headers[IdempotencyHeaders.Replayed] = "true";
            }

            await http.Response.Body.WriteAsync(Body);
        }
    }

    private sealed class Receipts(RequestTransaction transaction, TimeProvider time, CancellationToken cancellationToken)
    {
        /// <summary>True when this request owns the key; false when a committed receipt (any site) already holds it.</summary>
        public async Task<bool> ClaimAsync(Guid key, Guid siteId, byte[] hash, string commandType, RequestActor actor)
        {
            var now = time.GetUtcNow();
            await using var command = Command("""
                insert into platform.command_receipt
                  (idempotency_key, site_id, request_hash, command_type, device_id, staff_id, received_at, expires_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8)
                on conflict (idempotency_key) do nothing
                """, key, siteId, hash, commandType, actor.DeviceId, actor.StaffId, now, now + ReceiptLifetime);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }

        /// <summary>The stored response when the key was used for this same request at this site; otherwise null.</summary>
        public async Task<StoredResponse?> FindAsync(Guid key, byte[] hash)
        {
            await using var command = Command(
                "select request_hash, response_status, response_headers, response_body from platform.command_receipt where idempotency_key = $1", key);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || !reader.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(hash))
            {
                return null;
            }

            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(2))!;
            return new StoredResponse(reader.GetInt32(1), headers, reader.GetFieldValue<byte[]>(3), Replayed: true);
        }

        public async Task CompleteAsync(Guid key, StoredResponse response)
        {
            await using var command = Command(
                "update platform.command_receipt set response_status = $2, response_headers = $3, response_body = $4 where idempotency_key = $1",
                key, response.StatusCode, new NpgsqlParameter { Value = JsonSerializer.Serialize(response.Headers), NpgsqlDbType = NpgsqlDbType.Jsonb },
                response.Body);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private NpgsqlCommand Command(string sql, params object?[] values) => transaction.CreateCommand(sql, values);
    }

    private sealed class IdempotentEndpoint
    {
        public static readonly IdempotentEndpoint Instance = new();
    }

    private sealed class WithoutKey
    {
        public static readonly WithoutKey Instance = new();
    }
}
