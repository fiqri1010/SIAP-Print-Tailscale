using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SiapPrintServer;

public sealed class ReleaseInfo
{
    public string TagName { get; set; } = "";
    public Version Version { get; set; } = new(0, 0, 0);
    public string Title { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string AssetName { get; set; } = "";
    public long AssetSize { get; set; }
    public bool IsInstallerAsset { get; set; }
}

public sealed class UpdateCheckResult
{
    public bool Success { get; set; }
    public bool HasUpdate { get; set; }
    public Version CurrentVersion { get; set; } = new(0, 0, 0);
    public ReleaseInfo? LatestRelease { get; set; }
    public string ErrorMessage { get; set; } = "";
}

public sealed class DownloadProgressInfo
{
    public long BytesDownloaded { get; set; }
    public long TotalBytes { get; set; }
    public int Percentage => TotalBytes > 0 ? (int)Math.Clamp(BytesDownloaded * 100L / TotalBytes, 0, 100) : 0;
}

/// <summary>
/// Pengelola pemeriksaan dan pemasangan pembaruan (patch) langsung dari GitHub Releases.
/// </summary>
public static class AppUpdater
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/fiqri1010/SIAP-Print-Tailscale/releases/latest";

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SIAP-Print-Tailscale", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static Version GetCurrentVersion()
    {
        var v = typeof(AppUpdater).Assembly.GetName().Version;
        if (v == null) return new Version(2, 3, 3);
        return new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var currentVer = GetCurrentVersion();

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));

            using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = currentVer,
                    ErrorMessage = $"Server GitHub merespons HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})."
                };
            }

            string json = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            string title = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tagName : tagName;
            string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
            string htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() ?? "" : "";

            Version latestVer = ParseVersion(tagName);

            string? portableUrl = null;
            string? portableName = null;
            long portableSize = 0;

            string? setupUrl = null;
            string? setupName = null;
            long setupSize = 0;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string aName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    string aUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
                    long aSize = asset.TryGetProperty("size", out var asz) ? asz.GetInt64() : 0;

                    if (string.IsNullOrWhiteSpace(aName) || string.IsNullOrWhiteSpace(aUrl)) continue;
                    if (!aName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                    if (aName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = aUrl;
                        setupName = aName;
                        setupSize = aSize;
                    }
                    else
                    {
                        // Prioritaskan executable portable single-file untuk patch langsung
                        portableUrl = aUrl;
                        portableName = aName;
                        portableSize = aSize;
                    }
                }
            }

            bool isInstaller = string.IsNullOrWhiteSpace(portableUrl) && !string.IsNullOrWhiteSpace(setupUrl);
            var release = new ReleaseInfo
            {
                TagName = tagName,
                Version = latestVer,
                Title = string.IsNullOrWhiteSpace(title) ? $"SIAP Print Tailscale {tagName}" : title,
                ReleaseNotes = body,
                HtmlUrl = htmlUrl,
                DownloadUrl = isInstaller ? (setupUrl ?? "") : (portableUrl ?? ""),
                AssetName = isInstaller ? (setupName ?? "") : (portableName ?? ""),
                AssetSize = isInstaller ? setupSize : portableSize,
                IsInstallerAsset = isInstaller
            };

            return new UpdateCheckResult
            {
                Success = true,
                HasUpdate = latestVer > currentVer && !string.IsNullOrWhiteSpace(release.DownloadUrl),
                CurrentVersion = currentVer,
                LatestRelease = release
            };
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentVer,
                ErrorMessage = "Waktu koneksi habis saat memeriksa pembaruan ke GitHub."
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentVer,
                ErrorMessage = $"Gagal memeriksa pembaruan: {ex.Message}"
            };
        }
    }

    public static async Task<string> DownloadUpdateAsync(
        ReleaseInfo release,
        IProgress<DownloadProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.DownloadUrl))
        {
            throw new InvalidOperationException("URL unduhan patch tidak ditemukan pada rilis ini.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "SIAP-Print-Update");
        Directory.CreateDirectory(tempDir);

        string safeName = string.IsNullOrWhiteSpace(release.AssetName)
            ? $"SIAP-Print-Tailscale-{release.TagName}.exe"
            : Path.GetFileName(release.AssetName);
        string targetPath = Path.Combine(tempDir, safeName);
        string partPath = targetPath + ".part";

        if (File.Exists(partPath)) File.Delete(partPath);
        if (File.Exists(targetPath)) File.Delete(targetPath);

        using var resp = await SharedHttp.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSize;

        await using (var httpStream = await resp.Content.ReadAsStreamAsync(ct))
        await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            byte[] buffer = new byte[65536];
            long totalRead = 0;
            int read;
            var lastReport = Stopwatch.StartNew();

            while ((read = await httpStream.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;

                if (lastReport.ElapsedMilliseconds >= 120 || totalRead == totalBytes)
                {
                    progress?.Report(new DownloadProgressInfo
                    {
                        BytesDownloaded = totalRead,
                        TotalBytes = totalBytes
                    });
                    lastReport.Restart();
                }
            }
        }

        // Validasi berkas PE (.exe) sederhana (header 'MZ')
        using (var checkFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (checkFs.Length < 1024 * 100)
            {
                throw new InvalidDataException("Berkas patch yang diunduh terlalu kecil atau tidak lengkap.");
            }
            int b0 = checkFs.ReadByte();
            int b1 = checkFs.ReadByte();
            if (b0 != 'M' || b1 != 'Z')
            {
                throw new InvalidDataException("Berkas patch yang diunduh bukan executable Windows yang valid.");
            }
        }

        File.Move(partPath, targetPath, overwrite: true);
        return targetPath;
    }

    /// <summary>
    /// Menerapkan patch ke executable yang sedang berjalan lalu memulai ulang aplikasi secara otomatis.
    /// </summary>
    public static (bool Ok, string Message) ApplyUpdateAndRestart(string downloadedExePath, bool isInstallerAsset)
    {
        try
        {
            if (!File.Exists(downloadedExePath))
            {
                return (false, "Berkas patch tidak ditemukan.");
            }

            if (isInstallerAsset)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = downloadedExePath,
                    UseShellExecute = true
                });
                return (true, "Installer pembaruan sedang dijalankan...");
            }

            string? currentExePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExePath) ||
                Path.GetFileName(currentExePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Patch otomatis tidak dapat menimpa proses dotnet.exe (mode debug). Jalankan dari berkas SIAP-Print-Tailscale.exe.");
            }

            string? appDir = Path.GetDirectoryName(currentExePath);
            if (string.IsNullOrWhiteSpace(appDir))
            {
                return (false, "Direktori aplikasi tidak valid.");
            }

            bool needsElevation = !CanWriteToDirectory(appDir);
            int currentPid = Process.GetCurrentProcess().Id;
            string scriptPath = Path.Combine(Path.GetTempPath(), "SIAP-Print-Update", "apply_patch.cmd");

            // Script batch ringan: tunggu proses lama tutup -> timpa .exe dengan retry -> jalankan versi baru -> hapus file sementara
            string script = $@"@echo off
