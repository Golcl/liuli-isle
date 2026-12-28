using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace LiuliIsle;

public sealed class UpdateInfo
{
    public string Tag { get; init; } = "";
    public string VersionText { get; init; } = "";
    public Version Version { get; init; } = new(0, 0, 0);
    public string Notes { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public string AssetName { get; init; } = "";
    public long AssetSize { get; init; }
    public string? Sha256 { get; init; }
}

/// <summary>
/// GitHub Release 更新检查与一键更新：
/// · 优先用 GitHub API 获取 tag / 更新说明 / 安装包下载地址（含 SHA256 digest）；
///   API 限流时降级用 releases/latest 重定向地址解析 tag，按命名约定拼接安装包 URL。
/// · 下载默认走 Windows 系统代理（用户开了系统代理就自动用）。
/// </summary>
public static class UpdateService
{
    const string Repo = "Golcl/liuli-isle";
    static readonly HttpClient _http;
    static readonly SemaphoreSlim _checkGate = new(1, 1);
    static CancellationTokenSource? _autoCts;
    static string? _snoozedTag;

    public static UpdateInfo? Latest { get; private set; }
    public static bool IsChecking { get; private set; }
    public static string StatusText { get; private set; } = "";
    public static string CurrentVersionText { get; } = ComputeCurrentVersionText();
    public static event Action? Changed;

    static UpdateService()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"LiuliIsle-Updater/{CurrentVersionText}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    static Version CurrentVersionNormalized()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 3, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    static string ComputeCurrentVersionText()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "0.3.3";
    }

