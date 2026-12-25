using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LiuliIsle;

/// <summary>
/// 任务栏玻璃卡片：LiuliIsle 把内置的 Windows 11 Taskbar Styler 模块直接加载进
/// explorer.exe（通过自带的极简宿主 windhawk.dll），不需要安装或运行 Windhawk。
/// 任务栏背景做成和桌面分组卡片一样的观感：大圆角 + 白色细边 + 透出模糊的壁纸；
/// 只改任务栏背景的画刷与边距，不改任务栏的按钮、右键菜单和任何交互。
/// </summary>
public static class TaskbarGlass
{
    const string StubFileName = "windhawk.dll";
    const string ModFileName = "taskbar-styler.dll";
    const string IniFileName = "taskbar.ini";

    static string NativeDir => Path.Combine(AppContext.BaseDirectory, "native");
    static string StubPath => Path.Combine(NativeDir, StubFileName);
    static string ModPath => Path.Combine(NativeDir, ModFileName);
    static string IniPath => Path.Combine(NativeDir, IniFileName);

    // ---------------- 期望配置（UI 线程写入） ----------------

    static readonly object _lock = new();
    static bool _desiredOn;
    static int _desiredBlur = 8;
    static int _desiredTint = 16;
    static int _desiredRadius = 18;
    static long _desiredVersion;
    static bool _started;
    static bool _shutdown;
    static Thread? _worker;
    static readonly AutoResetEvent _wake = new(false);

    // ---------------- 以下只在工作线程 / Shutdown 里访问 ----------------

    static int _appliedPid;
    static long _appliedVersion;
    static int _candidatePid;
    static long _candidateSince;

