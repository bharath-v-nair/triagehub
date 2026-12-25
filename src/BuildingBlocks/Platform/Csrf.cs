using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Double-submit XSRF token on every state-changing call, sign-in included (review S1, ADR 0015). The server sets a
/// <c>__Host-</c> cookie that script can read; the client copies it into <c>X-XSRF-TOKEN</c> (Angular's XSRF support, with
/// the cookie name configured). A cross-site page cannot read the cookie, and <c>SameSite=Strict</c> keeps the session
/// cookies off cross-site requests. A write with a body must also be JSON, which a plain HTML form cannot send; the live
/// hub's long-polling transport posts SignalR frames as text, so there the XSRF header is the check.
/// </summary>
public static class Csrf
{
    public const string CookieName = "__Host-th_xsrf";
    public const string HeaderName = "X-XSRF-TOKEN";

    public static IApplicationBuilder UseCsrf(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        // An answer that a shared cache may keep carries no cookie: everyone would get the same token (ADR 0050). It is a read.
        if (!Access.Has(context, Access.Marker.Csrf) || (Access.IsKept(context) && !Access.IsWrite(context)))
        {
            await next(context);
            return;
        }

        var cookie = context.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(cookie))
        {
            // Set on the first API response so the client can send it back; a request without it has failed the check below.
            context.Response.Cookies.Append(CookieName, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('='),
                new CookieOptions { Secure = true, HttpOnly = false, SameSite = SameSiteMode.Strict, Path = "/" });
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method))
        {
            var header = context.Request.Headers[HeaderName].ToString();
            if (string.IsNullOrEmpty(cookie) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(header)))
            {
                await Problems.WriteAsync(context, StatusCodes.Status403Forbidden, "csrf", "Missing or invalid XSRF token");
                return;
            }

            var hasBody = context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding");
            if (hasBody && !IsJson(context.Request.ContentType) && !Access.Has(context, Access.Marker.HubFrames))
            {
                await Problems.WriteAsync(context, StatusCodes.Status415UnsupportedMediaType, "unsupported_media_type", "Writes must be application/json");
                return;
            }
        }

        await next(context);
    });

    private static bool IsJson(string? contentType) => contentType is not null
        && (contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
            || contentType.Split(';')[0].Trim().EndsWith("+json", StringComparison.OrdinalIgnoreCase));
}