    public static void StartAutoCheck()
    {
        _autoCts?.Cancel();
        _autoCts = new CancellationTokenSource();
        var ct = _autoCts.Token;
        Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { return; }
            while (!ct.IsCancellationRequested)
            {
                bool enabled = true;
                try { enabled = AppState.Data.Settings.AutoCheckUpdate; } catch { }
                if (enabled)
                {
                    try { await CheckAsync(manual: false); } catch { }
                }
                try { await Task.Delay(TimeSpan.FromHours(4), ct); } catch (OperationCanceledException) { return; }
            }
        }, ct);
    }

    public static void StopAutoCheck()
    {
        try { _autoCts?.Cancel(); } catch { }
        _autoCts = null;
    }

    public static void SnoozeForSession(string tag) => _snoozedTag = tag;

    public static void CheckFromUser() => _ = CheckAsync(manual: true);

    public static async Task CheckAsync(bool manual)
    {
        if (IsChecking)
        {
            if (manual) UpdateWindow.ShowMessage("检查更新", "正在检查更新，请稍候…");
            return;
        }
        if (!await _checkGate.WaitAsync(0)) return;

        try
        {
            IsChecking = true;
            StatusText = "正在检查新版本…";
            Notify();

            UpdateInfo? info = await FetchLatestInfoAsync();
            if (info == null)
            {
                StatusText = manual ? "检查失败，请检查网络" : "检查失败";
                if (manual) UpdateWindow.ShowMessage("检查更新失败", "无法连接 GitHub 获取最新版本信息。\n请检查网络或代理设置后再试一次。");
                return;
            }

            var current = CurrentVersionNormalized();
            if (info.Version > current)
            {
                Latest = info;
                StatusText = $"发现新版本 v{info.VersionText}";
                Notify();
                if (manual || _snoozedTag != info.Tag)
                    OnUi(() => UpdateWindow.ShowFor(info));
            }
            else
            {
                Latest = null;
                StatusText = "当前已是最新版本";
                if (manual) UpdateWindow.ShowMessage("检查更新", $"当前已是最新版本（v{CurrentVersionText}）");
            }
        }
        catch (Exception ex)
        {
            StatusText = manual ? "检查失败，请检查网络" : "检查失败";
            Debug.WriteLine("update check: " + ex.Message);
            if (manual) UpdateWindow.ShowMessage("检查更新失败", "检查更新时出错：\n" + ex.Message);
        }
        finally
        {
            IsChecking = false;
            _checkGate.Release();
            Notify();
        }
    }

    static async Task<UpdateInfo?> FetchLatestInfoAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        // 1) 标准 GitHub Releases API
        try
        {
            using var resp = await _http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync(cts.Token));
                var root = doc.RootElement;
                string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                string body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
                string dlUrl = "", assetName = "";
                long size = 0;
                string? sha = null;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (!Regex.IsMatch(name, @"-Setup.*\.exe$", RegexOptions.IgnoreCase)) continue;
                        assetName = name;
                        if (a.TryGetProperty("browser_download_url", out var u)) dlUrl = u.GetString() ?? "";
                        if (a.TryGetProperty("size", out var s) && s.TryGetInt64(out long sz)) size = sz;
                        if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String)
                        {
                            string dig = d.GetString() ?? "";
                            if (dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                sha = dig.Substring("sha256:".Length).Trim();
                        }
                        break;
                    }
                }
                return BuildInfoFromTag(tag, body, dlUrl, assetName, size, sha);
            }
            Debug.WriteLine($"update api status: {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine("update api failed: " + ex.Message);
        }

        // 2) API 限流或失败时的降级方案：跟随 /releases/latest 重定向拿 tag（不走 API 配额）
        try
        {
            using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var resp = await _http.GetAsync($"https://github.com/{Repo}/releases/latest", HttpCompletionOption.ResponseHeadersRead, cts2.Token);
            var uri = resp.RequestMessage?.RequestUri;
            if (uri == null) return null;
            int idx = uri.AbsolutePath.IndexOf("/tag/", StringComparison.Ordinal);
            if (idx < 0) return null;
            string tag = uri.AbsolutePath[(idx + 5)..].Trim('/');
            return BuildInfoFromTag(tag, "", "", "", 0, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("update redirect fallback failed: " + ex.Message);
            return null;
        }
    }

    static UpdateInfo? BuildInfoFromTag(string tag, string body, string dlUrl, string assetName, long size, string? sha)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = Regex.Match(tag, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        int major = int.Parse(m.Groups[1].Value), minor = int.Parse(m.Groups[2].Value);
        int build = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        var ver = new Version(major, minor, build);
        string verText = $"{major}.{minor}.{build}";
        string cleanTag = tag.StartsWith('v') || tag.StartsWith('V') ? tag : "v" + tag;

        if (string.IsNullOrWhiteSpace(assetName)) assetName = $"LiuliIsle-Setup-{verText}.exe";
        if (string.IsNullOrWhiteSpace(dlUrl)) dlUrl = $"https://github.com/{Repo}/releases/download/{cleanTag}/{assetName}";
        string notes = CleanNotes(body);

        return new UpdateInfo
        {
            Tag = tag,
            VersionText = verText,
            Version = ver,
            Notes = notes,
            DownloadUrl = dlUrl,
            AssetName = assetName,
            AssetSize = size,
            Sha256 = sha,
        };
    }

    static string CleanNotes(string body)
    {
        var bullets = new List<string>();
        foreach (var raw in (body ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            string stripped = Regex.Replace(line, @"^[#>\s]+", "").Trim();
            if (stripped.StartsWith("- ") || stripped.StartsWith("* "))
            {
                string item = stripped[2..].Replace("`", "").Replace("**", "").Trim();
                if (item.Length > 72) item = item[..72] + "…";
                if (item.Length > 0 && bullets.Count < 6) bullets.Add("- " + item);
            }
        }
        if (bullets.Count > 0) return string.Join("\n", bullets);
        return "- 优化产品体验，提升稳定性\n- 修复已知问题";
    }

    public static async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<double> progress, CancellationToken ct)
    {
        string dir = Path.Combine(Path.GetTempPath(), "LiuliIsleUpdate");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, info.AssetName);
        string? old = file + ".download";
        if (File.Exists(old)) File.Delete(old);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromMinutes(15));

        using (var resp = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, linked.Token))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.AssetSize;
            await using var src = await resp.Content.ReadAsStreamAsync(linked.Token);
            await using (var dst = new FileStream(old, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[256 * 1024];
                long readTotal = 0;
                int n;
                while ((n = await src.ReadAsync(buf, linked.Token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), linked.Token);
                    readTotal += n;
                    if (total > 0) progress.Report(Math.Clamp(readTotal / (double)total, 0, 1));
                }
            }
        }

        File.Move(old, file, true);
        FileInfo fi = new(file);
        if (info.AssetSize > 0 && fi.Length != info.AssetSize)
            throw new IOException($"安装包大小校验失败（期望 {info.AssetSize} 字节，实际 {fi.Length} 字节）。");

        if (!string.IsNullOrWhiteSpace(info.Sha256))
        {
            await using var fs = File.OpenRead(file);
            byte[] hash = await SHA256.HashDataAsync(fs, linked.Token);
            string hex = Convert.ToHexString(hash);
            if (!hex.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("安装包 SHA256 校验失败，文件可能不完整，请重试下载。");
        }

        progress.Report(1.0);
        return file;
    }

    /// <summary>后台静默运行安装包，安装完成后重新启动安装目录下的 LiuliIsle.exe。</summary>
    public static void StartSilentUpdate(string installerPath)
    {
        string installDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        string exePath = Path.Combine(installDir, "LiuliIsle.exe");
        string installerEsc = installerPath.Replace("'", "''");
        string exeEsc = exePath.Replace("'", "''");
        string dirEsc = installDir.Replace("'", "''");

        string script =
            $"Start-Sleep -Milliseconds 1500; " +
            $"$argLine = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"' + '{dirEsc}' + '\"'; " +
            $"$p = Start-Process -FilePath '{installerEsc}' -ArgumentList $argLine -Wait -PassThru; " +
            $"if ($p.ExitCode -eq 0 -and (Test-Path -LiteralPath '{exeEsc}')) {{ Start-Process -FilePath '{exeEsc}' }}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    static void OnUi(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) action();
        else d.BeginInvoke(action);
    }

    static void Notify() => OnUi(() => Changed?.Invoke());
}
