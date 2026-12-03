namespace LocalSearch.App.Security;

/// <summary>
/// Loopback-only hardening: rejects non-loopback peers and foreign Host headers (DNS rebinding),
/// requires a valid session for /api (except health), blocks cross-site writes via Origin +
/// custom-header checks, and sets strict security headers.
/// </summary>
public sealed class SecurityMiddleware
{
    public const string WriteHeader = "X-LocalSearch";
    private readonly RequestDelegate _next;
    private readonly SessionManager _sessions;
    private readonly bool _dev;
    private readonly Func<int> _port;

    public SecurityMiddleware(RequestDelegate next, SessionManager sessions, AppRuntime runtime)
    {
        _next = next;
        _sessions = sessions;
        _dev = runtime.IsDev;
        _port = () => runtime.Port;
    }

    public async Task InvokeAsync(HttpContext ctx)
    {
        var req = ctx.Request;
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote is not null && !System.Net.IPAddress.IsLoopback(remote))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var port = _port();
        var host = req.Host.Value ?? string.Empty;
        var allowedHosts = new[] { $"127.0.0.1:{port}", $"localhost:{port}" };
        if (!allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
            return;
        }

        var headers = ctx.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";

        var path = req.Path.Value ?? "/";
        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src 'self' blob:; " +
                "connect-src 'self'; frame-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'";
            headers["X-Frame-Options"] = "SAMEORIGIN";
            await _next(ctx).ConfigureAwait(false);
            return;
        }

        headers.CacheControl = "no-store";
        if (path == "/api/health")
        {
            await _next(ctx).ConfigureAwait(false);
            return;
        }

        // Cross-site requests are never allowed against the API.
        var site = req.Headers["Sec-Fetch-Site"].ToString();
        if (site is "cross-site" || (site is "same-site" && !_dev))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var origin = req.Headers.Origin.ToString();
        if (origin.Length > 0 && !IsAllowedOrigin(origin, port))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) && req.Headers[WriteHeader] != "1")
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!_sessions.IsValid(req.Cookies[SessionManager.CookieName]))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "not_signed_in" }).ConfigureAwait(false);
            return;
        }

        await _next(ctx).ConfigureAwait(false);
    }

    private bool IsAllowedOrigin(string origin, int port) =>
        origin.Equals($"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
        || origin.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase)
        || (_dev && (origin.Equals("http://127.0.0.1:5173", StringComparison.OrdinalIgnoreCase) || origin.Equals("http://localhost:5173", StringComparison.OrdinalIgnoreCase)));
}
