using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Board.Internal;

namespace TriageHub.Modules.Board;

/// <summary>Board: read models for the board, re-triage list, display and staff wall board; change feed (schema "board").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class BoardModule
{
    public static IServiceCollection AddBoardModule(this IServiceCollection services, IConfiguration configuration) => services;

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapBoardModule(this IEndpointRouteBuilder api)
    {
        BoardEndpoints.Map(api);
        ChangeEndpoints.Map(api);
        WallBoardEndpoints.Map(api);
        PulseEndpoints.Map(api);
        return api;
    }
}
