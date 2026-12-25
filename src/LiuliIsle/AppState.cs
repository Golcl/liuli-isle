using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LiuliIsle;

public static class WallpaperRenderer
{
    public static ImageSource? Load(string? path)
    {
        try
        {
            string? file = path;
            if (file == null || !File.Exists(file))
                file = Path.Combine(Paths.AssetsDir, "wallpaper.jpg");
            if (!File.Exists(file)) return null;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(file);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按窗口 DIP 坐标渲染壁纸（可带模糊与暗角），用于窗口背景与卡片毛玻璃取样。</summary>
    public static BitmapSource? Render(ImageSource? src, double width, double height,
        double blur, double dpiScale, bool vignette = true, Color? overlay = null)
    {
        if (src == null || width < 2 || height < 2) return null;
        width = Math.Max(2, width);
        height = Math.Max(2, height);
        dpiScale = Math.Clamp(dpiScale, 0.5, 4.0);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var full = new Rect(0, 0, width, height);
            dc.DrawRectangle(Brushes.Black, null, full);

            double iw = src.Width, ih = src.Height;
            if (iw > 0 && ih > 0)
            {
                double scale = Math.Max(width / iw, height / ih);
                double dw = iw * scale, dh = ih * scale;
                dc.DrawImage(src, new Rect((width - dw) / 2, (height - dh) / 2, dw, dh));
            }

            if (vignette)
            {
                var vig = new RadialGradientBrush
                {
                    Center = new Point(0.5, 0.4),
                    GradientOrigin = new Point(0.5, 0.4),
                    RadiusX = 1.2,
                    RadiusY = 0.9,
                };
                vig.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
                vig.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.4));
                vig.GradientStops.Add(new GradientStop(Color.FromArgb(72, 0, 0, 0), 1));
                vig.Freeze();
                dc.DrawRectangle(vig, null, full);
            }

            if (overlay != null)
            {
                var brush = new SolidColorBrush(overlay.Value);
                brush.Freeze();
                dc.DrawRectangle(brush, null, full);
            }
        }

        int pw = (int)Math.Round(width * dpiScale);
        int ph = (int)Math.Round(height * dpiScale);
        var baseRtb = new RenderTargetBitmap(pw, ph, 96 * dpiScale, 96 * dpiScale, PixelFormats.Pbgra32);
        baseRtb.Render(visual);
        baseRtb.Freeze();

        if (blur <= 0.1) return baseRtb;

        var image = new Image
        {
            Source = baseRtb,
            Stretch = Stretch.Fill,
            Width = width,
            Height = height,
            Effect = new BlurEffect
            {
                Radius = blur,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Quality,
            },
        };
        image.Measure(new Size(width, height));
        image.Arrange(new Rect(0, 0, width, height));

        var blurred = new RenderTargetBitmap(pw, ph, 96 * dpiScale, 96 * dpiScale, PixelFormats.Pbgra32);
        blurred.Render(image);
        blurred.Freeze();
        image.Source = null;
        image.Effect = null;
        return blurred;
    }
}

public delegate void ChangedHandler(object? source, EventArgs e);

public static class AppState
{
    public static LiuliData Data { get; private set; } = new();
    public static ImageSource? WallpaperImage { get; private set; }

    /// <summary>分组结构 / 名称 / 条目变化。source 为发起变更的窗口，发起方通常跳过重绘。</summary>
    public static event ChangedHandler? GroupsChanged;
    /// <summary>外观设置变化。</summary>
    public static event ChangedHandler? StyleChanged;

    static DispatcherTimer? _saveTimer;

    public static void Init()
    {
        Data = Store.Load();
        // 每次启动都解析当前系统壁纸，避免使用历史缓存路径
        WallpaperImage = WallpaperRenderer.Load(Wallpaper.CurrentPath());
        AutoStart.Apply(Data.Settings.AutoStart);
        // 旧版本可能隐藏过系统桌面图标：不再接管桌面，启动时恢复
        DesktopIcons.RestoreStale();
        // 还在分组里的桌面图标：从系统桌面上隐藏掉（上次异常退出残留的记录也在这里对账 / 还原）
        DesktopIconHider.Sync(Data);
        // 首次运行/桌面新增项目合并后立即落盘
        Store.Save(Data);
    }

    public static void NotifyGroups(object? source = null)
    {
        // 分组内容变了：同步桌面图标的显示 / 隐藏（移入 → 桌面不再显示；移出 → 恢复）
        DesktopIconHider.Sync(Data);
        SaveSoon();
        GroupsChanged?.Invoke(source, EventArgs.Empty);
    }

    public static void NotifyStyle(object? source = null)
    {
        SaveSoon();
        StyleChanged?.Invoke(source, EventArgs.Empty);
    }

    /// <summary>按给定顺序重排分组（拖拽结束后调用）。</summary>
    public static void ApplyGroupOrder(IReadOnlyList<LiuliGroup> ordered, object? source)
    {
        Data.Groups.Clear();
        foreach (var g in ordered) Data.Groups.Add(g);
        NotifyGroups(source);
    }

    public static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer!.Stop();
                Store.Save(Data);
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public static void SaveNow()
    {
        _saveTimer?.Stop();
        Store.Save(Data);
    }
}
