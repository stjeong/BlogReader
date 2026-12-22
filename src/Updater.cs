using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace BlogReader;

public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, string? ZipUrl, long ZipSize, string? ZipSha256);

/// <summary>Self-update from the GitHub releases of this project (the win-x64 zip built by
/// .github/workflows/release.yml).</summary>
public static class Updater
{
    private const string Repository = "stjeong/BlogReader";
    private const string ZipSuffix = "-win-x64.zip";
    private const string NewDirName = ".update-new";
    private const string OldDirName = ".update-old";

    private static readonly string AppDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BlogReader-Updater");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        return client;
    }

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    private static Version ReadCurrentVersion()
    {
        var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    /// <summary>The latest published release, or null when the project has none yet.</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub 응답: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed))
            throw new FormatException($"릴리스 태그 '{tag}'에서 버전을 읽을 수 없습니다.");
        var version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));

        string? zipUrl = null, sha256 = null;
        long zipSize = 0;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!name.EndsWith(ZipSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                // Only ever download from github.com over https.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com") continue;
                zipUrl = url;
                zipSize = asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0;
                if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String &&
                    digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha256 = d["sha256:".Length..];
                break;
            }
        }
        string page = root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "";
        return new ReleaseInfo(version, tag, page, zipUrl, zipSize, sha256);
    }

    /// <summary>False when the program files cannot be replaced in place.</summary>
    public static bool CanSelfUpdate(out string reason)
    {
        if (AppDir.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            reason = "MSIX 패키지로 설치된 프로그램은 스스로 업데이트할 수 없습니다.";
            return false;
        }
        try
        {
            string probe = Path.Combine(AppDir, ".update-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            reason = $"프로그램 폴더에 쓸 수 없습니다.\n{AppDir}";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>Downloads the release zip and swaps the program files. The caller restarts the
    /// program afterwards (<see cref="Restart"/>). On failure the old files are put back.</summary>
    public static async Task DownloadAndApplyAsync(ReleaseInfo release, IProgress<string> progress, CancellationToken ct)
    {
        if (release.ZipUrl == null) throw new InvalidOperationException("이 릴리스에는 zip 파일이 없습니다.");

        string zipPath = Path.Combine(Path.GetTempPath(), $"BlogReader-update-{Guid.NewGuid():N}.zip");
        try
        {
            // ---- download ----
            using (var response = await Http.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? release.ZipSize;
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var target = File.Create(zipPath);
                var buffer = new byte[81920];
                long done = 0;
                int read, lastPercent = -1;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    int percent = total > 0 ? (int)(done * 100 / total) : -1;
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress.Report(percent >= 0 ? $"새 버전 다운로드 중... {percent}%" : $"새 버전 다운로드 중... {done / 1048576} MB");
                    }
                }
            }

            if (release.ZipSha256 != null)
            {
                await using var file = File.OpenRead(zipPath);
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
                if (!actual.Equals(release.ZipSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("다운로드한 파일의 SHA-256이 릴리스 정보와 다릅니다.");
            }

            progress.Report("새 버전 설치 중...");
            ApplyZip(zipPath);
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* temp file */ }
        }
    }

    /// <summary>Replaces the program files with the contents of a release zip.</summary>
    internal static void ApplyZip(string zipPath)
    {
        string newDir = Path.Combine(AppDir, NewDirName);
        string oldDir = Path.Combine(AppDir, OldDirName);
        {
            // ---- extract next to the program (same volume, so the swap is only renames) ----
            DeleteDirectory(newDir);
            DeleteDirectory(oldDir);
            ZipFile.ExtractToDirectory(zipPath, newDir); // rejects entries that escape newDir
            string exeName = Path.GetFileName(Environment.ProcessPath) ?? "BlogReader.exe";
            if (!File.Exists(Path.Combine(newDir, exeName)))
                throw new InvalidDataException($"릴리스 zip에 {exeName}이 없습니다.");

            // ---- swap: a running exe/dll cannot be overwritten, but it can be renamed away ----
            var moved = new List<(string From, string To)>();
            try
            {
                foreach (string file in Directory.GetFiles(newDir, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(newDir, file);
                    string live = Path.Combine(AppDir, relative);
                    if (File.Exists(live))
                    {
                        string backup = Path.Combine(oldDir, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        File.Move(live, backup);
                        moved.Add((live, backup));
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(live)!);
                    File.Move(file, live);
                    moved.Add((file, live));
                }
            }
            catch
            {
                for (int i = moved.Count - 1; i >= 0; i--)
                {
                    try { File.Move(moved[i].To, moved[i].From, overwrite: true); } catch { /* best effort */ }
                }
                throw;
            }
            DeleteDirectory(newDir);
            // oldDir still holds the running files; CleanupLeftovers removes it on a later start.
        }
    }

    /// <summary>Starts the (new) program; run through <see cref="ShutdownGuard"/> once this instance is done.</summary>
    public static void Restart()
    {
        string exe = Path.Combine(AppDir, Path.GetFileName(Environment.ProcessPath) ?? "BlogReader.exe");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = AppDir });
    }

    /// <summary>Called at startup: removes what a previous update left behind. Files of the old
    /// version may still be locked for a moment; then they are removed on the next start.</summary>
    public static void CleanupLeftovers()
    {
        DeleteDirectory(Path.Combine(AppDir, OldDirName));
        DeleteDirectory(Path.Combine(AppDir, NewDirName));
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
