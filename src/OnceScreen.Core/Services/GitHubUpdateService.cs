// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnceScreen.Core.Models;
using OnceScreen.Core.Serialization;

namespace OnceScreen.Core.Services;

public sealed class GitHubUpdateService : IUpdateService, IDisposable
{
    public const string DefaultReleaseApiUrl = "https://api.github.com/repos/vtstv/OnceScreen/releases/latest";
    internal const string ChecksumsName = "SHA256SUMS.txt";
    internal const string PayloadName = "OnceScreen.exe";
    private const long MaximumPackageBytes = 256 * 1024 * 1024;
    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;
    private readonly string _releaseApiUrl;
    private readonly bool _defaultFeed;
    private readonly string _currentVersion;
    private readonly string _flavor;
    private Package? _checkedPackage;
    private sealed record Package(string Name, Uri Download, Uri Checksums);

    public GitHubUpdateService() : this(null) { }

    public GitHubUpdateService(
        HttpClient? httpClient,
        string? releaseApiUrl = null,
        string? currentVersion = null,
        string? flavor = null)
    {
        _disposeClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
        _releaseApiUrl = string.IsNullOrWhiteSpace(releaseApiUrl) ? DefaultReleaseApiUrl : releaseApiUrl;
        _defaultFeed = string.Equals(_releaseApiUrl, DefaultReleaseApiUrl, StringComparison.Ordinal);
        var assembly = Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateService).Assembly;
        _currentVersion = currentVersion ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? "0.0.0";
        _flavor = flavor ?? assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "OnceScreenFlavor")?.Value ?? "development";
        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OnceScreen-Updater", "1"));
    }

    public async Task<UpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        _checkedPackage = null;
        using var request = new HttpRequestMessage(HttpMethod.Get, _releaseApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new(false, _currentVersion, _currentVersion, null, null, IsNotFoundOnGitHub: true);
        response.EnsureSuccessStatusCode();
        await using var releaseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var release = await JsonSerializer.DeserializeAsync(
            releaseStream, OnceScreenJsonContext.Default.GitHubReleaseDto, cancellationToken).ConfigureAwait(false);
        var tag = release?.TagName ?? "";
        var version = tag.TrimStart('v');
        var hasUpdate = IsNewerVersion(version, _currentVersion);
        if (hasUpdate && release is not null && _flavor is "portable" or "framework-dependent")
        {
            var name = $"OnceScreen-v{version}-win-x64-{_flavor}.zip";
            var zip = FindAsset(release, tag, name);
            var checksums = FindAsset(release, tag, ChecksumsName);
            if (zip is not null && checksums is not null)
                _checkedPackage = new(name, zip, checksums);
        }
        return new(hasUpdate, _currentVersion, version.Length > 0 ? version : _currentVersion, release?.Body,
            _checkedPackage?.Download.AbsoluteUri, release?.PublishedAt);
    }

    public async Task<bool> DownloadAndApplyUpdateAsync(
        string downloadUrl,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var package = _checkedPackage;
        var target = Environment.ProcessPath;
        if (package is null || !string.Equals(downloadUrl, package.Download.AbsoluteUri, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(target), PayloadName, StringComparison.OrdinalIgnoreCase))
            return false;

        var temp = Path.Combine(Path.GetTempPath(), "OnceScreen.Update." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var handedOff = false;
        try
        {
            var staged = await StagePayloadAsync(package, temp, progress, cancellationToken).ConfigureAwait(false);
            handedOff = await UpdateInstaller.StartWorkerAsync(staged, cancellationToken).ConfigureAwait(false);
            return handedOff;
        }
        finally
        {
            if (!handedOff)
            {
                try { Directory.Delete(temp, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal async Task<string> StageCheckedPayloadAsync(string directory, CancellationToken cancellationToken = default)
    {
        var package = _checkedPackage ?? throw new InvalidOperationException("No verified release package selected.");
        return await StagePayloadAsync(package, directory, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> StagePayloadAsync(
        Package package, string directory, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var manifest = new MemoryStream();
        await DownloadAsync(package.Checksums, manifest, 32 * 1024, null, cancellationToken).ConfigureAwait(false);
        var hash = ParseChecksum(Encoding.UTF8.GetString(manifest.ToArray()).TrimStart('\uFEFF'), package.Name);
        var archivePath = Path.Combine(directory, "payload.zip");
        await using (var file = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite,
                         FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await DownloadAsync(package.Download, file, MaximumPackageBytes, progress, cancellationToken).ConfigureAwait(false);
            file.Position = 0;
            var actual = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(actual, hash))
                throw new InvalidDataException("Release package SHA-256 does not match.");
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            await ExtractPayloadAsync(zip, directory, cancellationToken).ConfigureAwait(false);
        }
        File.Delete(archivePath);
        return Path.Combine(directory, PayloadName);
    }

    internal static async Task ExtractPayloadAsync(ZipArchive zip, string directory, CancellationToken cancellationToken)
    {
        var entries = zip.Entries.Where(e => string.Equals(e.FullName, PayloadName, StringComparison.Ordinal)).ToArray();
        if (entries.Length != 1 || zip.Entries.Any(e => e.FullName.Contains('/') || e.FullName.Contains('\\')) ||
            entries[0].Length is < 2 or > MaximumPackageBytes)
            throw new InvalidDataException("Unexpected release archive layout.");
        await using var input = entries[0].Open();
        await using var output = new FileStream(Path.Combine(directory, PayloadName), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = new byte[2];
        await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header[0] != (byte)'M' || header[1] != (byte)'Z')
            throw new InvalidDataException("Release payload is not a Windows executable.");
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        var rest = await CopyAsync(input, output, entries[0].Length - 2, -1, null, cancellationToken).ConfigureAwait(false);
        if (rest != entries[0].Length - 2)
            throw new InvalidDataException("Truncated release executable.");
    }

    internal static bool IsNewerVersion(string remoteVersion, string currentVersion) =>
        Version.TryParse(remoteVersion, out var remote) && remote.Revision == -1 && remote.Build >= 0 &&
        Version.TryParse(currentVersion, out var current) && remote > current;

    private Uri? FindAsset(GitHubReleaseDto release, string tag, string name)
    {
        var matches = release.Assets?.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ToArray();
        if (matches is not { Length: 1 } ||
            !Uri.TryCreate(matches[0].BrowserDownloadUrl, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps)
            return null;
        if (_defaultFeed && !string.Equals(url.AbsoluteUri,
            $"https://github.com/vtstv/OnceScreen/releases/download/{tag}/{name}", StringComparison.Ordinal))
            return null;
        return url;
    }

    internal static byte[] ParseChecksum(string manifest, string fileName)
    {
        byte[]? hash = null;
        foreach (var line in manifest.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Trim().Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || !string.Equals(fields[1].TrimStart('*'), fileName, StringComparison.Ordinal))
                continue;
            if (fields[0].Length != 64 || !fields[0].All(Uri.IsHexDigit) || hash is not null)
                throw new InvalidDataException("Invalid release checksum.");
            hash = Convert.FromHexString(fields[0]);
        }
        return hash ?? throw new InvalidDataException("Release checksum not found.");
    }

    private async Task DownloadAsync(Uri uri, Stream output, long limit, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var expected = response.Content.Headers.ContentLength ?? -1;
        if (expected > limit)
            throw new InvalidDataException("Release download exceeds its size limit.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var total = await CopyAsync(input, output, limit, expected, progress, cancellationToken).ConfigureAwait(false);
        if (expected >= 0 && total != expected)
            throw new InvalidDataException("Release download was interrupted.");
    }

    private static async Task<long> CopyAsync(Stream input, Stream output, long limit, long expected,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > limit)
                throw new InvalidDataException("Release file exceeds its size limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            if (expected > 0)
                progress?.Report(Math.Min((double)total / expected, 1));
        }
        return total;
    }

    public void Dispose()
    {
        if (_disposeClient)
            _httpClient.Dispose();
    }
}

