using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>Who wrote a command, and the signature that proves it (ADR 0015 B5). <paramref name="Signature"/> is null until step 1.3b.</summary>
public sealed record CommandAuthor(Guid StaffId, IReadOnlyList<string> Roles, Guid SiteId, string? Signature)
{
    public bool InRole(params string[] roles) => roles.Any(Roles.Contains);
}

/// <summary>
/// The one place a handler asks who authored the command. Today the author is the signed-in session. Step 1.3b replaces
/// this implementation with one that reads <c>X-Staff-Id</c> and <c>X-Command-Signature</c>, checks the signature against
/// that author's <c>device_session</c> as it stood at creation time, and returns null for a command it cannot attribute;
/// handlers do not change.
/// </summary>
public interface ICommandAuthor
{
    CommandAuthor? Resolve(HttpContext http);
}

internal sealed class SessionCommandAuthor : ICommandAuthor
{
    public CommandAuthor? Resolve(HttpContext http)
    {
        var session = http.RequestServices.GetRequiredService<RequestSession>();
        return session is { StaffId: { } staff, SiteId: { } site } && !session.IsCentral ? new CommandAuthor(staff, session.Roles, site, null) : null;
    }
}

public static class CommandAuthorRegistration
{
    /// <summary>Registers the session-based author; step 1.3b registers its own before this and wins.</summary>
    public static IServiceCollection AddCommandAuthor(this IServiceCollection services)
    {
        services.TryAddSingleton<ICommandAuthor, SessionCommandAuthor>();
        return services;
    }
}
