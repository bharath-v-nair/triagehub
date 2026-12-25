using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>What an endpoint needs before its handler runs (ADR 0009, LLD §2).</summary>
public enum EndpointAccess
{
    /// <summary>Not an API endpoint (health, 404): no check.</summary>
    None,

    /// <summary>A registered device and a signed-in staff member (the default for <c>/api/v1</c>).</summary>
    Session,

    /// <summary>A registered device only: sign-in and resume.</summary>
    DeviceOnly,

    /// <summary>A signed-in session, or a paired display with its device credential alone (the live hub, display reads).</summary>
    SessionOrDisplay,

    /// <summary>Nothing: enrolment, pairing.</summary>
    Anonymous,

    /// <summary>A registered device's credential alone, no staff session, its own site scope (sign-in's ED pulse).</summary>
    SiteDevice,

    /// <summary>A short-lived token that a signed-in person made for an AI client, for a fixed list of read tools (ADR 0044 §9).</summary>
    ToolToken,
}

/// <summary>Endpoint conventions read by the CSRF, rate-limit and session middleware.</summary>
public static class Access
{
    public static TBuilder RequireSession<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.SessionRequired);

    public static TBuilder DeviceOnly<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.DeviceOnly);

    /// <summary>A paired display may call it with its device credential alone, read-only, at its own site (ADR 0009, review S4).</summary>
    public static TBuilder AllowDisplay<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.Display);

    /// <summary>The live hub: SignalR's long-polling transport posts text frames, so the JSON-only rule is waived; the XSRF header is still checked.</summary>
    public static TBuilder AllowHubFrames<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.HubFrames);

    /// <summary>
    /// Any registered device may call it with its device credential alone, before anyone signs in, read-only, at its own site; the
    /// endpoint decides which kinds of device get an answer (sign-in's ED pulse: counts only).
    /// </summary>
    public static TBuilder AllowEdDevice<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.SiteDevice);

    public static TBuilder WithoutSession<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.Anonymous);

    /// <summary>Every write needs the double-submit XSRF header (S1); the /api/v1 group sets it.</summary>
    public static TBuilder RequireCsrf<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.Csrf);

    /// <summary>Counts against the per-IP limit for sign-in, resume, enrolment and pairing (N41, S21).</summary>
    public static TBuilder LimitByIp<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.IpLimited);

    /// <summary>A POST that changes nothing, sent as POST to keep its text out of the address: limited and counted as a read.</summary>
    public static TBuilder ReadsOnly<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.ReadsOnly);

    /// <summary>Only the person's tool token opens it, never a cookie; it is a read (ADR 0044 §9).</summary>
    public static TBuilder RequireToolToken<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.ToolToken, Marker.ReadsOnly);

    /// <summary>The one kind of answer that browsers and proxies may keep: public totals, the same for everyone (ADR 0050).</summary>
    public static TBuilder MayBeKept<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(Marker.Kept);

    public static bool IsKept(HttpContext context) => Has(context, Marker.Kept);

    /// <summary>What the rate limits and the request figures call a write.</summary>
    public static bool IsWrite(HttpContext context) =>
        !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !Has(context, Marker.ReadsOnly);

    public static EndpointAccess Of(Endpoint? endpoint) => endpoint?.Metadata is not { } metadata ? EndpointAccess.None
        : metadata.GetMetadata<Marker>() is null ? EndpointAccess.None
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.ToolToken) ? EndpointAccess.ToolToken
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.DeviceOnly) ? EndpointAccess.DeviceOnly
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.Anonymous) ? EndpointAccess.Anonymous
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.SiteDevice) ? EndpointAccess.SiteDevice
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.Display) ? EndpointAccess.SessionOrDisplay
        : metadata.GetOrderedMetadata<Marker>().Any(m => m == Marker.SessionRequired) ? EndpointAccess.Session
        : EndpointAccess.None;

    internal static bool Has(HttpContext context, Marker marker) => context.GetEndpoint()?.Metadata.GetOrderedMetadata<Marker>().Contains(marker) == true;

    internal sealed class Marker(string name)
    {
        public static readonly Marker ToolToken = new("tool-token");
        public static readonly Marker ReadsOnly = new("reads-only");
        public static readonly Marker SessionRequired = new("session");
        public static readonly Marker DeviceOnly = new("device");
        public static readonly Marker Anonymous = new("anonymous");
        public static readonly Marker Kept = new("kept");
        public static readonly Marker Display = new("display");
        public static readonly Marker SiteDevice = new("site-device");
        public static readonly Marker HubFrames = new("hub-frames");
        public static readonly Marker Csrf = new("csrf");
        public static readonly Marker IpLimited = new("ip-limited");

        public override string ToString() => name;
    }
}
