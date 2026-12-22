// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class ReleaseUpdaterTests
{
    private const string Feed = GitHubUpdateService.DefaultReleaseApiUrl;
    private const string BaseUrl = "https://github.com/vtstv/OnceScreen/releases/download/v1.1.1/";
    private const string Portable = "OnceScreen-v1.1.1-win-x64-portable.zip";
    private const string Slim = "OnceScreen-v1.1.1-win-x64-framework-dependent.zip";
    private static readonly byte[] Image = "MZtest-executable-payload"u8.ToArray();
    private const string Notes = "Stable";
    private static string Release(string portableUrl = BaseUrl + Portable, string checksum = "SHA256SUMS.txt") => $$"""
        {"tag_name":"v1.1.1","body":"{{Notes}}","assets":[
            {"name":"{{Slim}}","browser_download_url":"{{BaseUrl + Slim}}"},
            {"name":"{{Portable}}","browser_download_url":"{{portableUrl}}"},
            {"name":"{{checksum}}","browser_download_url":"{{BaseUrl + checksum}}"},
            {"name":"OnceScreen.exe","browser_download_url":"https://example.test/anything.exe"}]}
        """;

    [Theory]
    [InlineData("portable", Portable)]
    [InlineData("framework-dependent", Slim)]
    public async Task MatchingBuild_IsVerifiedAndStaged(string flavor, string filename)
    {
        var archive = Archive(("OnceScreen.exe", Image), ("README.md", "docs"u8.ToArray()));
        var checksum = $"{Convert.ToHexString(SHA256.HashData(archive))}  {filename}\n";
        using var client = Client((Feed, Release()), (BaseUrl + "SHA256SUMS.txt", checksum), (BaseUrl + filename, archive));
        using var service = new GitHubUpdateService(client, currentVersion: "1.1.0", flavor: flavor);
        var update = await service.CheckForUpdatesAsync();
        Assert.True(update.HasUpdate);
        Assert.Equal(Notes, update.ReleaseNotes);
        Assert.Equal(BaseUrl + filename, update.DownloadUrl);
        using var folder = new Scratch();
        var staged = await service.StageCheckedPayloadAsync(folder.Path);
        Assert.Equal(Image, await File.ReadAllBytesAsync(staged));
        Assert.Single(Directory.GetFiles(folder.Path));
    }

    [Theory]
    [InlineData("https://example.test/evil.zip", "SHA256SUMS.txt")]
    [InlineData(BaseUrl + Portable, "unknown.txt")]
    public async Task MissingOrUntrustedAsset_NoInstallUrl(string portableUrl, string checksum)
    {
        using var client = Client((Feed, Release(portableUrl, checksum)));
        using var service = new GitHubUpdateService(client, currentVersion: "1.1.0", flavor: "portable");
        var update = await service.CheckForUpdatesAsync();
        Assert.True(update.HasUpdate);
        Assert.Null(update.DownloadUrl);
        Assert.False(await service.DownloadAndApplyUpdateAsync(portableUrl));
    }

    [Fact]
    public async Task BadDigest_IsRejectedBeforeExtraction()
    {
        var archive = Archive(("OnceScreen.exe", Image));
        using var client = Client((Feed, Release()),
            (BaseUrl + "SHA256SUMS.txt", $"{new string('0', 64)}  {Portable}\n"),
            (BaseUrl + Portable, archive));
        using var service = new GitHubUpdateService(client, currentVersion: "1.1.0", flavor: "portable");
        await service.CheckForUpdatesAsync();
        using var folder = new Scratch();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageCheckedPayloadAsync(folder.Path));
        Assert.False(File.Exists(System.IO.Path.Combine(folder.Path, "OnceScreen.exe")));
    }

    [Theory]
    [InlineData("../bad.exe")]
    [InlineData("nested/other.bin")]
    [InlineData("OnceScreen.exe")]
    public async Task TraversalOrDuplicateExecutable_IsRejected(string entry)
    {
        using var stream = new MemoryStream(Archive(("OnceScreen.exe", Image), (entry, Image)));
        using var zip = new ZipArchive(stream);
        using var folder = new Scratch();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GitHubUpdateService.ExtractPayloadAsync(zip, folder.Path, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AtomicApply_PreservesNearbyDataAndRollsBackOnFailure(bool startupOk)
    {
        using var folder = new Scratch();
        var app = System.IO.Path.Combine(folder.Path, "OnceScreen.exe");
        var staged = System.IO.Path.Combine(folder.Path, "staged.exe");
        var config = System.IO.Path.Combine(folder.Path, "settings.json");
        await File.WriteAllTextAsync(app, "old");
        await File.WriteAllTextAsync(staged, "new");
        await File.WriteAllTextAsync(config, "keep");
        var restarted = false;
        var result = await UpdateInstaller.ReplaceAndVerifyAsync(staged, app, async () =>
        {
            Assert.Equal("new", await File.ReadAllTextAsync(app));
            return startupOk;
        }, () => restarted = true);
        Assert.Equal(startupOk, result);
        Assert.Equal(!startupOk, restarted);
        Assert.Equal(startupOk ? "new" : "old", await File.ReadAllTextAsync(app));
        Assert.Equal("keep", await File.ReadAllTextAsync(config));
        Assert.Equal(3, Directory.GetFiles(folder.Path).Length);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("1.2.0-beta")]
    [InlineData("1.0.0")]
    [InlineData("0.9.9")]
    public void InvalidOrNonNewerVersions_AreRejected(string version) =>
        Assert.False(GitHubUpdateService.IsNewerVersion(version, "1.0.0"));

    private static byte[] Archive(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in entries)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(bytes);
            }
        return stream.ToArray();
    }

    private static HttpClient Client(params (string Url, object Content)[] responses) =>
        new(new Stub(responses.ToDictionary(x => x.Url, x => x.Content)));

    private sealed class Stub(Dictionary<string, object> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (!responses.TryGetValue(req.RequestUri!.AbsoluteUri, out var content))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content is byte[] bytes ? new ByteArrayContent(bytes) : new StringContent((string)content)
            });
        }
    }

    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("OnceScreen.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

