using System.Reflection;
using System.Runtime.InteropServices;

namespace LiuliIsle;

/// <summary>
/// 读取 / 设置桌面上图标的网格位置（通过桌面的 IFolderView）。
/// 用途：图标被隐藏后再显示出来时，资源管理器会把它排到桌面末尾，
/// 这里把它放回隐藏前所在的那个格子。
/// </summary>
public static class DesktopIconLayout
{
    public enum SetResult
    {
        /// <summary>桌面视图里找不到这个项目（可能视图还没刷新完，可以稍后重试）。</summary>
        NotFound,
        /// <summary>已放到目标位置。</summary>
        Done,
        /// <summary>目标格子已经被别的图标占了，保持资源管理器放的位置不动。</summary>
        Occupied,
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X; public int Y; }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp(bool fEnterMode);
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
        [PreserveSig] int EnableModelessSB(bool fEnable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView(out IntPtr ppshv);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint ViewMode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT ppt);
        [PreserveSig] int GetSpacing(out POINT ppt);
        [PreserveSig] int GetDefaultSpacing(out POINT ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);
        [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderIDList(ref Guid rfid, uint flags, IntPtr hToken, out IntPtr ppidl);
    [DllImport("shell32.dll")] static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);
    [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll")] static extern int SHGetNameFromIDList(IntPtr pidl, int sigdnName, out IntPtr ppszName);

    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid FolderIdDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    const int SIGDN_DESKTOPABSOLUTEPARSING = unchecked((int)0x80028000);
    const uint SVSI_POSITIONITEM = 0x80;

    /// <summary>拿到桌面的 IFolderView；失败返回 null。</summary>
    static IFolderView? GetView()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));   // ShellWindows
            if (type == null) return null;
            object? shellWindows = Activator.CreateInstance(type);
            if (shellWindows == null) return null;

            // FindWindowSW(Missing, Missing, SWC_DESKTOP=8, hwnd, SWFO_NEEDDISPATCH=1) → 桌面的 IDispatch
            object? disp = type.InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, shellWindows,
                new object[] { Type.Missing, Type.Missing, 8, 0, 1 });
            if (disp == null) return null;

            Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
            int hr = ((IServiceProvider)disp).QueryService(ref sid, ref iid, out IntPtr browser);
            if (hr != 0 || browser == IntPtr.Zero) return null;
            hr = ((IShellBrowser)Marshal.GetObjectForIUnknown(browser)).QueryActiveShellView(out IntPtr view);
            if (hr != 0 || view == IntPtr.Zero) return null;
            return (IFolderView)Marshal.GetObjectForIUnknown(view);
        }
        catch
        {
            return null;
        }
    }

    static string ParsingName(IntPtr desktopPidl, IntPtr childPidl)
    {
        try
        {
            IntPtr abs = ILCombine(desktopPidl, childPidl);
            if (abs == IntPtr.Zero) return "";
            try
            {
                if (SHGetNameFromIDList(abs, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr p) != 0 || p == IntPtr.Zero) return "";
                try { return Marshal.PtrToStringUni(p) ?? ""; }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            finally { ILFree(abs); }
        }
        catch { return ""; }
    }

    /// <summary>当前桌面上每个图标的格子位置：完整解析名（C:\... 路径 或 ::{CLSID}）→ 坐标。</summary>
    public static Dictionary<string, (int X, int Y)> Snapshot()
    {
        var result = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        var fv = GetView();
        if (fv == null) return result;
        IntPtr deskPidl = IntPtr.Zero;
        try
        {
            if (fv.ItemCount(0, out int count) != 0) return result;
            Guid fid = FolderIdDesktop;
            SHGetKnownFolderIDList(ref fid, 0, IntPtr.Zero, out deskPidl);
            for (int i = 0; i < count; i++)
            {
                if (fv.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    fv.GetItemPosition(pidl, out POINT pt);
                    string name = ParsingName(deskPidl, pidl);
                    if (name.Length > 0 && !result.ContainsKey(name)) result[name] = (pt.X, pt.Y);
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch { }
        finally
        {
            if (deskPidl != IntPtr.Zero) ILFree(deskPidl);
            try { Marshal.FinalReleaseComObject(fv); } catch { }
        }
        return result;
    }

    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr hObject);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint allocType, uint protect);
    [DllImport("kernel32.dll")] static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint freeType);
    [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr process, IntPtr address, IntPtr buffer, UIntPtr size, out UIntPtr written);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, IntPtr buffer, UIntPtr size, out UIntPtr read);

    const int LVM_GETITEMCOUNT = 0x1000 + 4;
    const int LVM_GETITEMRECT = 0x1000 + 14;

    /// <summary>
    /// 桌面上每个可见图标的真实边界（屏幕物理像素矩形，用于区分「点在图标上拖动」还是「空白处拉框选」）。
    /// 优先直接读 SysListView32 的 LVM_GETITEMRECT（真实像素边界、自动排除隐藏项、毫秒级完成）；
    /// 读不到时再退回 IFolderView 网格位置估算。
    /// 只能在正常消息循环里调用（定时器 / UI 事件），绝不能在全局鼠标钩子里做跨进程读取。
    /// </summary>
    public static List<System.Windows.Rect>? ScreenIconRects()
    {
        try
        {
            var exact = TryGetExactListViewItemRects();
            if (exact != null) return exact;
        }
        catch { }
        return ScreenIconRectsFromFolderView();
    }

    static List<System.Windows.Rect>? TryGetExactListViewItemRects()
    {
        var defView = DesktopIcons.FindDefView();
        var list = defView != IntPtr.Zero ? Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null) : IntPtr.Zero;
        if (list == IntPtr.Zero) return null;
        int count = SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
        if (count < 0) return null;
        var result = new List<System.Windows.Rect>(count);
        if (count == 0) return result;

        GetWindowThreadProcessId(list, out uint pid);
        IntPtr proc = OpenProcess(0x0400 | 0x0008 | 0x0010 | 0x0020, false, pid);
        if (proc == IntPtr.Zero) return null;
        IntPtr remote = IntPtr.Zero;
        IntPtr local = IntPtr.Zero;
        try
        {
            remote = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)16, 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 0x04 /* PAGE_READWRITE */);
            local = Marshal.AllocHGlobal(16);
            if (remote == IntPtr.Zero) return null;
            POINT origin = default;
            if (!ClientToScreen(list, ref origin)) return null;
            for (int i = 0; i < count; i++)
            {
                Marshal.WriteInt32(local, 0, 0);   // LVIR_BOUNDS = 0
                Marshal.WriteInt32(local, 4, 0);
                Marshal.WriteInt32(local, 8, 0);
                Marshal.WriteInt32(local, 12, 0);
                if (!WriteProcessMemory(proc, remote, local, (UIntPtr)16, out _)) continue;
                IntPtr ok = SendMessage(list, LVM_GETITEMRECT, (IntPtr)i, remote);
                if (ok == IntPtr.Zero) continue;
                if (!ReadProcessMemory(proc, remote, local, (UIntPtr)16, out _)) continue;
                int l = Marshal.ReadInt32(local, 0), t = Marshal.ReadInt32(local, 4);
                int r = Marshal.ReadInt32(local, 8), b = Marshal.ReadInt32(local, 12);
                if (r - l > 0 && b - t > 0)
                    result.Add(new System.Windows.Rect(origin.X + l, origin.Y + t, r - l, b - t));
            }
            return result;
        }
        catch { return null; }
        finally
        {
            if (local != IntPtr.Zero) Marshal.FreeHGlobal(local);
            if (remote != IntPtr.Zero) VirtualFreeEx(proc, remote, UIntPtr.Zero, 0x8000 /* MEM_RELEASE */);
            CloseHandle(proc);
        }
    }

    static List<System.Windows.Rect>? ScreenIconRectsFromFolderView()
    {
        var rects = new List<System.Windows.Rect>();
        var fv = GetView();
        if (fv == null) return null;
        try
        {
            if (fv.ItemCount(0, out int count) != 0) return null;
            if (count <= 0) return rects;

            POINT spacing = default;
            if (fv.GetSpacing(out spacing) != 0 || spacing.X <= 0 || spacing.Y <= 0)
                fv.GetDefaultSpacing(out spacing);
            if (spacing.X <= 0) spacing.X = 75;
            if (spacing.Y <= 0) spacing.Y = 75;

            // 桌面图标列表视图客户区的左上角（屏幕物理像素）
            POINT origin = default;
            var defView = DesktopIcons.FindDefView();
            var list = defView != IntPtr.Zero ? Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null) : IntPtr.Zero;
            if (list != IntPtr.Zero) ClientToScreen(list, ref origin);

            for (int i = 0; i < count; i++)
            {
                if (fv.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    if (fv.GetItemPosition(pidl, out POINT pt) == 0)
                        rects.Add(new System.Windows.Rect(origin.X + pt.X, origin.Y + pt.Y, spacing.X, spacing.Y));
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch { return null; }
        finally
        {
            try { Marshal.FinalReleaseComObject(fv); } catch { }
        }
        return rects;
    }

    /// <summary>把某个桌面图标放到指定格子（坐标来自 Snapshot / GetItemPosition）。</summary>
    public static SetResult TrySetPosition(string path, int x, int y)
    {
        var fv = GetView();
        if (fv == null) return SetResult.NotFound;
        IntPtr deskPidl = IntPtr.Zero;
        IntPtr targetPidl = IntPtr.Zero;
        try
        {
            if (fv.ItemCount(0, out int count) != 0) return SetResult.NotFound;
            Guid fid = FolderIdDesktop;
            SHGetKnownFolderIDList(ref fid, 0, IntPtr.Zero, out deskPidl);

            bool occupied = false;
            for (int i = 0; i < count; i++)
            {
                if (fv.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                fv.GetItemPosition(pidl, out POINT pt);
                string name = ParsingName(deskPidl, pidl);
                if (string.Equals(name, path, StringComparison.OrdinalIgnoreCase))
                {
                    if (pt.X == x && pt.Y == y) { Marshal.FreeCoTaskMem(pidl); return SetResult.Done; }   // 已经在目标格子
                    if (targetPidl != IntPtr.Zero) { Marshal.FreeCoTaskMem(targetPidl); targetPidl = IntPtr.Zero; }
                    targetPidl = pidl;      // 位置可能还没对上，交给自己处理，晚点再释放
                }
                else
                {
                    if (pt.X == x && pt.Y == y) occupied = true;
                    Marshal.FreeCoTaskMem(pidl);
                }
            }

            if (targetPidl == IntPtr.Zero) return SetResult.NotFound;
            if (occupied) return SetResult.Occupied;

            IntPtr arr = Marshal.AllocHGlobal(IntPtr.Size);
            IntPtr ptMem = Marshal.AllocHGlobal(8);
            try
            {
                Marshal.WriteIntPtr(arr, targetPidl);
                Marshal.WriteInt32(ptMem, 0, x);
                Marshal.WriteInt32(ptMem, 4, y);
                int hr = fv.SelectAndPositionItems(1, arr, ptMem, SVSI_POSITIONITEM);
                return hr == 0 ? SetResult.Done : SetResult.NotFound;
            }
            finally
            {
                Marshal.FreeHGlobal(arr);
                Marshal.FreeHGlobal(ptMem);
            }
        }
        catch { return SetResult.NotFound; }
        finally
        {
            if (targetPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(targetPidl);
            if (deskPidl != IntPtr.Zero) ILFree(deskPidl);
            try { Marshal.FinalReleaseComObject(fv); } catch { }
        }
    }
}
