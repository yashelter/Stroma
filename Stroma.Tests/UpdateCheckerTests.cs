using Stroma.Core.Updates;

namespace Stroma.Tests;

public sealed class UpdateCheckerTests
{
    private static string Release(string tag, bool draft = false, bool prerelease = false, bool withApk = true) => $$"""
    {
      "tag_name": "{{tag}}", "html_url": "https://github.com/x/y/releases/tag/{{tag}}", "body": "notes {{tag}}",
      "draft": {{draft.ToString().ToLowerInvariant()}}, "prerelease": {{prerelease.ToString().ToLowerInvariant()}},
      "assets": [ {{(withApk ? $$"""{ "name": "Stroma-{{tag}}-android.apk", "browser_download_url": "https://example.com/{{tag}}.apk", "size": 123 }""" : """{ "name": "notes.txt", "browser_download_url": "https://example.com/n.txt", "size": 1 }""")}} ]
    }
    """;

    private static string Json(params string[] releases) => "[" + string.Join(",", releases) + "]";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UsesApiOnlyForReleasesWithoutManifest(bool available)
    {
        using ReleaseHandler handler = new(available ? 200 : 404, 200);
        using HttpClient client = new(handler);
        AvailableUpdate? update = await UpdateChecker.CheckAsync(client, "x/y", "1.0");
        Assert.Equal("v1.8.0", update?.Tag);
        Assert.Equal("https://github.com/x/y/releases/latest/download/stroma-update.json", handler.Urls[0]);
        Assert.Equal(available ? 1 : 2, handler.Urls.Count);
        if (!available)
        {
            Assert.Equal(UpdateChecker.ReleasesUrl("x/y"), handler.Urls[1]);
        }
    }

    [Theory]
    [InlineData(404, 403)]
    [InlineData(429, 200)]
    public async Task ThrottlingReportsRetryTimeWithoutAnotherRequest(int manifestStatus, int apiStatus)
    {
        using ReleaseHandler handler = new(manifestStatus, apiStatus);
        using HttpClient client = new(handler);
        UpdateLimitException error = await Assert.ThrowsAsync<UpdateLimitException>(() =>
            UpdateChecker.CheckAsync(client, "x/y", "1.0"));
        Assert.Equal(handler.Reset, error.RetryAt.ToUnixTimeSeconds());
        Assert.Equal(manifestStatus == 404 ? 2 : 1, handler.Urls.Count);
    }

    private sealed class ReleaseHandler(int manifestStatus, int apiStatus) : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();
        public long Reset { get; } = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            int status = Urls.Count == 1 ? manifestStatus : apiStatus;
            HttpResponseMessage response = new((System.Net.HttpStatusCode)status)
            {
                Content = new StringContent(Json(Release("v1.8.0")))
            };
            response.Headers.Add("X-RateLimit-Reset", Reset.ToString());
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("V2.0", 2, 0, 0)]
    [InlineData("1.4.0-beta.1", 1, 4, 0)]
    public void ParsesTags(string tag, int major, int minor, int patch)
    {
        Assert.True(UpdateChecker.TryParseVersion(tag, out Version v));
        Assert.Equal(new Version(major, minor, patch), v);
    }

    [Fact]
    public void RejectsGarbageTags() => Assert.False(UpdateChecker.TryParseVersion("latest", out _));

    [Fact]
    public void TwoPartCurrentVersionEqualsThreePartTag()
    {
        Assert.Null(UpdateChecker.FindUpdate(Json(Release("v1.0.0")), "1.0"));
    }

    [Fact]
    public void PicksHighestNewerStableRelease()
    {
        AvailableUpdate? update = UpdateChecker.FindUpdate(Json(Release("v1.1.0"), Release("v1.3.0"), Release("v1.2.0")), "1.0.0");
        Assert.NotNull(update);
        Assert.Equal("v1.3.0", update!.Tag);
        Assert.EndsWith(".apk", update.Asset.Name);
    }

    [Fact]
    public void IgnoresDraftsPrereleasesAndReleasesWithoutApk()
    {
        string json = Json(Release("v3.0.0", draft: true), Release("v2.0.0", prerelease: true), Release("v1.5.0", withApk: false), Release("v1.1.0"));
        Assert.Equal("v1.1.0", UpdateChecker.FindUpdate(json, "1.0.0")!.Tag);
    }

    [Fact]
    public void ReturnsNullWhenUpToDate()
    {
        Assert.Null(UpdateChecker.FindUpdate(Json(Release("v1.0.0"), Release("v0.9.0")), "1.0.0"));
    }

    [Fact]
    public void OnlyInspectsLatestTenReleases()
    {
        List<string> releases = Enumerable.Range(0, 10).Select(_ => Release("v0.1.0")).ToList();
        releases.Add(Release("v9.0.0"));
        Assert.Null(UpdateChecker.FindUpdate(Json(releases.ToArray()), "1.0.0"));
    }

    [Fact]
    public async Task FailedDownloadRemovesPartialFileAsync()
    {
        using HttpClient client = new(new DownloadHandler());
        ReleaseAsset asset = new("test.apk", "https://example.com/test.apk", 1);
        string destination = Path.GetTempFileName();
        try
        {
            await Assert.ThrowsAsync<IOException>(() =>
                UpdateChecker.DownloadAsync(client, asset, destination, new FailingProgress()));
            Assert.False(File.Exists(destination + ".download"));
            Assert.Equal(0, new FileInfo(destination).Length);
        }
        finally
        {
            File.Delete(destination);
            File.Delete(destination + ".download");
        }
    }

    [Fact]
    public async Task CancelledDownloadRemovesPartialFileAsync()
    {
        using CancellationTokenSource cancellation = new();
        using HttpClient client = new(new DownloadHandler());
        ReleaseAsset asset = new("test.apk", "https://example.com/test.apk", 1);
        string destination = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                UpdateChecker.DownloadAsync(client, asset, destination, new CancelProgress(cancellation), cancellation.Token));
            Assert.False(File.Exists(destination + ".download"));
            Assert.False(File.Exists(destination));
        }
        finally
        {
            File.Delete(destination);
            File.Delete(destination + ".download");
        }
    }

    private sealed class CancelProgress(CancellationTokenSource cancellation) : IProgress<int>
    {
        public void Report(int value) => cancellation.Cancel();
    }

    private sealed class DownloadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent([1]) });
        }
    }

    private sealed class FailingProgress : IProgress<int>
    {
        public void Report(int value) => throw new IOException();
    }
}
