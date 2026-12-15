using System.Net;

namespace SimpleRcon.Web;

/// <summary>
/// The panel has no accounts yet, so it only answers this PC. Listening on localhost is not enough:
/// a website open in the same browser could still send requests here. This turns those away.
/// </summary>
public static class LocalOnly
{
    public const string Header = "X-Simple-RCON";

    public static bool IsAllowed(HttpRequest request, out string reason)
    {
        // A website can point its own name at 127.0.0.1, but the Host header still shows that name.
        if (!IsLocalName(request.Host.Host))
        {
            reason = "Open the panel at http://localhost on the PC it runs on.";
            return false;
        }
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && !origin.Equals($"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Requests from other websites are not allowed.";
            return false;
        }
        // Other websites can't add a custom header without permission, which is never given.
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !request.Headers.ContainsKey(Header))
        {
            reason = "Requests must come from the panel.";
            return false;
        }
        reason = "";
        return true;
    }

    static bool IsLocalName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);

    public static void Use(WebApplication app) => app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        if (IsAllowed(context.Request, out var reason)) { await next(context); return; }
        context.Response.StatusCode = 403;
        await context.Response.WriteAsJsonAsync(new { error = reason });
    });
}
