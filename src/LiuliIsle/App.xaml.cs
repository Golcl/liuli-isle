using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace LiuliIsle;

public partial class App : Application
{
    static Forms.NotifyIcon? _tray;
    public static SettingsWindow? Manager { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 提权小助手：带 --elevate-hide 参数启动的实例只负责给公共桌面图标授权并隐藏，做完立即退出，不显示任何界面
        if (DesktopElevation.TryRunJob(e.Args))
        {
            Shutdown();
            return;
        }

        // 通知正在运行的实例正常退出：LiuliIsle.exe --exit（会把桌面图标还原后再退出）
        if (e.Args.Contains("--exit"))
        {
            SignalRunningInstanceToExit();
            Shutdown();
            return;
        }

        // 卸载：LiuliIsle.exe --uninstall [--quiet]（由 Windows「安装的应用」调用）
        if (e.Args.Contains("--uninstall"))
        {
            UninstallRegistration.RunUninstall(e.Args.Contains("--quiet"));
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "琉璃岛 · 出错了", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        AppState.Init();
        UninstallRegistration.EnsureRegistered();
        UpdateService.StartAutoCheck();
        // 内置任务栏半透明模糊：后台线程负责注入 / 跟随 explorer 重启，不阻塞启动
        TaskbarGlass.Apply(AppState.Data.Settings);

        var desktop = new DesktopWindow();
        desktop.Show();

        Manager = new SettingsWindow();
        // 窗口一旦真的被关掉（不是隐藏）就把引用清掉，下次「打开桌面管理器」重新建一个，
        // 否则会对已关闭的 Window 调 Show() → “关闭窗口后，无法设置可见性…”
        Manager.Closed += (_, _) => Manager = null;
        if (e.Args.Contains("--manager")) Manager.Show();

        // --shot <png>：把管理器整窗渲染成 PNG（验证 UI 用，不受遮挡 / 外部抓屏 DPI 影响）
        if (e.Args.Contains("--maximized"))
            Manager.ContentRendered += (_, _) => Manager.MaximizeToWorkArea();

        int si = Array.IndexOf(e.Args, "--shot");
        if (si >= 0 && si + 1 < e.Args.Length) ScheduleShot(Manager, e.Args[si + 1]);

        CreateTray();
        ListenForExitSignal();

        SessionEnding += (_, _) =>
        {
            TaskbarGlass.Shutdown();
            DesktopIconHider.RestoreAll(AppState.Data);
            DesktopIcons.Restore();
            AppState.SaveNow();
        };
    }

    // ---------------- 单实例退出信号 ----------------

    const string ExitSignalName = @"Local\LiuliIsle.Exit";
    static EventWaitHandle? _exitSignal;

    /// <summary>监听退出信号（LiuliIsle.exe --exit）：收到后在 UI 线程执行正常的退出流程。</summary>
    static void ListenForExitSignal()
    {
        try
        {
            _exitSignal = new EventWaitHandle(false, EventResetMode.ManualReset, ExitSignalName);
            var thread = new Thread(() =>
            {
                try
                {
                    _exitSignal.WaitOne();
                    Current?.Dispatcher.BeginInvoke(new Action(ExitApp));
                }
                catch { }
            }) { IsBackground = true };
            thread.Start();
        }
        catch { }
    }

    internal static void SignalRunningInstanceToExit()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ExitSignalName, out var handle))
            {
                using (handle) handle.Set();
            }
        }
        catch { }
    }

    static void CreateTray()
    {
        var icon = CreateTrayIcon();
        _tray = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "琉璃岛",
            Visible = true,
        };
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenManager();
            else if (e.Button == Forms.MouseButtons.Right) ShowTrayMenu();
        };
    }

    static void ShowTrayMenu() => TrayMenu.Toggle(new TrayMenuItem[]
    {
        new() { Glyph = "\uE713", Label = "打开桌面管理器", Action = OpenManager },
        new()
        {
            Glyph = "\uE72C",
            Label = "检查更新",
            Badge = UpdateService.Latest != null ? "可更新" : (UpdateService.IsChecking ? "…" : null),
            SubLabel = UpdateService.Latest != null ? $"发现新版本 v{UpdateService.Latest.VersionText}"
                     : UpdateService.IsChecking ? "正在检查更新…" : null,
            Action = UpdateService.CheckFromUser,
        },
        TrayMenuItem.Sep(),
        new() { Glyph = "\uE7E8", Label = "退出琉璃岛", Action = ExitApp },
    });

    static Icon CreateTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new System.Drawing.Point(0, 0), new System.Drawing.Point(32, 32),
                Color.FromArgb(0x62, 0xC8, 0xFF), Color.FromArgb(0x0A, 0x6B, 0xFF));
            void Dot(int x, int y)
            {
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddEllipse(x, y, 13, 13);
                g.FillPath(brush, path);
            }
            Dot(1, 1);
            Dot(17, 1);
            Dot(1, 17);
            Dot(17, 17);
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            Native.DestroyIcon(handle);
        }
    }

    static void ScheduleShot(SettingsWindow w, string path)
    {
        void Grab()
        {
            try
            {
                var root = (System.Windows.FrameworkElement)w.Content;
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
                int pw = Math.Max(1, (int)Math.Round(root.ActualWidth * dpi.PixelsPerDip));
                int ph = Math.Max(1, (int)Math.Round(root.ActualHeight * dpi.PixelsPerDip));
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    pw, ph, 96 * dpi.PixelsPerDip, 96 * dpi.PixelsPerDip,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var stream = System.IO.File.Create(path);
                enc.Save(stream);
            }
            catch { }
        }
        w.ContentRendered += (_, _) =>
            w.Dispatcher.BeginInvoke(new Action(Grab), System.Windows.Threading.DispatcherPriority.Loaded);
        // 首帧之后预览还会补一版，稍后再抓一次覆盖掉
        w.Dispatcher.BeginInvoke(new Action(() =>
        {
            System.Threading.Tasks.Task.Delay(1500).ContinueWith(_ =>
                w.Dispatcher.BeginInvoke(new Action(Grab)));
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    public static void OpenManager()
    {
        Manager ??= new SettingsWindow();
        if (!Manager.IsVisible) Manager.Show();
        if (Manager.WindowState == WindowState.Minimized) Manager.WindowState = WindowState.Normal;
        Manager.Activate();
    }

    public static void ExitApp()
    {
        UpdateService.StopAutoCheck();
        // 退出前把任务栏和桌面图标都还原成系统原生状态（先还原、再落盘，下次启动会重新隐藏）
        TaskbarGlass.Shutdown();
        DesktopIconHider.RestoreAll(AppState.Data);
        AppState.SaveNow();
        DesktopIcons.Restore();
        Manager?.ForceClose();
        Manager = null;
        _tray?.Dispose();
        _tray = null;
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        UpdateService.StopAutoCheck();
        TaskbarGlass.Shutdown();
        DesktopIconHider.RestoreAll(AppState.Data);
        DesktopIcons.Restore();
        _tray?.Dispose();
        _tray = null;
        base.OnExit(e);
    }
}
