using System.Runtime.InteropServices;
using System.Windows;

namespace LiuliIsle;

/// <summary>通过 Shell 的原生 IContextMenu 弹出与资源管理器桌面一致的右键菜单。</summary>
public static class ShellContextMenu
{
    const uint CMF_NORMAL = 0x0000;
    const uint TPM_RETURNCMD = 0x0100;
    const uint TPM_RIGHTBUTTON = 0x0002;
    const uint WM_NULL = 0x0000;

    static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");
    static readonly Guid IID_IShellView = new("000214e3-0000-0000-c000-000000000046");
    static readonly Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");

    /// <summary>在屏幕坐标 screenPoint 处显示 parsingName 对应项目的系统右键菜单。</summary>
    public static bool Show(IntPtr owner, string parsingName, Point screenPoint)
    {
        if (string.IsNullOrWhiteSpace(parsingName)) return false;

        IShellItem? item = null;
        object? cmObj = null;
        IntPtr menu = IntPtr.Zero;
        try
        {
            var iid = IID_IShellItem;
            item = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid);
            if (item == null) return false;

            var bhid = BHID_SFUIObject;
            var cmIid = IID_IContextMenu;
            if (item.BindToHandler(IntPtr.Zero, ref bhid, ref cmIid, out var pcm) != 0 || pcm == IntPtr.Zero)
                return false;

            try { cmObj = Marshal.GetObjectForIUnknown(pcm); }
            finally { Marshal.Release(pcm); }
            var cm = (IContextMenu)cmObj;

            menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return false;
            if (cm.QueryContextMenu(menu, 0, 1, 0x7FFF, CMF_NORMAL) < 0) return false;

            SetForegroundWindow(owner);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON,
                (int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y), owner, IntPtr.Zero);
            PostMessage(owner, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (cmd <= 0) return true;

            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                fMask = 0,
                hwnd = owner,
                lpVerb = (IntPtr)(cmd - 1),
                nShow = 1, // SW_SHOWNORMAL
            };
            cm.InvokeCommand(ref info);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (menu != IntPtr.Zero) DestroyMenu(menu);
            if (cmObj != null && Marshal.IsComObject(cmObj)) Marshal.ReleaseComObject(cmObj);
            if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>弹出系统桌面的原生右键菜单（查看/排序/刷新/新建/显示设置/个性化等）。</summary>
    public static bool ShowDesktopBackground(IntPtr owner, Point screenPoint)
    {
        object? viewObj = null;
        object? cmObj = null;
        IntPtr menu = IntPtr.Zero;
        IShellFolder? desktop = null;
        try
        {
            desktop = SHGetDesktopFolder();
            if (desktop == null) return false;

            var viewIid = IID_IShellView;
            desktop.CreateViewObject(owner, ref viewIid, out var pview);
            if (pview == IntPtr.Zero) return false;
            try { viewObj = Marshal.GetObjectForIUnknown(pview); }
            finally { Marshal.Release(pview); }
            var view = (IShellView)viewObj;

            var cmIid = IID_IContextMenu;
            view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref cmIid, out var pcm);
            if (pcm == IntPtr.Zero) return false;
            try { cmObj = Marshal.GetObjectForIUnknown(pcm); }
            finally { Marshal.Release(pcm); }
            var cm = (IContextMenu)cmObj;

            menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return false;
            if (cm.QueryContextMenu(menu, 0, 1, 0x7FFF, CMF_NORMAL) < 0) return false;

            SetForegroundWindow(owner);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON,
                (int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y), owner, IntPtr.Zero);
            PostMessage(owner, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (cmd <= 0) return true;

            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                fMask = 0,
                hwnd = owner,
                lpVerb = (IntPtr)(cmd - 1),
                nShow = 1,
            };
            cm.InvokeCommand(ref info);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (menu != IntPtr.Zero) DestroyMenu(menu);
            if (cmObj != null && Marshal.IsComObject(cmObj)) Marshal.ReleaseComObject(cmObj);
            if (viewObj != null && Marshal.IsComObject(viewObj)) Marshal.ReleaseComObject(viewObj);
            if (desktop != null && Marshal.IsComObject(desktop)) Marshal.ReleaseComObject(desktop);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern IShellItem SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid);

    [DllImport("shell32.dll", PreserveSig = false)]
    static extern IShellFolder SHGetDesktopFolder();

    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")]
    static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszDisplayName,
            out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
        void EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
        void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint cidl, IntPtr apidl, ref uint rgfInOut);
        void GetUIObjectOf(IntPtr hwndOwner, uint cidl, IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
        void GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pszName);
        void SetNameOf(IntPtr hwnd, IntPtr pidl,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string pszName,
            uint uFlags, out IntPtr ppidlOut);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
        [PreserveSig] int EnableModeless(bool fEnable);
        [PreserveSig] int UIActivate(uint uState);
        [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, out IntPtr phwnd);
        [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(IntPtr pfs);
        [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFO pici);
        [PreserveSig] int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CMINVOKECOMMANDINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public int dwHotKey;
        public IntPtr hIcon;
    }
}