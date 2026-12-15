using System.Reflection;
using System.Security.Cryptography;

namespace SimpleRcon.Web;

/// <summary>Serves the web pages that are built into the program.</summary>
public static class Pages
{
    static readonly Dictionary<string, string> Types = new()
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".svg"] = "image/svg+xml",
    };

    public static void Map(WebApplication app)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("web/")))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var type = Types[Path.GetExtension(name)];
            var tag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(bytes))[..16]}\"");
            var path = name["web/".Length..].Replace('\\', '/');
            app.MapGet(path == "index.html" ? "/" : "/" + path, (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-cache"; // Ask each time, so updates show at once.
                return Results.Bytes(bytes, type, entityTag: tag);
            });
        }
    }
}
