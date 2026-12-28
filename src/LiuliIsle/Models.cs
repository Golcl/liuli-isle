using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace LiuliIsle;

public abstract class Obs : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class LiuliItem : Obs
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }

    private string _path = "";
    public string Path { get => _path; set => Set(ref _path, value); }

    // app | file | folder
    private string _kind = "file";
    public string Kind { get => _kind; set => Set(ref _kind, value); }

    [JsonIgnore]
    public ImageSource? Icon { get; set; }

    // 独立摆放在桌面上的位置（null 表示在某个分组里）
    private double? _deskX;
    public double? DeskX { get => _deskX; set => Set(ref _deskX, value); }

    private double? _deskY;
    public double? DeskY { get => _deskY; set => Set(ref _deskY, value); }
}

public class LiuliGroup : Obs
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    // group = 图标分组；clock = 时间卡片；calendar = 日历卡片。预留后续天气等卡片类型扩展。
    private string _cardType = "group";
    public string CardType { get => _cardType; set => Set(ref _cardType, value); }

    private string _name = "新建分组";
    public string Name { get => _name; set => Set(ref _name, value); }

    public ObservableCollection<LiuliItem> Items { get; set; } = new();

    private bool _clockUse24Hour = true;
    public bool ClockUse24Hour { get => _clockUse24Hour; set => Set(ref _clockUse24Hour, value); }

    private bool _clockShowSeconds = true;
    public bool ClockShowSeconds { get => _clockShowSeconds; set => Set(ref _clockShowSeconds, value); }

    // 日历卡片正在浏览的年月（null 表示跟随现实当前年月）与是否显示相邻月份补位日期
    private int? _calendarYear;
    public int? CalendarYear { get => _calendarYear; set => Set(ref _calendarYear, value); }

    private int? _calendarMonth;
    public int? CalendarMonth { get => _calendarMonth; set => Set(ref _calendarMonth, value); }

    private bool _calendarShowAdjacentDays = true;
    public bool CalendarShowAdjacentDays { get => _calendarShowAdjacentDays; set => Set(ref _calendarShowAdjacentDays, value); }

    // 桌面层上的摆放位置（null 表示使用默认槽位，例如从未拖动过）
    private double? _deskX;
    public double? DeskX { get => _deskX; set => Set(ref _deskX, value); }

    private double? _deskY;
    public double? DeskY { get => _deskY; set => Set(ref _deskY, value); }

    // 桌面卡片尺寸（null 表示默认宽度 224 / 高度随内容自适应）；拖卡片边框调整后保存
    private double? _deskW;
    public double? DeskW { get => _deskW; set => Set(ref _deskW, value); }

    private double? _deskH;
    public double? DeskH { get => _deskH; set => Set(ref _deskH, value); }
}

public class LiuliSettings : Obs
{
    // 0 默认(实色) 1 透明(内部完全不画，真实桌面直接透出) 2 毛玻璃(截屏模糊)
    private int _cardBg = 1;
    public int CardBg { get => _cardBg; set => Set(ref _cardBg, value); }

    private double _cardOpacity = 1;   // 1..95 (%) 白雾浓度，1 ≈ 全透明
    public double CardOpacity { get => _cardOpacity; set => Set(ref _cardOpacity, value); }

    private double _cardBlur = 6;      // 0..20
    public double CardBlur { get => _cardBlur; set => Set(ref _cardBlur, value); }

    // 边缘折射（液态玻璃透镜）：默认 0 = 关闭，卡片就是干净的半透明毛玻璃。
    // 想要 iOS 那种边缘弯折时才往上调。
    private double _edgeRefract = 0;    // 0..100，0 = 纯毛玻璃
    private int _glassRate = 120;     // 实时玻璃的截屏间隔（毫秒）
    public double EdgeRefract { get => _edgeRefract; set => Set(ref _edgeRefract, value); }
    public int GlassRate { get => _glassRate; set => Set(ref _glassRate, value); }

    // 上次打开管理器时停在哪一页：0 分组 1 外观 2 通用 3 卡片（保留旧编号兼容已有配置）
    private int _managerTab = 0;
    public int ManagerTab { get => _managerTab; set => Set(ref _managerTab, value); }

    private double _cardRadius = 18;   // 4..48
    public double CardRadius { get => _cardRadius; set => Set(ref _cardRadius, value); }

    private double _cardShadow = 50;   // 0..100
    public double CardShadow { get => _cardShadow; set => Set(ref _cardShadow, value); }

    private bool _plusCard = true;
    public bool PlusCard { get => _plusCard; set => Set(ref _plusCard, value); }

    private bool _cardSnapGuides = true;
    public bool CardSnapGuides { get => _cardSnapGuides; set => Set(ref _cardSnapGuides, value); }

