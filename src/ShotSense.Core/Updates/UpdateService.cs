using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShotSense.Core.Diagnostics;

namespace ShotSense.Core.Updates;

public sealed record UpdateReleaseInfo(
    string VersionTag,
    string NormalizedVersion,
    string ReleaseNotes,
    string ReleasePageUrl,
    string InstallerAssetName,
    string InstallerDownloadUrl,
    long InstallerSizeBytes,
    string? ExpectedSha256);

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    UpdateReleaseInfo? LatestRelease,
    string? ErrorMessage = null);

/// <summary>
/// Zero-dependency in-app updater backed by GitHub Releases REST API.
/// Downloads only the verified Inno Setup installer (ShotSense-Setup-*.exe), validates PE header + SHA-256
/// digest when provided, and executes a silent in-place upgrade with clean relaunch.
/// </summary>
public static partial class UpdateService
{
    private static readonly HttpClient SharedHttp = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        var ver = typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.1";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ShotSense", ver));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string repoSlug,
        string currentVersion,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repoSlug) || !repoSlug.Contains('/'))
            return new UpdateCheckResult(false, currentVersion, null, "Update repository is not configured (expected owner/repo).");

        try
        {
            string url = $"https://api.github.com/repos/{repoSlug.Trim('/')}/releases/latest";
            using var resp = await SharedHttp.GetAsync(url, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, currentVersion, null, "No published releases found yet.");

            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(ct);
            var release = ParseLatestReleaseJson(json, currentVersion, out bool newer);
            return new UpdateCheckResult(newer, currentVersion, release);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, currentVersion, null, ex.Message);
        }
    }

    public static UpdateReleaseInfo? ParseLatestReleaseJson(string json, string currentVersion, out bool isNewer)
    {
        isNewer = false;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("tag_name", out var tagEl))
            return null;

        string tag = tagEl.GetString() ?? "";
        string normalized = NormalizeVersion(tag);
        string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";
        string pageUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "") : "";

        string? assetName = null;
        string? assetUrl = null;
        long assetSize = 0;

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                if (name.StartsWith("ShotSense-Setup-", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                    assetSize = asset.TryGetProperty("size", out var sEl) ? sEl.GetInt64() : 0;
                    break;
                }
            }
        }

        string? sha256 = ExtractSha256FromText(body);
        if (assetName is null || assetUrl is null)
            return null;

        isNewer = IsNewerVersion(normalized, NormalizeVersion(currentVersion));
        return new UpdateReleaseInfo(tag, normalized, body, pageUrl, assetName, assetUrl, assetSize, sha256);
    }

    public static async Task<string> DownloadAndVerifyInstallerAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(release.InstallerDownloadUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !(uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Refusing to download update from an untrusted or non-HTTPS URL.");
        }

        string updatesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ShotSense",
            "Updates");
        Directory.CreateDirectory(updatesDir);

        string safeName = Path.GetFileName(release.InstallerAssetName);
        string destPath = Path.Combine(updatesDir, safeName);
        string tmpPath = destPath + ".download";

        try
        {
            using var resp = await SharedHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? release.InstallerSizeBytes;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)received / totalBytes, 0.0, 1.0));
                }
            }

            // Basic PE executable sanity check ('MZ' signature)
            byte[] magic = new byte[2];
            using (var check = File.OpenRead(tmpPath))
            {
                if (check.Read(magic, 0, 2) != 2 || magic[0] != (byte)'M' || magic[1] != (byte)'Z')
                    throw new InvalidDataException("Downloaded update file is not a valid Windows installer executable.");
            }

            // Verify SHA-256 digest when published in the release notes
            if (!string.IsNullOrWhiteSpace(release.ExpectedSha256))
            {
                string actual = ComputeSha256(tmpPath);
                if (!string.Equals(actual, release.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Update checksum mismatch! Expected {release.ExpectedSha256}, got {actual}.");
            }
            else
            {
                AppLogger.Warn("Updater", $"Release {release.VersionTag} does not publish a SHA-256 digest in release notes.");
            }

            File.Move(tmpPath, destPath, overwrite: true);
            progress?.Report(1.0);
            return destPath;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    public static void LaunchInstallerAndExit(string installerPath, Action shutdownApp)
    {
        if (!File.Exists(installerPath))
            throw new FileNotFoundException("Downloaded installer could not be found.", installerPath);

        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
            UseShellExecute = true
        });
        shutdownApp();
    }

    public static string ComputeSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string? ExtractSha256FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Sha256Regex().Match(text);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static string NormalizeVersion(string version)
    {
        string trimmed = version.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];
        return trimmed;
    }

    public static bool IsNewerVersion(string candidate, string current)
    {
        string cNorm = NormalizeVersion(candidate);
        string curNorm = NormalizeVersion(current);

        string[] cParts = cNorm.Split('-', 2);
        string[] curParts = curNorm.Split('-', 2);

        if (!Version.TryParse(PadVersion(cParts[0]), out var cv) ||
            !Version.TryParse(PadVersion(curParts[0]), out var curV))
        {
            return false;
        }

        int cmp = cv.CompareTo(curV);
        if (cmp != 0) return cmp > 0;

        // Same numeric version: stable release > prerelease
        bool cPre = cParts.Length > 1;
        bool curPre = curParts.Length > 1;
        if (cPre && !curPre) return false;
        if (!cPre && curPre) return true;
        if (cPre && curPre) return string.Compare(cParts[1], curParts[1], StringComparison.OrdinalIgnoreCase) > 0;
        return false;
    }

    private static string PadVersion(string v)
    {
        int dots = v.Count(ch => ch == '.');
        return dots switch
        {
            0 => v + ".0.0",
            1 => v + ".0",
            _ => v
        };
    }

    [GeneratedRegex(@"SHA-?256\s*[:=]\s*([0-9a-fA-F]{64})")]
    private static partial Regex Sha256Regex();
}
