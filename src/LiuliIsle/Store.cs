using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace LiuliIsle;

public static class Paths
{
    public static string RepoRoot { get; } = FindRepoRoot();
    public static string DataDir => Path.Combine(RepoRoot, "data");
    public static string DataFile => Path.Combine(DataDir, "liuli.json");
    public static string AssetsDir => Path.Combine(RepoRoot, "assets");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LiuliIsle.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }
}

public static class Store
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static LiuliData Load()
    {
        LiuliData data;
        try
        {
            if (File.Exists(Paths.DataFile))
            {
                var json = File.ReadAllText(Paths.DataFile);
                data = JsonSerializer.Deserialize<LiuliData>(json, JsonOpts) ?? NewFirstRun();
            }
            else
            {
                data = NewFirstRun();
            }
        }
        catch
        {
            var bak = Paths.DataFile + ".broken";
            try { File.Copy(Paths.DataFile, bak, true); } catch { }
            data = NewFirstRun();
        }

        data.Settings ??= new LiuliSettings();
        data.Groups ??= new();
        data.FreeItems ??= new();
        data.IgnoredPaths ??= new();
        data.HiddenIcons ??= new();
        data.WallpaperPath ??= Wallpaper.CurrentPath();
        // 功能卡片是按类型勾选的单一卡片：同一类型若有多张只保留第一张。
        foreach (var widgetType in new[] { "clock", "calendar" })
        {
            var extras = data.Groups.Where(g => g.CardType == widgetType).Skip(1).ToList();
            foreach (var extra in extras) data.Groups.Remove(extra);
        }
        var clocks = data.Groups.Where(g => g.CardType == "clock").ToList();
        if (clocks.Count > 0)
        {
            data.Settings.ClockUse24Hour = clocks[0].ClockUse24Hour;
            data.Settings.ClockShowSeconds = clocks[0].ClockShowSeconds;
        }
        var calendars = data.Groups.Where(g => g.CardType == "calendar").ToList();
        if (calendars.Count > 0)
            data.Settings.CalendarShowAdjacentDays = calendars[0].CalendarShowAdjacentDays;
        MigrateToFreeItems(data);
        return data;
    }

    /// <summary>v2：桌面项目默认直接摆在桌面上（不属于任何分组），旧的「未分组」自动拆开。</summary>
    static void MigrateToFreeItems(LiuliData data)
    {
        if (data.Version >= 2) return;
        data.Version = 2;

        var inbox = data.Groups.FirstOrDefault(g => g.Name == "未分组");
        if (inbox == null) return;
        foreach (var item in inbox.Items.ToList())
        {
            item.DeskX = null;
            item.DeskY = null;
            data.FreeItems.Add(item);
        }
        inbox.Items.Clear();
        data.Groups.Remove(inbox);
    }

    static LiuliData NewFirstRun()
    {
        // 桌面本身保持原样，不再把桌面图标导入为 FreeItems；
        // 分组只保存用户主动加入的项目（从桌面拖入卡片 / 在管理器里添加）。
        return new LiuliData
        {
            Version = 2,
            WallpaperPath = Wallpaper.CurrentPath(),
        };
    }

    public static void Save(LiuliData data)
    {
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            var json = JsonSerializer.Serialize(data, JsonOpts);
            var tmp = Paths.DataFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, Paths.DataFile, true);
        }
        catch
        {
            // 保存失败时忽略，避免打断交互；下次变更会重试
        }
    }
}

public static class Wallpaper
{
    public static string? CurrentPath()
    {
        var com = TryComWallpaper();
        if (!string.IsNullOrEmpty(com) && File.Exists(com)) return com;

        // TranscodedWallpaper 是 Windows 的壁纸缓存（部分主题/幻灯片场景下更准确）
        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (File.Exists(transcoded)) return transcoded;

        try
        {
            var v = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
            if (!string.IsNullOrWhiteSpace(v) && File.Exists(v)) return v;
        }
        catch { }

        var fallback = Path.Combine(Paths.AssetsDir, "wallpaper.jpg");
        return File.Exists(fallback) ? fallback : null;
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string? monitorID,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string wallpaper);
        [System.Runtime.InteropServices.PreserveSig]
        int GetWallpaper([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string? monitorID,
            out IntPtr wallpaper);
        [System.Runtime.InteropServices.PreserveSig]
        int GetMonitorDevicePathAt(uint monitorIndex, out IntPtr monitorID);
        [System.Runtime.InteropServices.PreserveSig]
        int GetMonitorDevicePathCount(out uint count);
        [System.Runtime.InteropServices.PreserveSig]
        int GetMonitorRECT(IntPtr monitorID, out Native.RECT displayRect);
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass
    {
    }

    static string? TryComWallpaper()
    {
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();

            if (dw.GetWallpaper(null, out var all) == 0 && all != IntPtr.Zero)
            {
                var path = System.Runtime.InteropServices.Marshal.PtrToStringUni(all);
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem(all);
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
            }

            if (dw.GetMonitorDevicePathCount(out uint count) != 0) return null;
            for (uint i = 0; i < count; i++)
            {
                if (dw.GetMonitorDevicePathAt(i, out var idPtr) != 0 || idPtr == IntPtr.Zero) continue;
                try
                {
                    if (dw.GetMonitorRECT(idPtr, out var rect) != 0) continue;
                    if (rect.Left != 0 || rect.Top != 0) continue;
                    var id = System.Runtime.InteropServices.Marshal.PtrToStringUni(idPtr);
                    if (dw.GetWallpaper(id, out var wp) != 0 || wp == IntPtr.Zero) continue;
                    var path = System.Runtime.InteropServices.Marshal.PtrToStringUni(wp);
                    System.Runtime.InteropServices.Marshal.FreeCoTaskMem(wp);
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeCoTaskMem(idPtr);
                }
            }
        }
        catch { }
        return null;
    }
}
