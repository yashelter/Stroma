using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Stroma.Core.Updates;

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

public sealed record AvailableUpdate(string Tag, Version Version, string HtmlUrl, string Notes, ReleaseAsset Asset);

public static class UpdateChecker
{
    private const string RESET_HEADER = "X-RateLimit-Reset";
    private const int DEFAULT_BACKOFF_MINUTES = 5;
    public const int ReleasesToInspect = 10;

    public static string ReleasesUrl(string repository) =>
        $"https://api.github.com/repos/{repository}/releases?per_page={ReleasesToInspect}";

    /// <summary>Parses tags like "v1.2.3", "1.2", "V1.2.3-beta" into a normalized 3-part version.</summary>
    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) { return false; }

        string text = raw.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) { text = text[..cut]; }

        if (!Version.TryParse(text, out Version? parsed)) { return false; }
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    /// <summary>
    /// Looks at the given releases JSON (GitHub "list releases" response, newest first) and returns
    /// the highest stable release strictly newer than the current version that has an .apk asset.
    /// </summary>
    public static AvailableUpdate? FindUpdate(string releasesJson, string currentVersion)
    {
        if (!TryParseVersion(currentVersion, out Version current)) { return null; }

        using JsonDocument doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) { return null; }

        AvailableUpdate? best = null;
        int inspected = 0;
        foreach (JsonElement release in doc.RootElement.EnumerateArray())
        {
            if (inspected++ >= ReleasesToInspect) { break; }
            if (GetBool(release, "draft") || GetBool(release, "prerelease")) { continue; }

            string? tag = GetString(release, "tag_name");
            if (!TryParseVersion(tag, out Version version) || version <= current) { continue; }
            if (best != null && version <= best.Version) { continue; }

            ReleaseAsset? asset = PickApk(release);
            if (asset == null) { continue; }

            best = new AvailableUpdate(
                tag!,
                version,
                GetString(release, "html_url") ?? $"https://github.com",
                GetString(release, "body") ?? "",
                asset);
        }
        return best;
    }

    public static async Task<AvailableUpdate?> CheckAsync(
        HttpClient http,
        string repository,
        string currentVersion,
        CancellationToken ct = default)
    {
        using HttpResponseMessage manifest = await http.GetAsync(
            $"https://github.com/{repository}/releases/latest/download/stroma-update.json", ct).ConfigureAwait(false);
        if (manifest.StatusCode != HttpStatusCode.NotFound)
        {
            return await ReadUpdateAsync(manifest, currentVersion, ct).ConfigureAwait(false);
        }

        using HttpRequestMessage request = new(HttpMethod.Get, ReleasesUrl(repository));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Stroma-Updater", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false);
        return await ReadUpdateAsync(response, currentVersion, ct).ConfigureAwait(false);
    }

    private static async Task<AvailableUpdate?> ReadUpdateAsync(HttpResponseMessage response, string currentVersion, CancellationToken ct)
    {
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            RetryConditionHeaderValue? retry = response.Headers.RetryAfter;
            DateTimeOffset until = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.Zero);
            if (response.Headers.TryGetValues(RESET_HEADER, out IEnumerable<string>? values) &&
                long.TryParse(values.FirstOrDefault(), out long reset) && reset > until.ToUnixTimeSeconds() &&
                reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                until = DateTimeOffset.FromUnixTimeSeconds(reset);
            }
            throw new UpdateLimitException(until > now ? until : now.AddMinutes(DEFAULT_BACKOFF_MINUTES));
        }
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return FindUpdate(json, currentVersion);
    }

    public static async Task DownloadAsync(
        HttpClient http,
        ReleaseAsset asset,
        string destinationPath,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }

        string tempPath = destinationPath + ".download";
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, asset.DownloadUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Stroma-Updater", "1.0"));
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long total = response.Content.Headers.ContentLength ?? asset.Size;
            await using (Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (FileStream target = File.Create(tempPath))
            {
                byte[] buffer = new byte[128 * 1024];
                long readTotal = 0;
                int lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;
                    if (total > 0 && progress != null)
                    {
                        int percent = (int)Math.Clamp(readTotal * 100.0 / total, 0, 100);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress.Report(percent);
                        }
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    private static ReleaseAsset? PickApk(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) { return null; }
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            string? name = GetString(asset, "name");
            string? url = GetString(asset, "browser_download_url");
            if (name != null && url != null && name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                long size = asset.TryGetProperty("size", out JsonElement s) && s.TryGetInt64(out long v) ? v : 0;
                return new ReleaseAsset(name, url, size);
            }
        }
        return null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
}
