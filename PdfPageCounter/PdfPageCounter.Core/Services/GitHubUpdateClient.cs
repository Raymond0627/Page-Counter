using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Reads the latest public GitHub release and downloads its installer asset.
/// Used by the desktop updater; no GitHub token is required for a public repo.
/// </summary>
public sealed class GitHubUpdateClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public GitHubUpdateClient(
        string owner = "Raymond0627",
        string repository = "Page-Counter",
        HttpClient? httpClient = null)
    {
        Owner = owner;
        Repository = repository;
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public string Owner { get; }

    public string Repository { get; }

    public string LatestReleasePageUrl => $"https://github.com/{Owner}/{Repository}/releases/latest";

    public async Task<AppUpdateInfo?> GetLatestAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("LumeedPcount-Updater");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            timeout.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var tagName = GetString(root, "tag_name");
        var versionText = tagName.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(versionText, out var version) || version <= currentVersion)
        {
            return null;
        }

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? selected = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            if (!name.StartsWith("Lumeed-Pcount-Setup-", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            selected ??= asset;
            if (name.Contains("x64", StringComparison.OrdinalIgnoreCase))
            {
                selected = asset;
                break;
            }
        }

        if (selected is null)
        {
            return null;
        }

        var selectedAsset = selected.Value;
        var downloadUrl = GetString(selectedAsset, "browser_download_url");
        var assetName = GetString(selectedAsset, "name");
        if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(assetName))
        {
            return null;
        }

        var releaseUrl = GetString(root, "html_url");
        return new AppUpdateInfo
        {
            Version = version,
            TagName = tagName,
            ReleaseName = GetString(root, "name"),
            ReleaseUrl = string.IsNullOrWhiteSpace(releaseUrl) ? LatestReleasePageUrl : releaseUrl,
            AssetName = assetName,
            DownloadUrl = downloadUrl,
            Size = GetLong(selectedAsset, "size"),
            Digest = GetString(selectedAsset, "digest"),
            Notes = GetString(root, "body"),
        };
    }

    public async Task DownloadAsync(
        AppUpdateInfo update,
        string destinationPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = destinationPath + ".download";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));

        using var response = await _http.GetAsync(
            update.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? update.Size;
        await using (var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
        await using (var target = new FileStream(
                         temporaryPath,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         81920,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                copied += read;
                if (totalBytes > 0)
                {
                    progress?.Report(Math.Min(100, copied * 100.0 / totalBytes));
                }
            }
        }

        var length = new FileInfo(temporaryPath).Length;
        if (update.Size > 0 && length != update.Size)
        {
            TryDelete(temporaryPath);
            throw new InvalidOperationException(
                $"The downloaded update is incomplete ({length:N0} of {update.Size:N0} bytes).");
        }

        if (update.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            var expected = update.Digest["sha256:".Length..].Trim();
            string actual;
            await using (var stream = File.OpenRead(temporaryPath))
            {
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
            }

            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(temporaryPath);
                throw new InvalidOperationException("The downloaded update failed its SHA-256 integrity check.");
            }
        }

        File.Move(temporaryPath, destinationPath, overwrite: true);
        progress?.Report(100);
    }

    private static string GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long GetLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String &&
               long.TryParse(value.GetString(), out var parsed)
            ? parsed
            : 0;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
