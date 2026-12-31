using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GammaDeck;

/// <summary>
/// Picture for a profile: the user's own file, the game's Steam artwork, or the Windows wallpaper for
/// profiles without a game. Steam's wide "library hero" is used because it comes in 3840x1240; the tall
/// capsule stops at 600x900 and looks soft on a 4K screen. Artwork is fetched to this PC on demand and is
/// never part of the app.
/// </summary>
internal static class CoverArt
{
    /// <summary><see cref="Profile.Cover"/> value for the built-in picture. Empty = automatic, otherwise a file path.</summary>
    public const string BuiltIn = "none";

    private const long MaxBytes = 20_000_000;
    private const string AssetHost = "shared.akamai.steamstatic.com";
    private static string CoverDir => Path.Combine(AppConfig.Dir, "covers");
    private static string IndexPath => Path.Combine(CoverDir, "index.json");

    private static readonly ConcurrentDictionary<string, Task<string?>> Found = new();
    private static readonly object IndexLock = new();
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GammaDeck");
        return client;
    }

    /// <summary>File to show for the profile, or null for the built-in picture.</summary>
    public static Task<string?> FindAsync(Profile profile, bool online)
    {
        if (profile.Cover == BuiltIn) return Task.FromResult<string?>(null);
        if (profile.Cover.Length > 0 && File.Exists(profile.Cover)) return Task.FromResult<string?>(profile.Cover);

        string exe = profile.ProcessName.Split(',', ';')[0].Trim();
        string name = profile.Name;
        string key = $"{online}|{exe}|{name}".ToLowerInvariant();
        var task = Found.GetOrAdd(key, _ => Task.Run(() => FindGameAsync(exe, name, online)));
        // A failed lookup (offline) is tried again the next time.
        if (task.IsCompleted && (task.IsFaulted || task.Result == null)) Found.TryRemove(key, out _);
        return task;
    }

    private static async Task<string?> FindGameAsync(string exe, string name, bool online)
    {
        try
        {
            var queries = Queries(name).Concat(Queries(SplitWords(exe))).Distinct().ToList();
            if (exe.Length == 0 && queries.Count == 0) return Wallpaper();

            string key = (exe.Length > 0 ? exe : name).ToLowerInvariant();
            int appId = ReadIndex().GetValueOrDefault(key);
            if (appId == 0 && exe.Length > 0) appId = InstalledAppId(exe);
            if (appId == 0 && online)
                foreach (string q in queries)
                    if ((appId = await SearchAsync(q).ConfigureAwait(false)) != 0) break;
            if (appId == 0) return exe.Length == 0 ? Wallpaper() : null;
            WriteIndex(key, appId);

            string file = Path.Combine(CoverDir, appId + ".jpg");
            if (File.Exists(file)) return file;
            if (online && await DownloadAsync(appId, file).ConfigureAwait(false)) return file;
            return SteamCacheHero(appId);
        }
        catch (Exception) { return null; }
    }

    // ---- Which game ----

    // Words people put in profile names that say nothing about the game.
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop", "masaüstü", "profile", "profil", "default", "varsayılan", "normal", "test", "game", "oyun", "client", "launcher",
        "indoor", "outdoor", "inside", "outside", "night", "day", "dark", "bright", "gece", "gündüz", "karanlık", "aydınlık", "iç", "dış",
        "vivid", "warm", "cinema", "movie", "film", "video", "work", "photo", "shipping", "win64", "win32", "x64", "dx11", "dx12",
    };

    /// <summary>Searches to try for a name, from specific to general: "Tarkov Indoor" gives "Tarkov".</summary>
    internal static List<string> Queries(string name)
    {
        var words = Regex.Split(name, @"[^\p{L}\p{N}']+").Where(w => w.Length > 0 && !Generic.Contains(w)).ToList();
        var result = new List<string>();
        for (int n = words.Count; n > 0; n--)
        {
            string q = string.Join(' ', words.Take(n));
            if (q.Count(char.IsLetter) >= 3) result.Add(q);
        }
        return result;
    }

    /// <summary>"EscapeFromTarkov.exe" gives "Escape From Tarkov".</summary>
    internal static string SplitWords(string exe) =>
        Regex.Replace(Path.GetFileNameWithoutExtension(exe).Replace('_', ' ').Replace('-', ' '), @"(?<=\p{Ll})(?=\p{Lu})", " ");

    /// <summary>First search result whose name contains every word that was searched for; 0 when none does.</summary>
    internal static int PickResult(string json, string query)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items)) return 0;
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in items.EnumerateArray())
        {
            string name = item.GetProperty("name").GetString() ?? "";
            if (words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) return item.GetProperty("id").GetInt32();
        }
        return 0;
    }

    private static async Task<int> SearchAsync(string query) =>
        PickResult(await Http.GetStringAsync(
            $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query)}&cc=us&l=english").ConfigureAwait(false), query);

    private static string? SteamPath => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;

    /// <summary>Looks for the exe in the installed Steam games.</summary>
    private static int InstalledAppId(string exe)
    {
        string? steam = SteamPath;
        if (steam == null || exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return 0;
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        string list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(list)) return 0;

        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        foreach (Match lib in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\""))
        {
            string apps = Path.Combine(lib.Groups[1].Value.Replace(@"\\", @"\"), "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (string manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(manifest);
                string dir = Path.Combine(apps, "common", Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value);
                if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, exe, options).Any() &&
                    int.TryParse(Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value, out int id)) return id;
            }
        }
        return 0;
    }

    // ---- The picture ----

    /// <summary>Address of the largest wide artwork in a GetItems answer, or null.</summary>
    internal static Uri? HeroUrl(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("store_items", out var items)) return null;
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("assets", out var assets) || !assets.TryGetProperty("asset_url_format", out var format)) continue;
            foreach (string size in new[] { "library_hero_2x", "library_hero" })
            {
                if (!assets.TryGetProperty(size, out var file)) continue;
                string path = (format.GetString() ?? "").Replace("${FILENAME}", file.GetString());
                if (Uri.TryCreate($"https://{AssetHost}/store_item_assets/{path}", UriKind.Absolute, out var url) && url.Host == AssetHost) return url;
            }
        }
        return null;
    }

    private static async Task<bool> DownloadAsync(int appId, string file)
    {
        string request = "{\"ids\":[{\"appid\":" + appId + """}],"context":{"language":"english","country_code":"US"},"data_request":{"include_assets":true}}""";
        try
        {
            var url = HeroUrl(await Http.GetStringAsync(
                "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(request)).ConfigureAwait(false));
            if (url == null) return false;
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is not (> 0 and < MaxBytes)) return false;

            Directory.CreateDirectory(CoverDir);
            string tmp = $"{file}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var dst = File.Create(tmp)) await response.Content.CopyToAsync(dst).ConfigureAwait(false);
                if (Size(tmp) == null) return false; // not a picture
                File.Move(tmp, file, overwrite: true);
                return true;
            }
            finally { File.Delete(tmp); }
        }
        catch (Exception) { return false; } // offline: Steam's own copy is used until next time
    }

    private static string? SteamCacheHero(int appId)
    {
        string dir = Path.Combine(SteamPath ?? "", "appcache", "librarycache", appId.ToString());
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "library_hero.jpg", SearchOption.AllDirectories).FirstOrDefault() : null;
    }

    private static string? Wallpaper()
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(file) ? file : null;
    }

    private static Dictionary<string, int> ReadIndex()
    {
        lock (IndexLock)
        {
            try { return File.Exists(IndexPath) ? JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(IndexPath)) ?? new() : new(); }
            catch (Exception) { return new(); }
        }
    }

    private static void WriteIndex(string key, int appId)
    {
        lock (IndexLock)
        {
            var index = ReadIndex();
            if (index.GetValueOrDefault(key) == appId) return;
            index[key] = appId;
            try
            {
                Directory.CreateDirectory(CoverDir);
                File.WriteAllText(IndexPath, JsonSerializer.Serialize(index));
            }
            catch (Exception) { /* found again next time */ }
        }
    }

    // ---- Decoding ----

    private static BitmapSource Decode(string path, int width)
    {
        using var stream = File.OpenRead(path);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.DecodePixelWidth = width;
        bmp.StreamSource = stream;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static (int Width, int Height)? Size(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception) { return null; }
    }

    /// <summary>The whole picture, decoded no larger than it can be shown, and where its subject is.</summary>
    public static Task<(BitmapSource? Image, double Focus)> LoadWideAsync(string path, int maxPixelWidth, double focus) => Task.Run(() =>
    {
        try
        {
            if (Size(path) is not { } s) return (null, 0.5);
            var image = Decode(path, Math.Min(s.Width, maxPixelWidth));
            return ((BitmapSource?)image, focus < 0 ? FindFocus(image) : focus);
        }
        catch (Exception) { return (null, 0.5); }
    });

    /// <summary>
    /// Full-height slice around the focus for a narrow strip. Only the slice stays in memory (about 1.5 MB),
    /// at the source's full resolution. A negative focus picks the part with the most detail.
    /// </summary>
    public static Task<BitmapSource?> LoadSliceAsync(string path, double focus) => Task.Run(() =>
    {
        try
        {
            if (Size(path) is not { } s) return null;
            var full = Decode(path, Math.Min(s.Width, 3840));
            if (focus < 0) focus = FindFocus(full);
            int w = Math.Min(full.PixelWidth, (int)(full.PixelHeight * 0.26));
            int x = Math.Clamp((int)(full.PixelWidth * focus) - w / 2, 0, full.PixelWidth - w);
            var slice = new WriteableBitmap(new FormatConvertedBitmap(new CroppedBitmap(full, new Int32Rect(x, 0, w, full.PixelHeight)), PixelFormats.Bgr32, null, 0));
            slice.Freeze();
            return (BitmapSource?)slice;
        }
        catch (Exception) { return null; }
    });

    /// <summary>Horizontal center (0..1) of the most detailed part, which is nearly always the character.</summary>
    internal static double FindFocus(BitmapSource image)
    {
        const int w = 192;
        double scale = w / (double)image.PixelWidth;
        var small = new FormatConvertedBitmap(new TransformedBitmap(image, new ScaleTransform(scale, scale)), PixelFormats.Gray8, null, 0);
        int sw = small.PixelWidth, sh = small.PixelHeight;
        var px = new byte[sw * sh];
        small.CopyPixels(px, sw, 0);

        var detail = new double[sw];
        for (int y = Math.Max(1, sh / 16); y < sh * 11 / 20; y++) // heads are in the upper half
            for (int x = 1; x < sw; x++)
                detail[x] += Math.Abs(px[y * sw + x] - px[y * sw + x - 1]) + Math.Abs(px[y * sw + x] - px[(y - 1) * sw + x]);

        int half = Math.Max(2, (int)(sh * 0.13));
        double best = -1;
        int at = sw / 2;
        for (int c = half; c < sw - half; c++)
        {
            double sum = 0;
            for (int x = c - half; x <= c + half; x++) sum += detail[x] * (1 - Math.Abs(x - c) / (half + 1.0));
            sum *= 1 - 0.5 * Math.Abs(c / (double)sw - 0.5); // artwork is composed around the middle
            if (sum > best) { best = sum; at = c; }
        }
        return at / (double)sw;
    }
}
