using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace RojoManager;

/// <summary>Downloads files from a project's newest GitHub release.</summary>
static class GitHub
{
    public sealed record Release(Version Version, JsonElement Assets);

    static readonly HttpClient Http = Create();

    static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RojoManager");
        return http;
    }

    /// <summary>What a failed download or a bad release throws.</summary>
    public static bool IsExpected(Exception e) => e is HttpRequestException or TaskCanceledException or IOException
        or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or System.ComponentModel.Win32Exception;

    public static string Explain(Exception e) => e is TaskCanceledException ? "GitHub took too long to answer. Try again later." : e.Message;

    public static async Task<Release> LatestAsync(string repo, CancellationToken stop = default)
    {
        using var json = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", stop));
        var tag = json.RootElement.GetProperty("tag_name").GetString() ?? "";
        return Version.TryParse(tag.TrimStart('v'), out var version)
            ? new Release(version, json.RootElement.GetProperty("assets").Clone())
            : throw new InvalidDataException($"The newest {repo} release has an unexpected version: {tag}");
    }

    /// <summary>
    /// The newest version, or null if nothing is released. This follows the link people use, as the API
    /// only answers 60 times an hour, which is little for checks at every start.
    /// </summary>
    public static async Task<Version?> LatestVersionAsync(string repo)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{repo}/releases/latest");
        using var reply = await Http.SendAsync(request);
        reply.EnsureSuccessStatusCode();
        var tag = reply.RequestMessage?.RequestUri?.Segments[^1].TrimStart('v'); // .../releases/tag/v1.2.3
        return Version.TryParse(tag, out var version) ? version : null;
    }

    /// <summary>Whether a is newer, treating 1.2 and 1.2.0.0 as the same version.</summary>
    public static bool IsNewer(Version a, Version b)
    {
        static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        return Full(a) > Full(b);
    }

    public static async Task<byte[]> DownloadAsync(Release release, Predicate<string> wanted, CancellationToken stop = default)
    {
        var asset = release.Assets.EnumerateArray().FirstOrDefault(a => wanted(a.GetProperty("name").GetString() ?? ""));
        if (asset.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Version {release.Version} was released without the file this PC needs.");
        var bytes = await Http.GetByteArrayAsync(asset.GetProperty("browser_download_url").GetString(), stop);
        if (asset.TryGetProperty("digest", out var digest) && digest.GetString() is { } expected && expected.StartsWith("sha256:")
            && !expected[7..].Equals(Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download is damaged. Nothing was changed.");
        return bytes;
    }
}
