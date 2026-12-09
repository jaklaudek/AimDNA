namespace AimDNA.Starter.Web;

/// <summary>
/// Rejects requests that a browser sends on behalf of another website (CSRF against the localhost dashboard).
/// The Blazor circuit posts from the server process, so it sends neither <c>Origin</c> nor <c>Sec-Fetch-Site</c> and passes;
/// any cross-site form or fetch from a page open in the user's browser carries at least one of them.
/// </summary>
internal static class CrossSiteGuard
{
    public static bool IsCrossSite(HttpRequest request)
    {
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length > 0 &&
            !fetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
            !fetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0)
        {
            return false;
        }

        // "Origin: null" (sandboxed iframes, redirects) and anything unparsable count as foreign.
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed))
        {
            return true;
        }

        return !HostString.FromUriComponent(parsed.Authority).Equals(request.Host);
    }

    /// <summary>Endpoint filter: answers 403 for cross-site requests before the handler (and its body parsing) runs.</summary>
    public static TBuilder RejectCrossSite<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            IsCrossSite(context.HttpContext.Request)
                ? Results.StatusCode(StatusCodes.Status403Forbidden)
                : await next(context));
}