    // 时间卡片全局显示偏好：关闭卡片后再次开启时仍沿用上次格式
    private bool _clockUse24Hour = true;
    public bool ClockUse24Hour { get => _clockUse24Hour; set => Set(ref _clockUse24Hour, value); }

    private bool _clockShowSeconds = true;
    public bool ClockShowSeconds { get => _clockShowSeconds; set => Set(ref _clockShowSeconds, value); }

    // 日历卡片全局显示偏好：关闭卡片后再次开启时仍沿用
    private bool _calendarShowAdjacentDays = true;
    public bool CalendarShowAdjacentDays { get => _calendarShowAdjacentDays; set => Set(ref _calendarShowAdjacentDays, value); }

    // 「新建分组」卡在管理器里的位置（0 起，按所有卡片排；-1 = 默认放最后）
    private int _plusCardSlot = -1;
    public int PlusCardSlot { get => _plusCardSlot; set => Set(ref _plusCardSlot, value); }

    // 桌面上「新建分组」卡的位置（null = 没拖过，自动排在默认槽位）
    private double? _plusDeskX;
    public double? PlusDeskX { get => _plusDeskX; set => Set(ref _plusDeskX, value); }

    private double? _plusDeskY;
    public double? PlusDeskY { get => _plusDeskY; set => Set(ref _plusDeskY, value); }

    private bool _showSearch = true;
    public bool ShowSearch { get => _showSearch; set => Set(ref _showSearch, value); }

    private bool _singleOpen = true;
    public bool SingleOpen { get => _singleOpen; set => Set(ref _singleOpen, value); }

    private bool _autoStart = false;
    public bool AutoStart { get => _autoStart; set => Set(ref _autoStart, value); }

    // 启动后后台自动检查 GitHub Release 新版本（发现新版本时弹窗提醒）
    private bool _autoCheckUpdate = true;
    public bool AutoCheckUpdate { get => _autoCheckUpdate; set => Set(ref _autoCheckUpdate, value); }

    // ---------------- 任务栏半透明模糊 ----------------
    // 直接内置到 LiuliIsle：启动时应用到 explorer 的任务栏，退出时还原系统原生样式。
    private bool _taskbarGlass = true;
    public bool TaskbarGlass { get => _taskbarGlass; set => Set(ref _taskbarGlass, value); }

    private double _taskbarBlur = 8;    // 0..40，模块的 BlurAmount（8 左右和桌面分组卡片的模糊度最接近）
    public double TaskbarBlur { get => _taskbarBlur; set => Set(ref _taskbarBlur, value); }

    private double _taskbarTint = 16;   // 0..160，玻璃上那层白色薄雾的 alpha（16 ≈ 6%，和分组卡片的薄雾一样淡）
    public double TaskbarTint { get => _taskbarTint; set => Set(ref _taskbarTint, value); }

    private double _taskbarRadius = 18; // 0..40，任务栏玻璃卡片的圆角（DIP；超过任务栏一半高度就是胶囊形）
    public double TaskbarRadius { get => _taskbarRadius; set => Set(ref _taskbarRadius, value); }
}

public class LiuliData
{
    public int Version { get; set; } = 1;
    public ObservableCollection<LiuliGroup> Groups { get; set; } = new();
    /// <summary>直接摆在桌面上的独立图标（不属于任何分组）。</summary>
    public List<LiuliItem> FreeItems { get; set; } = new();
    public LiuliSettings Settings { get; set; } = new();
    public string? WallpaperPath { get; set; }
    public List<string> IgnoredPaths { get; set; } = new();
    /// <summary>被程序临时隐藏的桌面图标记录（放进分组的项目），用于移出分组 / 退出时原样恢复。</summary>
    public List<HiddenIconRecord> HiddenIcons { get; set; } = new();
}

/// <summary>一条“被我们藏起来的桌面图标”记录。</summary>
public class HiddenIconRecord
{
    /// <summary>桌面上的原始路径（文件/文件夹的完整路径），或虚拟图标的 "::{CLSID}"。</summary>
    public string Path { get; set; } = "";
    /// <summary>attr = 改了文件属性（隐藏 + 系统）；reg = 写了 Explorer 的 HideDesktopIcons 开关（此电脑/回收站等虚拟图标）。</summary>
    public string Kind { get; set; } = "attr";
    /// <summary>attr：隐藏前的原始文件属性；reg：注册表值原值（-1 表示原本没有这个值）。</summary>
    public int Orig { get; set; }
    /// <summary>隐藏前它在桌面上的格子位置（IFolderView 坐标）；-1 表示没记录到（比如本来就不在桌面上）。</summary>
    public int PosX { get; set; } = -1;
    public int PosY { get; set; } = -1;
}

public enum CardMode
{
    Solid = 0,
    Clear = 1,
    Frosted = 2,
}
