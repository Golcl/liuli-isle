using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LiuliIsle;

/// <summary>隐藏/恢复桌面图标（等价于桌面右键「显示桌面图标」开关）。</summary>
public static class DesktopIcons
{
    const int WM_COMMAND = 0x0111;
    const int CMD_TOGGLE_ICONS = 0x7402;

    static bool _hiddenByUs;

    static string MarkerPath => Path.Combine(Paths.DataDir, "icons-hidden.marker");

    public static bool IsHidden()
    {
        try
        {
            var v = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                "HideIcons", 0);
            return Convert.ToInt32(v) == 1;
        }
        catch
        {
            return false;
        }
    }

    public static void HideIfVisible()
    {
        if (IsHidden())
        {
            // 上次实例（含异常退出）留下的隐藏状态，继续由我们负责恢复
            _hiddenByUs = File.Exists(MarkerPath);
            return;
        }

        if (!Toggle()) return;
        if (!IsHidden()) return;
        _hiddenByUs = true;
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            File.WriteAllText(MarkerPath, "1");
        }
        catch { }
    }

    /// <summary>
    /// 旧版本启动时会隐藏系统桌面图标；现在不再隐藏桌面，启动时把残留的隐藏状态恢复回来。
    /// </summary>
    public static void RestoreStale()
    {
        try
        {
            if (!File.Exists(MarkerPath)) return;
            if (IsHidden()) Toggle();
            File.Delete(MarkerPath);
        }
        catch { }
        _hiddenByUs = false;
    }

    public static void Restore()
    {
        if (!_hiddenByUs) return;
        if (IsHidden()) Toggle();
        _hiddenByUs = false;
        try
        {
            if (File.Exists(MarkerPath)) File.Delete(MarkerPath);
        }
        catch { }
    }

    static bool Toggle()
    {
        var defView = FindDefView();
        if (defView == IntPtr.Zero) return false;
        Native.SendMessage(defView, WM_COMMAND, (IntPtr)CMD_TOGGLE_ICONS, IntPtr.Zero);
        return true;
    }

    internal static IntPtr FindDefView()
    {
        var shell = Native.GetShellWindow();
        if (shell != IntPtr.Zero)
        {
            var direct = Native.FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (direct != IntPtr.Zero) return direct;
        }

        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((hwnd, _) =>
        {
            var dv = Native.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv == IntPtr.Zero) return true;
            found = dv;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
