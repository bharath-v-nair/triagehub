namespace TriageHub.Api;

/// <summary>
/// Nothing this server answers is kept by a browser or a proxy: hospital computers are shared (ASVS 14.3.2). Static files come
/// from nginx and keep their own rules. The tablet's offline copy is the app's own store, not the HTTP cache, so it is untouched.
/// </summary>
internal static class ResponseCaching
{
    public static IApplicationBuilder UseNoStore(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            // As the answer starts, so that an error answer, which clears the headers first, has it too.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(context);
        });
}
