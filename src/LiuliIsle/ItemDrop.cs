using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace LiuliIsle;

/// <summary>把项目加入分组的公共逻辑（从桌面拖入、从文件对话框添加）。</summary>
public static class GroupAdd
{
    public static LiuliItem FromPath(string path)
    {
        bool isDir = Directory.Exists(path);
        string name = Path.GetFileName(path);
        if (name.Length == 0) name = path;
        if (!isDir && name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);
        return new LiuliItem { Name = name, Path = path, Kind = isDir ? "folder" : "file" };
    }

    /// <summary>按路径去重后把项目追加到分组，返回新加入的项目。</summary>
    public static List<LiuliItem> Add(LiuliGroup group, IEnumerable<LiuliItem> items)
    {
        var seen = new HashSet<string>(group.Items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        var added = new List<LiuliItem>();
        foreach (var it in items)
        {
            if (string.IsNullOrWhiteSpace(it.Path) || !seen.Add(it.Path)) continue;
            group.Items.Add(it);
            added.Add(it);
        }
        return added;
    }

    /// <summary>弹出系统文件选择框，返回选中的项目（默认定位到桌面）。</summary>
    public static List<LiuliItem> PickFiles(Window? owner = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要加入分组的项目",
            Multiselect = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Filter = "所有文件 (*.*)|*.*",
        };
        bool? ok = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
        if (ok != true) return new List<LiuliItem>();
        return dlg.FileNames.Select(FromPath).ToList();
    }
}

/// <summary>读取系统拖放数据（从真实桌面 / 资源管理器拖来的图标或文件）。</summary>
public static class ShellDrop
{
    public static bool CanAccept(IDataObject data)
    {
        try
        {
            return data.GetDataPresent("Shell IDList Array")
                || data.GetDataPresent(DataFormats.FileDrop)
                || data.GetDataPresent("FileNameW")
                || data.GetDataPresent("FileName");
        }
        catch
        {
            return false;
        }
    }

    public static List<LiuliItem> Read(IDataObject data)
    {
        var result = new List<LiuliItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) Shell IDList：来自桌面/资源管理器的原生拖拽，含此电脑、回收站等虚拟项
        try
        {
            object? obj = data.GetData("Shell IDList Array");
            byte[]? bytes = obj switch
            {
                MemoryStream ms => ms.ToArray(),
                byte[] b => b,
                _ => null,
            };
            if (bytes != null)
            {
                foreach (var it in ShellDesktop.FromShellIDList(bytes))
                {
                    if (string.IsNullOrWhiteSpace(it.Path) || !seen.Add(it.Path)) continue;
                    result.Add(it);
                }
            }
        }
        catch { }

        // 2) 文件路径列表：普通文件 / 文件夹 / 快捷方式
        try
        {
            string[]? paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null && data.GetDataPresent("FileNameW"))
                paths = data.GetData("FileNameW") as string[];
            if (paths == null && data.GetDataPresent("FileName"))
                paths = data.GetData("FileName") as string[];
            if (paths != null)
            {
                foreach (var path in paths)
                {
                    if (string.IsNullOrWhiteSpace(path) || !seen.Add(path)) continue;
                    result.Add(GroupAdd.FromPath(path));
                }
            }
        }
        catch { }

        return result;
    }
}

