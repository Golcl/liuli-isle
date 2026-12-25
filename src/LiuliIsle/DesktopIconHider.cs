using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace LiuliIsle;

/// <summary>
/// 把已经放进分组的桌面图标从系统桌面上“藏起来”：
///   · 普通文件 / 文件夹 / 快捷方式 → 给文件加上「隐藏 + 系统」属性（即使开着“显示隐藏文件”也看不到，因为带系统属性属于受保护的系统文件）；
///   · 此电脑 / 回收站 等虚拟图标 → 写 Explorer 的 HideDesktopIcons 开关。
/// 只是单个图标不再显示：桌面其余图标、右键菜单、框选、拖动等原生行为完全不变。
/// 物品移出分组或退出程序时，按记录把属性 / 注册表原样还原，图标回到原来的网格位置。
/// </summary>
public static class DesktopIconHider
{
    const int ATTR_HIDDEN = 0x2;
    const int ATTR_SYSTEM = 0x4;
    const string AttrKind = "attr";
    const string RegKind = "reg";
    const string HideKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
    const int WM_COMMAND = 0x0111;
    const int CMD_REFRESH = 0x7103;

    /// <summary>按当前分组内容对账：隐藏新加入分组的桌面图标、恢复已移出分组的。返回是否有桌面变化。</summary>
    public static bool Sync(LiuliData data)
    {
        if (data == null) return false;
        data.Groups ??= new();
        data.HiddenIcons ??= new();

        // 当前所有分组里的项目路径
        var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in data.Groups)
            foreach (var it in g.Items)
            {
                string p = (it.Path ?? "").Trim();
                if (p.Length == 0) continue;
                wanted[Key(p)] = p;
            }

        bool touched = false;
        List<HiddenIconRecord>? restored = null;

        // 1) 已移出分组的：还原桌面图标
        for (int i = data.HiddenIcons.Count - 1; i >= 0; i--)
        {
            var rec = data.HiddenIcons[i];
            if (wanted.ContainsKey(Key(rec.Path))) continue;
            if (Restore(rec))
            {
                touched = true;
                if (rec.PosX >= 0 && rec.PosY >= 0) (restored ??= new()).Add(rec);
            }
            data.HiddenIcons.RemoveAt(i);
        }