setlocal
set ""TARGET={currentExePath}""
set ""PATCH={downloadedExePath}""
set ""PID={currentPid}""

:WAIT_LOOP
tasklist /FI ""PID eq %PID%"" 2>NUL | find ""%PID%"" >NUL
if not errorlevel 1 (
    timeout /t 1 /nobreak >NUL
    goto WAIT_LOOP
)

set /a RETRY=0
:COPY_LOOP
copy /Y ""%PATCH%"" ""%TARGET%"" >NUL 2>&1
if errorlevel 1 (
    set /a RETRY+=1
    if %RETRY% LSS 15 (
        timeout /t 1 /nobreak >NUL
        goto COPY_LOOP
    )
    goto CLEANUP
)

start """" ""%TARGET%"" --replace

:CLEANUP
del /F /Q ""%PATCH%"" >NUL 2>&1
del /F /Q ""%~f0"" >NUL 2>&1
";

            File.WriteAllText(scriptPath, script, Encoding.ASCII);

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C \"\"{scriptPath}\"\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (needsElevation)
            {
                psi.Verb = "runas";
            }

            Process.Start(psi);
            return (true, "Patch sedang diterapkan. Aplikasi akan dimulai ulang otomatis...");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal menerapkan patch: {ex.Message}");
        }
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Version ParseVersion(string rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag)) return new Version(0, 0, 0);
        string clean = rawTag.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0) clean = clean.Substring(0, dashIdx);

        if (Version.TryParse(clean, out var parsed))
        {
            return new Version(
                Math.Max(0, parsed.Major),
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build));
        }
        return new Version(0, 0, 0);
    }
}
