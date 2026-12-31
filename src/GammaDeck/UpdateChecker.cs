using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace GammaDeck;

/// <param name="Setup">Installer to download; null when the release has no verifiable one (then only the page is offered).</param>
internal sealed record UpdateInfo(string Tag, string Url, SetupAsset? Setup = null);

internal sealed record SetupAsset(string Name, Uri Url, string Sha256, long Size);

/// <summary>A downloaded and verified installer. The open handle keeps the file from being changed before it runs.</summary>
internal sealed record DownloadedSetup(string Tag, string Path, FileStream Lock);

/// <summary>
/// Finds new versions on GitHub Releases, downloads the installer and starts it silently.
/// Only this repository's release assets are accepted, and only with a matching SHA-256.
/// </summary>
internal static class UpdateChecker
{
    private const string LatestApiUrl = "https://api.github.com/repos/AlperenNyKs/GammaDeck/releases/latest";
    internal const string ReleasesPageUrl = "https://github.com/AlperenNyKs/GammaDeck/releases/latest";
    private const string DownloadPrefix = "/AlperenNyKs/GammaDeck/releases/download/";
    private static string DownloadDir => Path.Combine(Path.GetTempPath(), "GammaDeck-Update");

    public static Version CurrentVersion =>
        NormalizeVersion(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0));

    public static string CurrentVersionText
    {
        get
        {
            var v = CurrentVersion;
            return $"v{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>True when this exe was put here by the installer (its uninstaller sits next to it).</summary>
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GammaDeck");
        return client;
    }

    public static async Task<(bool Ok, UpdateInfo? Update)> CheckAsync()
    {
        try
        {
            using var client = CreateClient(TimeSpan.FromSeconds(10));
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            string json = await client.GetStringAsync(LatestApiUrl).ConfigureAwait(false);
            return (true, ParseLatestRelease(json, CurrentVersion));
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    internal static UpdateInfo? ParseLatestRelease(string json, Version currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagEl)) return null;

        string? tag = tagEl.GetString();
        if (!TryParseVersion(tag, out var latest)) return null;

        if (latest <= NormalizeVersion(currentVersion)) return null;

        string url = ReleasesPageUrl;
        if (root.TryGetProperty("html_url", out var urlEl))
        {
            string? candidate = urlEl.GetString();
            if (!string.IsNullOrWhiteSpace(candidate) &&
                candidate.StartsWith("https://github.com/AlperenNyKs/GammaDeck/", StringComparison.OrdinalIgnoreCase))
            {
                url = candidate;
            }
        }

        return new UpdateInfo(tag!.Trim(), url, FindSetup(root));
    }

    private static SetupAsset? FindSetup(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            string name = Text(a, "name");
            if (!name.StartsWith("GammaDeck-Setup-", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                name != Path.GetFileName(name)) continue;

            string digest = Text(a, "digest");
            if (!Uri.TryCreate(Text(a, "browser_download_url"), UriKind.Absolute, out var url) || !IsAllowedDownload(url)) return null;
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 7 + 64) return null;

            long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
            return new SetupAsset(name, url, digest[7..], size);
        }
        return null;
    }

    private static string Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static bool IsAllowedDownload(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps &&
        url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        url.AbsolutePath.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Downloads the installer and checks its SHA-256. Throws when the download or the check fails.</summary>
    public static async Task<DownloadedSetup> DownloadAsync(UpdateInfo update, IProgress<double>? progress)
    {
        var setup = update.Setup ?? throw new InvalidOperationException("Release has no installer.");
        CleanupDownloads();
        Directory.CreateDirectory(DownloadDir);
        string path = Path.Combine(DownloadDir, $"{Path.GetFileNameWithoutExtension(setup.Name)}-{Guid.NewGuid():N}.exe");

        try
        {
            using (var client = CreateClient(TimeSpan.FromMinutes(10)))
            using (var response = await client.GetAsync(setup.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? setup.Size;
                await using var src = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var dst = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long done = 0;
                int read, lastPercent = -1;
                while ((read = await src.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    done += read;
                    int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                    if (percent != lastPercent) progress?.Report(lastPercent = percent);
                }
            }
            return new DownloadedSetup(update.Tag, path, await OpenVerifiedAsync(path, setup.Sha256).ConfigureAwait(false));
        }
        catch (Exception)
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>Opens the file so nobody can write to it any more, then checks the hash through that handle.</summary>
    internal static async Task<FileStream> OpenVerifiedAsync(string path, string sha256)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false));
        if (string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase)) return file;
        file.Dispose();
        throw new InvalidDataException("SHA-256 mismatch");
    }

    /// <summary>
    /// Runs the installer. It asks this app to close (so the screen colors are restored first), replaces the
    /// files and starts the new version with <paramref name="launchArgs"/>. Returning at all means it failed.
    /// </summary>
    public static async Task InstallAsync(DownloadedSetup setup, string launchArgs)
    {
        using var process = Process.Start(new ProcessStartInfo(setup.Path)
        {
            UseShellExecute = false,
            ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/LAUNCHARGS={launchArgs}" },
        }) ?? throw new InvalidOperationException("Setup did not start.");
        await process.WaitForExitAsync().ConfigureAwait(false);
    }

    /// <summary>Removes installers left by earlier updates.</summary>
    public static void CleanupDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadDir)) return;
            foreach (string f in Directory.EnumerateFiles(DownloadDir, "GammaDeck-Setup-*.exe")) TryDelete(f);
        }
        catch (Exception) { /* best effort */ }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception) { /* still in use or already gone */ }
    }

    internal static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;

        string cleaned = tag.Trim().TrimStart('v', 'V');
        int suffixIdx = cleaned.IndexOfAny(new[] { '-', '+' });
        if (suffixIdx >= 0) cleaned = cleaned[..suffixIdx];

        if (!Version.TryParse(cleaned, out var parsed)) return false;
        version = NormalizeVersion(parsed);
        return true;
    }

    private static Version NormalizeVersion(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static void OpenReleasePage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception) { /* ignore if shell cannot open browser */ }
    }
}