        // 2) 仍在分组且已有记录的：确认隐藏状态还在（例如上次被系统关机打断、或用户手工改回了属性）
        var have = new Dictionary<string, HiddenIconRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var rec in data.HiddenIcons)
        {
            have[Key(rec.Path)] = rec;
            if (Ensure(rec)) touched = true;
        }

        // 3) 新加入分组的：先记下它现在在桌面的哪个格子，然后隐藏
        var toHide = new List<KeyValuePair<string, string>>();
        foreach (var kv in wanted)
            if (!have.ContainsKey(kv.Key)) toHide.Add(kv);

        if (toHide.Count > 0)
        {
            Dictionary<string, (int X, int Y)>? pos = null;      // 首次需要时才给桌面拍位置快照
            var denied = new List<(string path, int orig)>();

            foreach (var kv in toHide)
            {
                pos ??= DesktopIconLayout.Snapshot();
                var rec = TryHide(kv.Value, out int orig, out bool accessDenied);
                if (rec != null)
                {
                    if (pos.TryGetValue(kv.Value, out var pt)) { rec.PosX = pt.X; rec.PosY = pt.Y; }
                    data.HiddenIcons.Add(rec);
                    have[kv.Key] = rec;
                    touched = true;
                }
                else if (accessDenied)
                {
                    denied.Add((kv.Value, orig));
                }
            }

            // 4) 公共桌面（C:\Users\Public\Desktop）里的图标当前用户没有写权限：提权一次（UAC）授权后再隐藏，之后无需再提权
            if (denied.Count > 0 && DesktopElevation.GrantWriteAttributes(denied.Select(d => d.path).ToList()))
            {
                foreach (var (p, orig) in denied)
                {
                    try
                    {
                        File.SetAttributes(p, File.GetAttributes(p) | FileAttributes.Hidden | FileAttributes.System);
                        var rec = new HiddenIconRecord { Path = p, Kind = AttrKind, Orig = orig };
                        if (pos != null && pos.TryGetValue(p, out var pt)) { rec.PosX = pt.X; rec.PosY = pt.Y; }
                        data.HiddenIcons.Add(rec);
                        touched = true;
                    }
                    catch { }
                }
            }
        }

        if (touched) RefreshDesktop();
        if (restored != null) ApplyPositions(restored, synchronous: false);
        return touched;
    }

    /// <summary>还原全部被我们隐藏的桌面图标（退出程序 / 注销时调用）。</summary>
    public static void RestoreAll(LiuliData data)
    {
        if (data?.HiddenIcons == null || data.HiddenIcons.Count == 0) return;
        bool any = false;
        var withPos = new List<HiddenIconRecord>();
        foreach (var rec in data.HiddenIcons)
        {
            if (!Restore(rec)) continue;
            any = true;
            if (rec.PosX >= 0 && rec.PosY >= 0) withPos.Add(rec);
        }
        data.HiddenIcons.Clear();
        if (!any) return;
        RefreshDesktop();
        if (withPos.Count > 0) ApplyPositions(withPos, synchronous: true);
    }

    // ---------------- 还原图标原来的格子位置 ----------------

    static readonly List<HiddenIconRecord> _pendingPos = new();
    static System.Windows.Threading.DispatcherTimer? _posTimer;
    static int _posTries;

    /// <summary>
    /// 图标重新显示后，资源管理器会把它排到桌面末尾；这里把它放回隐藏前的格子。
    /// synchronous = true 用于退出程序时（等一小会儿直到放好，因为退出后定时器不会再跑）。
    /// </summary>
    static void ApplyPositions(List<HiddenIconRecord> records, bool synchronous)
    {
        foreach (var r in records)
            if (!_pendingPos.Contains(r)) _pendingPos.Add(r);
        if (_pendingPos.Count == 0) return;

        if (synchronous)
        {
            for (int i = 0; i < 60 && _pendingPos.Count > 0; i++)
            {
                FlushPositions();
                if (_pendingPos.Count > 0) Thread.Sleep(50);
            }
            _pendingPos.Clear();
            return;
        }

        FlushPositions();
        if (_pendingPos.Count > 0 && _posTimer == null)
        {
            _posTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _posTimer.Tick += (_, _) =>
            {
                FlushPositions();
                if (_pendingPos.Count == 0 || ++_posTries > 40)
                {
                    _posTimer!.Stop();
                    _posTries = 0;
                    if (_pendingPos.Count > 0) _pendingPos.Clear();
                }
            };
        }
        if (_pendingPos.Count > 0) { _posTries = 0; _posTimer!.Start(); }
    }

    static void FlushPositions()
    {
        // 按原顺序逐个处理；桌面的视图刷新是异步的：刷新刚结束时视图里可能还没有这些图标（NotFound），
        // 也可能暂时被资源管理器塞到别的格子里占住了目标位置（Occupied）——这两种都留到下一轮再试。
        for (int i = 0; i < _pendingPos.Count; )
        {
            var r = _pendingPos[i];
            var res = DesktopIconLayout.TrySetPosition(r.Path, r.PosX, r.PosY);
            if (res == DesktopIconLayout.SetResult.Done) _pendingPos.RemoveAt(i);
            else i++;
        }
    }

    // ---------------- 隐藏 ----------------

    static HiddenIconRecord? TryHide(string path, out int orig, out bool accessDenied)
    {
        orig = 0;
        accessDenied = false;

        // 虚拟图标（此电脑、回收站、控制面板…）：::{CLSID}
        if (TryVirtualClsid(path, out string clsid))
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(HideKey);
                if (key == null) return null;
                object? cur = key.GetValue(clsid);
                orig = cur is int v ? v : -1;
                if (orig == 1) return null;                      // 系统里本来就是隐藏的，桌面上没有它
                key.SetValue(clsid, 1, RegistryValueKind.DWord);
                return new HiddenIconRecord { Path = path, Kind = RegKind, Orig = orig };
            }
            catch { return null; }
        }

        try
        {
            if (!IsDesktopEntry(path)) return null;               // 不是直接摆在桌面上的项目（比如“添加项目…”选的 D 盘文件）
            if (!File.Exists(path) && !Directory.Exists(path)) return null;

            var cur = File.GetAttributes(path);
            orig = (int)cur;
            if (((orig & ATTR_HIDDEN) != 0) && ((orig & ATTR_SYSTEM) != 0)) return null;  // 本来就不可见

            try
            {
                File.SetAttributes(path, cur | FileAttributes.Hidden | FileAttributes.System);
            }
            catch (UnauthorizedAccessException)
            {
                accessDenied = true;                           // 公共桌面里的图标：没有写权限，需要提权
                return null;
            }
            return new HiddenIconRecord { Path = path, Kind = AttrKind, Orig = orig };
        }
        catch { return null; }
    }

    /// <summary>已有记录的项：如果隐藏状态丢了就补上。返回是否做了改动。</summary>
    static bool Ensure(HiddenIconRecord rec)
    {
        if (rec.Kind == RegKind)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(HideKey, true);
                if (key == null) return false;
                var cur = key.GetValue(rec.Path.Substring(2));
                if (cur is int v && v == 1) return false;
                key.SetValue(rec.Path.Substring(2), 1, RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        try
        {
            if (!File.Exists(rec.Path) && !Directory.Exists(rec.Path)) return false;
            var cur = File.GetAttributes(rec.Path);
            if ((cur & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) return false;
            File.SetAttributes(rec.Path, cur | FileAttributes.Hidden | FileAttributes.System);
            return true;
        }
        catch { return false; }
    }

    // ---------------- 还原 ----------------

    static bool Restore(HiddenIconRecord rec)
    {
        if (rec.Kind == RegKind)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(HideKey, true);
                if (key == null) return false;
                string clsid = rec.Path.Substring(2);
                if (rec.Orig < 0) key.DeleteValue(clsid, false);
                else key.SetValue(clsid, rec.Orig, RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        try
        {
            string p = rec.Path;
            if (!File.Exists(p) && !Directory.Exists(p)) return false;      // 已被删除 / 改名
            int a = (int)File.GetAttributes(p);
            a &= ~(ATTR_HIDDEN | ATTR_SYSTEM);
            a |= rec.Orig & (ATTR_HIDDEN | ATTR_SYSTEM);                     // 原本就是隐藏/系统的位照旧保留
            File.SetAttributes(p, (FileAttributes)a);
            return true;
        }
        catch { return false; }
    }

    // ---------------- 工具 ----------------

    static string Key(string path) => path.Trim().TrimEnd('\\', '/');

    /// <summary>是不是直接放在“桌面”文件夹（当前用户桌面或公共桌面）里的项目。</summary>
    static bool IsDesktopEntry(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(full.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(dir)) return false;
            string user = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory).TrimEnd('\\', '/');
            string pub = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory).TrimEnd('\\', '/');
            return string.Equals(dir, user, StringComparison.OrdinalIgnoreCase)
                || string.Equals(dir, pub, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>是否为 "::{GUID}" 形式的 Shell 虚拟图标。</summary>
    public static bool TryVirtualClsid(string path, out string clsid)
    {
        clsid = "";
        string p = (path ?? "").Trim();
        if (!p.StartsWith("::{", StringComparison.Ordinal) || !p.EndsWith("}", StringComparison.Ordinal)) return false;
        if (p.Length < 8) return false;
        string g = p.Substring(3, p.Length - 4);
        if (!Guid.TryParse(g, out _)) return false;
        clsid = p.Substring(2);       // "{GUID}"
        return true;
    }

    /// <summary>通知资源管理器桌面刷新一下（等同在桌面按 F5），让图标的显示/隐藏立刻生效。</summary>
    static void RefreshDesktop()
    {
        try
        {
            var defView = DesktopIcons.FindDefView();
            if (defView != IntPtr.Zero)
                Native.SendMessage(defView, WM_COMMAND, (IntPtr)CMD_REFRESH, IntPtr.Zero);
        }
        catch { }
    }
}

/// <summary>
/// 公共桌面（C:\Users\Public\Desktop）里的图标当前用户没有写权限，改不了属性。
/// 这里用一次 UAC 提权（以 --elevate-hide 参数再启动本程序的一个无界面实例）：
/// 给目标文件加上「写属性」权限并设为 隐藏+系统。权限加上之后，本进程以后可以直接切换属性、退出时还原，不再弹 UAC。
/// </summary>
public static class DesktopElevation
{
    const string JobArg = "--elevate-hide";

    /// <summary>弹 UAC 提权并等待小助手完成。返回 true 表示提权进程正常结束（用户取消或失败返回 false）。</summary>
    public static bool GrantWriteAttributes(IReadOnlyList<string> paths)
    {
        if (paths == null || paths.Count == 0) return false;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;

        string job = Path.Combine(Path.GetTempPath(), $"liuli-elevate-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(job, paths, new System.Text.UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = JobArg + " \"" + job + "\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            return p.WaitForExit(180_000);
        }
        catch
        {
            return false;      // 用户取消了 UAC 等情况
        }
        finally
        {
            try { File.Delete(job); } catch { }
        }
    }

    /// <summary>提权实例的入口：处理任务文件里的路径，返回 true 表示本次是提权小助手，应立即退出。</summary>
    public static bool TryRunJob(string[] args)
    {
        if (args == null || args.Length == 0 || !string.Equals(args[0], JobArg, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            if (args.Length >= 2 && File.Exists(args[1]))
            {
                var user = WindowsIdentity.GetCurrent().User;
                if (user != null)
                {
                    foreach (var raw in File.ReadAllLines(args[1]))
                    {
                        string p = raw.Trim();
                        if (p.Length > 0) GrantAndHide(p, user);
                    }
                }
            }
        }
        catch { }
        return true;
    }

    static void GrantAndHide(string path, SecurityIdentifier user)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                var sec = di.GetAccessControl();
                sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.WriteAttributes, AccessControlType.Allow));
                di.SetAccessControl(sec);
            }
            else if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                var sec = fi.GetAccessControl();
                sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.WriteAttributes, AccessControlType.Allow));
                fi.SetAccessControl(sec);
            }
            else return;
        }
        catch
        {
            return;    // 授权失败就不隐藏，避免之后无法还原
        }

        try { File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden | FileAttributes.System); }
        catch { }
    }
}