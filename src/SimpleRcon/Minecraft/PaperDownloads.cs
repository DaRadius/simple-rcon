using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

public sealed record PaperVersions(string? Recommended, string[] Versions);

public sealed record PaperBuild(string Version, int Number, string Url, string Sha256, long Size)
{
    public string FileName => $"paper-{Version}-{Number}.jar";
}

/// <summary>Finds and downloads Paper from PaperMC's own download service. Only stable builds are used.</summary>
public sealed partial class PaperDownloads : IDisposable
{
    /// <summary>Points the panel at a stand-in download service. Only for tests.</summary>
    public const string TestAddress = "SIMPLE_RCON_PAPER_API";

    // Older versions need an older Java, and the first ones after this fixed a serious security hole (Log4Shell).
    static readonly Version Oldest = new(1, 18, 2);
    static readonly TimeSpan Remember = TimeSpan.FromMinutes(10), Stalled = TimeSpan.FromSeconds(45);

    readonly string _address = Environment.GetEnvironmentVariable(TestAddress) ?? "https://fill.papermc.io/v3/projects/paper";
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    (DateTime Until, PaperVersions Value)? _known;

    // PaperMC asks every program to say what it is and where to find its makers.
    public PaperDownloads() =>
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"simple-rcon/{AppInfo.Version} (https://github.com/DaRadius/simple-rcon)");

    public void Dispose() => _http.Dispose();

    /// <summary>The versions to choose from, newest first, starting at the newest one with a stable build.</summary>
    public async Task<PaperVersions> VersionsAsync(CancellationToken ct = default)
    {
        if (_known is { } known && known.Until > DateTime.UtcNow) return known.Value;
        var versions = ParseVersions(await GetAsync("", ct) ?? throw Unreadable());
        // The very newest versions can have only test builds for a while.
        for (var i = 0; i < Math.Min(versions.Length, 6); i++)
        {
            if (await StableAsync(versions[i], ct) is null) continue;
            var value = new PaperVersions(versions[i], versions[i..]);
            _known = (DateTime.UtcNow + Remember, value);
            return value;
        }
        return new(null, versions);
    }

    public async Task<PaperBuild> FindAsync(string version, CancellationToken ct = default)
    {
        if (!Release().IsMatch(version)) throw new UserError("Choose a Minecraft version from the list.");
        return await StableAsync(version, ct) ?? throw new UserError($"Paper has no stable build for Minecraft {version}. Choose another version.");
    }

    async Task<PaperBuild?> StableAsync(string version, CancellationToken ct) =>
        await GetAsync($"/versions/{version}/builds", ct) is { } json ? ParseStable(version, json) : null;

    /// <summary>Null if PaperMC doesn't have it.</summary>
    async Task<string?> GetAsync(string path, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(_address + path, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw new UserError($"PaperMC's download service answered with an error ({(int)response.StatusCode}). Try again later.");
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UserError("PaperMC's download service could not be reached. Check the internet connection and try again.");
        }
    }

    public static string[] ParseVersions(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return [.. document.RootElement.GetProperty("versions").EnumerateObject()
                .SelectMany(group => group.Value.EnumerateArray()).Select(v => v.GetString()!)
                .Where(v => Release().IsMatch(v) && Version.Parse(v) >= Oldest) // Leaves out names like 1.21.11-rc3.
                .Distinct().OrderByDescending(Version.Parse)];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { throw Unreadable(); }
    }

    public static PaperBuild? ParseStable(string version, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            PaperBuild? best = null;
            foreach (var build in document.RootElement.EnumerateArray())
            {
                if (build.GetProperty("channel").GetString() is not ("STABLE" or "RECOMMENDED")) continue;
                var number = build.GetProperty("id").GetInt32();
                if (best is not null && best.Number >= number) continue;
                var file = build.GetProperty("downloads").GetProperty("server:default");
                best = new(version, number, file.GetProperty("url").GetString()!,
                    file.GetProperty("checksums").GetProperty("sha256").GetString()!, file.GetProperty("size").GetInt64());
            }
            return best;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { throw Unreadable(); }
    }

    static UserError Unreadable() => new("PaperMC's download service gave an answer the panel doesn't understand. Check for a newer version of Simple RCON.");

    /// <summary>Downloads a build and checks that it is exactly the file PaperMC published.</summary>
    public async Task DownloadAsync(PaperBuild build, string target, Action<long> count, CancellationToken ct)
    {
        if (!Uri.TryCreate(build.Url, UriKind.Absolute, out var url) || url.Scheme != "https" && !_address.StartsWith("http://localhost:"))
            throw Unreadable();
        try
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = File.Create(target))
            {
                var buffer = new byte[1 << 16];
                while (true)
                {
                    stall.CancelAfter(Stalled);
                    var read = await source.ReadAsync(buffer, stall.Token);
                    if (read == 0) break;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    count(read);
                }
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(build.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UserError("The Paper download was damaged on the way, so it was not used. Try again.");
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UserError("The Paper download was interrupted. Check the internet connection and try again.");
        }
    }

    [GeneratedRegex(@"^\d{1,4}(\.\d{1,4}){1,2}\z")]
    private static partial Regex Release();
}
