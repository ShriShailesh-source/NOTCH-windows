using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Island.Core.Services;

public sealed record UpdateInfo(Version Version, Uri Download, long Size, string Sha256);

/// <summary>Finds a newer ISLAND on its GitHub releases page and fetches it. Nothing is downloaded until
/// <see cref="DownloadAsync"/> is called, and nothing here starts the installer.</summary>
public sealed class UpdateService : IDisposable
{
    public const string ReleasesPage = "https://github.com/ShriShailesh-source/NOTCH-windows/releases/latest";
    private const string LatestUrl = "https://api.github.com/repos/ShriShailesh-source/NOTCH-windows/releases/latest";
    private const string DownloadStart = "https://github.com/ShriShailesh-source/NOTCH-windows/releases/download/";
    private const string AssetName = "ISLAND-beta.zip";
    private const long MaxSize = 600L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _folder;

    public UpdateService(string? folder = null, HttpMessageHandler? handler = null)
    {
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "updates");
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(20); // for the download; checks have their own, shorter limit
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ISLAND");
    }

    /// <summary>The newest release if it is newer than <paramref name="current"/>, otherwise null. Throws when GitHub can't be reached.</summary>
    public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        string json = await _http.GetStringAsync(LatestUrl, limit.Token).ConfigureAwait(false);
        var latest = Parse(json);
        return latest is not null && latest.Version > ThreeParts(current) ? latest : null;
    }

    /// <summary>Reads a release. Null unless it has ISLAND's own zip with a size and fingerprint to check it against.</summary>
    private static UpdateInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        var tag = Regex.Match(release.GetProperty("tag_name").GetString() ?? "", @"^v?(\d+\.\d+(?:\.\d+)?)(?:-[a-z0-9.]+)?$", RegexOptions.IgnoreCase);
        if (!tag.Success || !Version.TryParse(tag.Groups[1].Value, out var version))
            return null;

        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName)
                continue;
            string url = asset.GetProperty("browser_download_url").GetString() ?? "";
            string digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            long size = asset.GetProperty("size").GetInt64();
            if (!url.StartsWith(DownloadStart, StringComparison.Ordinal) || size is <= 0 or > MaxSize ||
                !Regex.IsMatch(digest, "^sha256:[0-9a-f]{64}$", RegexOptions.IgnoreCase))
                return null;
            return new UpdateInfo(ThreeParts(version), new Uri(url), size, digest["sha256:".Length..]);
        }
        return null;
    }

    /// <summary>Downloads and unpacks a release. Returns the folder with its installer, only if every byte matches.</summary>
    public async Task<string> DownloadAsync(UpdateInfo update, IProgress<int>? percent = null, CancellationToken ct = default)
    {
        CleanUp();
        Directory.CreateDirectory(_folder);
        string zip = Path.Combine(_folder, "ISLAND.zip");
        using (var response = await _http.GetAsync(update.Download, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var to = File.Create(zip);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read, shown = -1;
            while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > update.Size)
                    throw new InvalidDataException("The download is larger than the release says.");
                hash.AppendData(buffer, 0, read);
                await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                int now = (int)(total * 100 / update.Size);
                if (now != shown)
                    percent?.Report(shown = now);
            }
            if (total != update.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download does not match the release.");
        }

        string unpacked = Path.Combine(_folder, update.Version.ToString());
        ZipFile.ExtractToDirectory(zip, unpacked);
        File.Delete(zip);
        if (!File.Exists(Path.Combine(unpacked, "Install-ISLAND.ps1")) || !File.Exists(Path.Combine(unpacked, "app", "ISLAND.exe")))
            throw new InvalidDataException("The release has no installer.");
        return unpacked;
    }

    /// <summary>Removes what an earlier update left behind.</summary>
    public void CleanUp()
    {
        try
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Old update files stay for now: {ex.Message}");
        }
    }

    public static Version ThreeParts(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public void Dispose() => _http.Dispose();
}