    /// <summary>应用设置（可随时调用；内部会合并连续拖动，约 0.2 秒后生效）。</summary>
    public static void Apply(LiuliSettings s)
    {
        bool on = s.TaskbarGlass;
        int blur = Math.Clamp((int)Math.Round(s.TaskbarBlur), 0, 40);
        int tint = Math.Clamp((int)Math.Round(s.TaskbarTint), 0, 160);
        int radius = Math.Clamp((int)Math.Round(s.TaskbarRadius), 0, 40);

        lock (_lock)
        {
            if (_shutdown) return;
            bool changed = !_started || on != _desiredOn || blur != _desiredBlur || tint != _desiredTint || radius != _desiredRadius;
            _desiredOn = on;
            _desiredBlur = blur;
            _desiredTint = tint;
            _desiredRadius = radius;
            if (changed) _desiredVersion++;
            if (!_started)
            {
                _started = true;
                _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "LiuliTaskbar" };
                _worker.Start();
            }
        }
        _wake.Set();
    }

    /// <summary>停止任务栏效果并还原系统原生样式（退出程序时调用）。</summary>
    public static void Shutdown()
    {
        Thread? worker;
        lock (_lock)
        {
            if (!_started) return;
            _shutdown = true;
            _desiredOn = false;
            _desiredVersion++;
            worker = _worker;
            _worker = null;
        }
        _wake.Set();
        try { if (worker != null && worker.IsAlive) worker.Join(5000); } catch { }
        StopApplied();
    }

    static void StopApplied()
    {
        int p = _appliedPid;
        if (p == 0) return;
        try { if (StopInExplorer(p)) Log($"stopped in explorer {p}"); } catch { }
        _appliedPid = 0;
        _appliedVersion = 0;
        _candidatePid = 0;
    }

    static void WorkerLoop()
    {
        while (true)
        {
            bool signaled = _wake.WaitOne(1200);
            bool stop;
            lock (_lock) stop = _shutdown;
            if (stop) break;

            if (signaled)
            {
                // 拖动滑杆时合并连续改动，避免每一格都让任务栏重载一遍
                Thread.Sleep(180);
                _wake.Reset();
            }

            try { Tick(); }
            catch (Exception ex) { Log("tick: " + ex.Message); }

            lock (_lock) stop = _shutdown;
            if (stop) break;
        }
        StopApplied();
    }

    static void Tick()
    {
        bool on;
        int blur, tint, radius;
        long version;
        lock (_lock)
        {
            if (_shutdown) return;
            on = _desiredOn;
            blur = _desiredBlur;
            tint = _desiredTint;
            radius = _desiredRadius;
            version = _desiredVersion;
        }

        int pid = FindShellPid();
        if (pid == 0) return;

        if (!on)
        {
            if (_appliedPid != 0)
            {
                Log($"disable: stopping explorer {_appliedPid}");
                StopInExplorer(_appliedPid);
                _appliedPid = 0;
                _appliedVersion = 0;
                _candidatePid = 0;
            }
            return;
        }

        if (pid != _appliedPid)
        {
            // 新的 explorer / 第一次启用：等任务栏初始化稳定一点再注入
            if (pid != _candidatePid)
            {
                _candidatePid = pid;
                _candidateSince = Environment.TickCount64;
                double uptime = ProcessUptimeSeconds(pid);
                if (uptime >= 8) _candidateSince -= 2000;
                Log($"new explorer pid {pid} (uptime {uptime:F1}s)");
            }
            if (Environment.TickCount64 - _candidateSince < 1500) return;
            if (!TaskbarWindowBelongsTo(pid)) return;

            WriteIni(blur, tint, radius);
            if (InjectStub(pid) && InvokeRemote(pid, "LiuliTaskbar_Start", 25000))
            {
                bool stopNow;
                lock (_lock) stopNow = _shutdown;
                if (stopNow)
                {
                    StopInExplorer(pid);
                    Log($"started in explorer {pid}, but app is exiting; stopped again");
                }
                else
                {
                    _appliedPid = pid;
                    _appliedVersion = version;
                    _candidatePid = 0;
                    Log($"started in explorer {pid}");
                }
            }
            else
            {
                Log($"start failed for explorer {pid}");
            }
            return;
        }

        if (_appliedVersion != version)
        {
            WriteIni(blur, tint, radius);
            if (InvokeRemote(_appliedPid, "LiuliTaskbar_Reload", 15000))
            {
                _appliedVersion = version;
                Log("settings reloaded");
            }
            else
            {
                Log("reload failed; will re-inject on next tick");
                _appliedPid = 0;
                _appliedVersion = 0;
                _candidatePid = 0;
            }
        }
    }

    // ---------------- taskbar.ini：交给模块的样式配置 ----------------

    // 任务栏玻璃的白色描边：上、下两条边最亮，左右中段淡一些（和桌面分组卡片的描边一致）。
    const string GlassRimXaml =
        "<LinearGradientBrush StartPoint=\"0,0\" EndPoint=\"0,1\">" +
        "<GradientStop Color=\"#FFFFFFFF\" Offset=\"0\"/>" +
        "<GradientStop Color=\"#D0FFFFFF\" Offset=\"0.05\"/>" +
        "<GradientStop Color=\"#8CFFFFFF\" Offset=\"0.22\"/>" +
        "<GradientStop Color=\"#8CFFFFFF\" Offset=\"0.78\"/>" +
        "<GradientStop Color=\"#D8FFFFFF\" Offset=\"0.95\"/>" +
        "<GradientStop Color=\"#FFFFFFFF\" Offset=\"1\"/>" +
        "</LinearGradientBrush>";

    static void WriteIni(int blur, int tint, int radius)
    {
        Directory.CreateDirectory(NativeDir);
        int alpha = Math.Clamp(tint, 0, 160);

        // 弹层（任务栏右键菜单、托盘溢出、输入法切换……）沿用原来那种压暗的磨砂：白字在亮壁纸上也看得清
        const string commonBg = "<WindhawkBlur BlurAmount=\"18\" TintColor=\"#25323232\" TintLuminosityOpacity=\"0.7\"/>";
        const string inputBg = "<WindhawkBlur BlurAmount=\"25\" TintColor=\"#25323232\" TintLuminosityOpacity=\"0.7\"/>";
        // 任务栏本体：和桌面分组卡片同一套观感 —— 几乎不加暗色，只在模糊过的壁纸上盖一层很淡的白色薄雾
        string glassFill =
            $"<WindhawkBlur BlurAmount=\"{blur}\" TintColor=\"#{alpha:X2}FFFFFF\" TintLuminosityOpacity=\"0\" TintSaturation=\"1.05\"/>";

        var sb = new StringBuilder(4096);
        void L(string v) { sb.Append(v); sb.Append("\r\n"); }
        void Control(int index, string target, params string[] styles)
        {
            L($"controlStyles[{index}].target={target}");
            for (int j = 0; j < styles.Length; j++)
                L($"controlStyles[{index}].styles[{j}]={styles[j]}");
        }

        L("debugLog=0");
        L("xamlDiagnosticsHandling=block");
        L("clickThroughTaskbar=0");
        L("theme=");
        L("styleConstants[0]=CommonBgBrush=" + commonBg);
        L("styleConstants[1]=GlassFill=" + glassFill);
        L("styleConstants[2]=GlassRim=" + GlassRimXaml);

        // 任务栏背景：圆角玻璃卡片 + 白色细边。Margin 让卡片离屏幕左 / 右 / 下各留一点壁纸缝隙（左右各 6.7 ≈ 10 px）。
        // 上下边距是照着实际像素量出来的（150% 缩放下 1 DIP = 1.5 px）：
        //   · 顶部不留缝，否则任务栏按钮的选中底色会从卡片上沿探出来；
        //   · 底部留 1.3（≈2 px）：运行状态的小圆点贴着任务栏最底下，底边再往上抬就会挨到它，
        //     这样正好让圆点和下边框之间留出 ~4 px 的呼吸空间。
        // 注意 Margin 只挪背景卡片，不动按钮 —— 所以“内容与底边的间距”是靠边框位置调的。
        Control(0,
            "Taskbar.TaskbarFrame > Grid#RootGrid > Taskbar.TaskbarBackground > Grid",
            $"CornerRadius={radius}",
            "Background:=$GlassFill",
            "BorderThickness=1.5",
            "BorderBrush:=$GlassRim",
            "Margin=6.7,0,6.7,1.3");
        Control(1,
            "Taskbar.TaskbarFrame > Grid#RootGrid > Taskbar.TaskbarBackground > Grid > Rectangle#BackgroundFill",
            "Visibility=Collapsed");
        Control(2, "Rectangle#BackgroundStroke", "Visibility=Collapsed");
        // 任务栏图标上方的缩略图预览弹层（HoverFlyout）：
        // 这层弹层的轮廓其实是 Grid#HoverFlyoutGrid 里的 Border#HoverFlyoutBackground（自带 8 的圆角和 1px 暗色描边），
        // 而 TaskbarBackground#HoverFlyoutBackgroundControl 只是它里面的一层填充。
        // 以前把玻璃边框画在里面的 Grid 上，外层的 Border 暗边还在，就变成了「白边外面还有一圈灰边」的双层边框。
        // 现在：玻璃卡片直接画在外层 Border 上（圆角/描边和任务栏本体一致），内层 Grid 与填充全部清空。
        Control(3,
            "Taskbar.TaskbarBackground#HoverFlyoutBackgroundControl > Grid",
            "Background:=<SolidColorBrush Color=\"Transparent\"/>",
            "BorderThickness=0",
            $"CornerRadius={radius}");
        Control(4,
            "Taskbar.TaskbarBackground#HoverFlyoutBackgroundControl > Grid > Rectangle#BackgroundFill",
            "Visibility=Collapsed");
        Control(10,
            "Grid#HoverFlyoutGrid > Border#HoverFlyoutBackground",
            $"CornerRadius={radius}",
            "Background:=$GlassFill",
            "BorderThickness=1.5",
            "BorderBrush:=$GlassRim");
        // 缩略图自己的悬停/选中高亮（TaskItemThumbnailView 里的 Border#BackgroundBorder）：
        // 它默认铺满整块预览区域、只带 8 的小圆角，卡片圆角比它大时就会从四个角顶出去，
        // 顺带把白色描边也盖住（Grid 的 CornerRadius 并不会裁剪子元素，所以只能改这个高亮本身）。
        // 做法：让高亮往里收 2，圆角跟着卡片一起变，描边就能完整露出来。
        Control(11,
            "Taskbar.TaskItemThumbnailView > Grid > Border#BackgroundBorder",
            $"CornerRadius={Math.Max(0, radius - 2)}",
            "Margin=2");
        Control(5, "MenuFlyoutPresenter > Border",
            "Background:=$CommonBgBrush", "BorderThickness=0,0,0,0", "CornerRadius=14", "Padding=3,4,3,4");
        Control(6, "Border#OverflowFlyoutBackgroundBorder",
            "Background:=$CommonBgBrush", "BorderThickness=0,0,0,0", "CornerRadius=15", "Margin=-2,-2,-2,-2");
        Control(7, "Grid#ConfirmatorMainGrid",
            "Background:=$CommonBgBrush", "BorderThickness=0");
        Control(8,
            "WindowsInternal.ComposableShell.Experiences.TextInput.Common.InputSwitcher > ContentControl > ContentPresenter > Grid",
            "Background:=" + inputBg, "BorderThickness=0");
        Control(9,
            "WindowsInternal.ComposableShell.Experiences.TextInput.Common.InputSwitcher > ContentControl > ContentPresenter > Grid > Grid",
            "Background:=<SolidColorBrush Color=\"Transparent\"/>");

        string text = sb.ToString();
        string tmp = IniPath + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, IniPath, true);
    }

    // ---------------- 注入 / 远程调用 ----------------

    const uint PROCESS_ALL_ACCESS = 0x1FFFFF;
    const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000;
    const uint PAGE_READWRITE = 0x04;
    const uint WAIT_OBJECT_0 = 0, WAIT_TIMEOUT = 258;
    const uint TH32CS_SNAPMODULE = 0x8, TH32CS_SNAPMODULE32 = 0x10;

    static bool InjectStub(int pid)
    {
        if (!File.Exists(StubPath) || !File.Exists(ModPath) ||
            !File.Exists(Path.Combine(NativeDir, "libc++.whl")) ||
            !File.Exists(Path.Combine(NativeDir, "libunwind.whl")))
        {
            Log("native files missing in " + NativeDir);
            return false;
        }

        if (TryFindRemoteModule(pid, StubFileName, out _, out string path))
        {
            if (!string.Equals(path, StubPath, StringComparison.OrdinalIgnoreCase))
            {
                // 真正的 Windhawk 引擎还在 explorer 里：同名 DLL 不能同时加载
                Log("conflict: another windhawk.dll is loaded in explorer: " + path);
                return false;
            }
            return true;
        }

        IntPtr h = OpenProcess(PROCESS_ALL_ACCESS, false, pid);
        if (h == IntPtr.Zero)
        {
            Log($"OpenProcess({pid}) failed: {Marshal.GetLastWin32Error()}");
            return false;
        }
        IntPtr mem = IntPtr.Zero;
        try
        {
            byte[] bytes = Encoding.Unicode.GetBytes(StubPath + "\0");
            mem = VirtualAllocEx(h, IntPtr.Zero, (nuint)bytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) { Log("VirtualAllocEx failed: " + Marshal.GetLastWin32Error()); return false; }
            if (!WriteProcessMemory(h, mem, bytes, (nuint)bytes.Length, out _)) { Log("WriteProcessMemory failed"); return false; }

            IntPtr loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            IntPtr th = CreateRemoteThread(h, IntPtr.Zero, 0, loadLibrary, mem, 0, out _);
            if (th == IntPtr.Zero) { Log("CreateRemoteThread(LoadLibraryW) failed: " + Marshal.GetLastWin32Error()); return false; }
            try
            {
                uint wait = WaitForSingleObject(th, 15000);
                GetExitCodeThread(th, out uint code);
                if (wait != WAIT_OBJECT_0)
                {
                    Log("LoadLibraryW remote call timed out");
                    mem = IntPtr.Zero; // 故意保留这块远程内存：远程线程可能还在读路径
                    return false;
                }
                Log($"loaded host stub in explorer {pid} (result 0x{code:X})");
                return TryFindRemoteModule(pid, StubFileName, out _, out string loadedPath) &&
                       string.Equals(loadedPath, StubPath, StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseHandle(th); }
        }
        finally
        {
            if (mem != IntPtr.Zero) VirtualFreeEx(h, mem, 0, MEM_RELEASE);
            CloseHandle(h);
        }
    }

    static bool InvokeRemote(int pid, string exportName, int timeoutMs)
    {
        IntPtr local = LoadLibraryW(StubPath);
        if (local == IntPtr.Zero)
        {
            Log($"local LoadLibraryW failed: {Marshal.GetLastWin32Error()}");
            return false;
        }
        try
        {
            IntPtr localFn = GetProcAddress(local, exportName);
            if (localFn == IntPtr.Zero) { Log("export not found: " + exportName); return false; }
            if (!TryFindRemoteModule(pid, StubFileName, out IntPtr remoteBase, out string path)) return false;
            if (!string.Equals(path, StubPath, StringComparison.OrdinalIgnoreCase)) return false;

            long rva = localFn.ToInt64() - local.ToInt64();
            IntPtr remoteFn = new(remoteBase.ToInt64() + rva);

            IntPtr h = OpenProcess(PROCESS_ALL_ACCESS, false, pid);
            if (h == IntPtr.Zero) { Log($"OpenProcess({pid}) failed: {Marshal.GetLastWin32Error()}"); return false; }
            try
            {
                IntPtr th = CreateRemoteThread(h, IntPtr.Zero, 0, remoteFn, IntPtr.Zero, 0, out _);
                if (th == IntPtr.Zero) { Log($"CreateRemoteThread({exportName}) failed: {Marshal.GetLastWin32Error()}"); return false; }
                try
                {
                    uint wait = WaitForSingleObject(th, (uint)timeoutMs);
                    GetExitCodeThread(th, out uint code);
                    if (wait != WAIT_OBJECT_0) { Log($"{exportName} timed out"); return false; }
                    if (code != 1) Log($"{exportName} returned {code}");
                    return code == 1;
                }
                finally { CloseHandle(th); }
            }
            finally { CloseHandle(h); }
        }
        finally { FreeLibrary(local); }
    }

    static bool StopInExplorer(int pid)
    {
        if (!IsProcessAlive(pid)) return true;
        if (!TryFindRemoteModule(pid, StubFileName, out _, out string path)) return true;
        if (!string.Equals(path, StubPath, StringComparison.OrdinalIgnoreCase)) return true;
        return InvokeRemote(pid, "LiuliTaskbar_Stop", 15000);
    }

    static int FindShellPid()
    {
        IntPtr shell = GetShellWindow();
        if (shell != IntPtr.Zero)
        {
            GetWindowThreadProcessId(shell, out uint pid);
            if (pid != 0) return (int)pid;
        }
        IntPtr tray = FindWindowW("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero)
        {
            GetWindowThreadProcessId(tray, out uint pid);
            if (pid != 0) return (int)pid;
        }
        return 0;
    }

    static bool TaskbarWindowBelongsTo(int pid)
    {
        IntPtr tray = FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;
        GetWindowThreadProcessId(tray, out uint owner);
        return owner == (uint)pid;
    }

    static double ProcessUptimeSeconds(int pid)
    {
        try { return (DateTime.Now - Process.GetProcessById(pid).StartTime).TotalSeconds; }
        catch { return 60; }
    }

    static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    static bool TryFindRemoteModule(int pid, string moduleName, out IntPtr baseAddress, out string imagePath)
    {
        baseAddress = IntPtr.Zero;
        imagePath = "";
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;
        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref me)) return false;
            do
            {
                if (string.Equals(me.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                {
                    baseAddress = me.modBaseAddr;
                    imagePath = me.szExePath ?? "";
                    return true;
                }
            } while (Module32NextW(snap, ref me));
            return false;
        }
        finally { CloseHandle(snap); }
    }

    static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            File.AppendAllText(Path.Combine(Paths.DataDir, "taskbar.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    // ---------------- P/Invoke ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, nuint size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, nuint size, out nuint written);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateRemoteThread(IntPtr h, IntPtr attrs, nuint stack, IntPtr start, IntPtr param, uint flags, out uint tid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeThread(IntPtr h, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeLibrary(IntPtr mod);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W me);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W me);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
}
