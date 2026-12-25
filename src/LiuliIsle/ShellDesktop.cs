using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiuliIsle;

/// <summary>桌面 Shell 命名空间：枚举真实桌面上的全部图标（含此电脑/回收站等虚拟项），取图标与打开方式。</summary>
public static class ShellDesktop
{
    const uint SHCONTF_FOLDERS = 0x20;
    const uint SHCONTF_NONFOLDERS = 0x40;
    const int SIGDN_NORMALDISPLAY = 0;
    const int SIGDN_DESKTOPABSOLUTEPARSING = unchecked((int)0x80028000);

    const uint SHGFI_ICON = 0x100;
    const uint SHGFI_LARGEICON = 0x0;
    const uint SHGFI_LINKOVERLAY = 0x8000;
    const uint SHGFI_PIDL = 0x8;

    const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    static readonly Guid FolderIdDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        [PreserveSig]
        int ParseDisplayName(IntPtr hwnd, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPWStr)] string? name, out uint eaten, out IntPtr pidl, ref uint attrs);
        [PreserveSig]
        int EnumObjects(IntPtr hwnd, uint flags, out IEnumIDList? enumIdList);
    }

    [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumIDList
    {
        [PreserveSig]
        int Next(uint celt, out IntPtr rgelt, out uint pceltFetched);
        [PreserveSig]
        int Skip(uint celt);
        [PreserveSig]
        int Reset();
        [PreserveSig]
        int Clone(out IEnumIDList ppenum);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll")]
    static extern int SHGetDesktopFolder(out IShellFolder ppshf);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderIDList(ref Guid rfid, uint flags, IntPtr hToken, out IntPtr ppidl);

    [DllImport("shell32.dll")]
    static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    static extern int SHGetNameFromIDList(IntPtr pidl, int sigdnName, out IntPtr ppszName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name,
        IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>枚举桌面上的全部 Shell 项目（虚拟项与文件系统项）。</summary>
    public static List<LiuliItem> Enumerate()
    {
        var items = new List<LiuliItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IShellFolder? folder = null;
        IEnumIDList? enumerator = null;
        IntPtr desktopPidl = IntPtr.Zero;
        try
        {
            if (SHGetDesktopFolder(out folder) != 0 || folder == null) return items;
            if (folder.EnumObjects(IntPtr.Zero, SHCONTF_FOLDERS | SHCONTF_NONFOLDERS, out enumerator) != 0 ||
                enumerator == null)
                return items;

            var fid = FolderIdDesktop;
            SHGetKnownFolderIDList(ref fid, 0, IntPtr.Zero, out desktopPidl);

            while (true)
            {
                int hr = enumerator.Next(1, out var relPidl, out uint fetched);
                if (hr != 0 || fetched != 1 || relPidl == IntPtr.Zero) break;
                IntPtr absPidl = desktopPidl != IntPtr.Zero ? ILCombine(desktopPidl, relPidl) : IntPtr.Zero;
                try
                {
                    if (absPidl == IntPtr.Zero) continue;
                    string parsing = GetName(absPidl, SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrWhiteSpace(parsing) || !seen.Add(parsing)) continue;
                    string display = GetName(absPidl, SIGDN_NORMALDISPLAY);
                    items.Add(new LiuliItem
                    {
                        Name = string.IsNullOrWhiteSpace(display) ? parsing : display,
                        Path = parsing,
                        Kind = "file",
                        Icon = IconFromPidl(absPidl),
                    });
                }
                finally
                {
                    if (absPidl != IntPtr.Zero) ILFree(absPidl);
                    ILFree(relPidl);
                }
            }
        }
        catch { }
        finally
        {
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (desktopPidl != IntPtr.Zero) ILFree(desktopPidl);
        }
        return items;
    }

    /// <summary>取某个项目（完整路径或 ::{CLSID}）的图标。</summary>
    public static ImageSource? GetIconForPath(string path)
    {
        lock (IconCache)
        {
            if (IconCache.TryGetValue(path, out var known)) return known;
        }

        ImageSource? icon = null;
        try
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) == 0 && pidl != IntPtr.Zero)
            {
                try
                {
                    icon = IconFromPidl(pidl);
                }
                finally
                {
                    ILFree(pidl);
                }
            }
        }
        catch { }

        lock (IconCache) IconCache[path] = icon;
        return icon;
    }

    /// <summary>用 Shell 打开项目（支持文件、文件夹、快捷方式与虚拟项）。</summary>
    public static bool Open(string path)
    {
        try
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
                return false;
            try
            {
                var info = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                    fMask = SEE_MASK_INVOKEIDLIST,
                    hwnd = IntPtr.Zero,
                    lpVerb = "open",
                    lpIDList = pidl,
                    nShow = 1,
                };
                return ShellExecuteEx(ref info);
            }
            finally
            {
                ILFree(pidl);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 解析拖放数据里的 "Shell IDList Array"（CIDA 结构），得到被拖拽的桌面/资源管理器项目。
    /// 支持 此电脑、回收站 等虚拟项，以及普通文件与快捷方式。
    /// </summary>
    public static List<LiuliItem> FromShellIDList(byte[] buf)
    {
        var items = new List<LiuliItem>();
        if (buf == null || buf.Length < 8) return items;
        int cidl = BitConverter.ToInt32(buf, 0);
        if (cidl <= 0 || cidl > 4096) return items;

        IntPtr parent = PidlFromBytes(buf, BitConverter.ToInt32(buf, 4));
        if (parent == IntPtr.Zero) return items;
        try
        {
            for (int i = 0; i < cidl; i++)
            {
                int offPos = 4 + 4 * (i + 1);
                if (offPos + 4 > buf.Length) break;
                IntPtr child = PidlFromBytes(buf, BitConverter.ToInt32(buf, offPos));
                if (child == IntPtr.Zero) continue;
                IntPtr abs = IntPtr.Zero;
                try
                {
                    abs = ILCombine(parent, child);
                    if (abs == IntPtr.Zero) continue;
                    string parsing = GetName(abs, SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrWhiteSpace(parsing)) continue;
                    string display = GetName(abs, SIGDN_NORMALDISPLAY);
                    items.Add(new LiuliItem
                    {
                        Name = string.IsNullOrWhiteSpace(display) ? parsing : display,
                        Path = parsing,
                        Kind = "file",
                        Icon = IconFromPidl(abs),
                    });
                }
                finally
                {
                    if (abs != IntPtr.Zero) ILFree(abs);
                    Marshal.FreeCoTaskMem(child);
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(parent);
        }
        return items;
    }

    /// <summary>从 CIDA 缓冲区复制一段以 0 结尾的 ITEMIDLIST 到非托管内存。</summary>
    static IntPtr PidlFromBytes(byte[] buf, int offset)
    {
        if (offset < 0 || offset + 2 > buf.Length) return IntPtr.Zero;
        int o = offset;
        while (o + 2 <= buf.Length)
        {
            int cb = BitConverter.ToUInt16(buf, o);
            o += 2;
            if (cb == 0) break;
            o += cb;
            if (o > buf.Length) return IntPtr.Zero;
        }
        int end = Math.Min(o, buf.Length);
        int size = end - offset;
        if (size < 2) return IntPtr.Zero;
        IntPtr p = Marshal.AllocCoTaskMem(size);
        Marshal.Copy(buf, offset, p, size);
        return p;
    }

    static string GetName(IntPtr pidl, int sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out var ptr) != 0 || ptr == IntPtr.Zero) return "";
        try
        {
            return Marshal.PtrToStringUni(ptr) ?? "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    static ImageSource? IconFromPidl(IntPtr pidl)
    {
        try
        {
            var info = new SHFILEINFO();
            uint flags = SHGFI_PIDL | SHGFI_ICON | SHGFI_LARGEICON | SHGFI_LINKOVERLAY;
            var result = SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            DestroyIcon(info.hIcon);
            return source;
        }
        catch
        {
            return null;
        }
    }
}
