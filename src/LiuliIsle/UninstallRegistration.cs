using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace LiuliIsle;

/// <summary>
/// 让绿色版也能出现在 Windows「设置 → 应用 → 安装的应用」里，并支持从那里直接卸载。
/// 运行主程序时自动在 HKCU\...\Uninstall\LiuliIsle 写入卸载信息（无需管理员权限）。
/// 卸载参数：--uninstall [--quiet]
/// </summary>
public static class UninstallRegistration
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LiuliIsle";
    const string ShortcutName = "琉璃岛.lnk";

    public static void EnsureRegistered()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;

            string dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
            // Inno Setup 安装版：由安装器自己的 _is1 卸载项负责，避免出现两条「琉璃岛」
            if (File.Exists(Path.Combine(dir, "unins000.exe")))
            {
                try { Registry.CurrentUser.DeleteSubKey(UninstallKey, throwOnMissingSubKey: false); } catch { }
                return;
            }

            var v = Assembly.GetExecutingAssembly().GetName().Version;
            string version = v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.3.2";

            int sizeKb = 0;
            try
            {
                long bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                sizeKb = (int)Math.Clamp(bytes / 1024, 1, int.MaxValue);
            }
            catch { }

            using var key = Registry.CurrentUser.CreateSubKey(UninstallKey, writable: true);
            if (key == null) return;
            key.SetValue("DisplayName", "琉璃岛", RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", "琉璃岛", RegistryValueKind.String);
            key.SetValue("DisplayIcon", $"{exe},0", RegistryValueKind.String);
            key.SetValue("InstallLocation", dir, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            EnsureStartMenuShortcut(exe, dir);
        }
        catch { }
    }

    static void EnsureStartMenuShortcut(string exe, string dir)
    {
        try
        {
            string lnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs", ShortcutName);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = exe;
            sc.Arguments = "";
            sc.WorkingDirectory = dir;
            sc.IconLocation = $"{exe},0";
            sc.Description = "琉璃岛";
            sc.Save();
        }
        catch { }
    }

    public static void RunUninstall(bool quiet)
    {
        try
        {
            if (!quiet)
            {
                var r = MessageBox.Show(
                    "确定要卸载琉璃岛吗？\n\n会自动还原任务栏和桌面图标、退出正在运行的琉璃岛，并删除程序所在目录（桌面上的软件本身不受影响）。",
                    "卸载琉璃岛",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }

            // 先通知正在运行的实例走正常退出流程：还原任务栏毛玻璃、恢复桌面图标并保存配置
            App.SignalRunningInstanceToExit();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                var others = OtherInstances();
                if (others.Count == 0) break;
                foreach (var p in others) p.Dispose();
                Thread.Sleep(300);
            }

            var left = OtherInstances();
            if (left.Count > 0)
            {
                foreach (var p in left) p.Dispose();
                MessageBox.Show("还有其他琉璃岛进程没有退出，已取消卸载以免文件损坏。请稍后再试。", "卸载琉璃岛",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try { AutoStart.Apply(false); } catch { }
            try { Registry.CurrentUser.DeleteSubKey(UninstallKey, throwOnMissingSubKey: false); } catch { }
            try
            {
                string lnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Start Menu", "Programs", ShortcutName);
                if (File.Exists(lnk)) File.Delete(lnk);
            }
            catch { }

            ScheduleDeleteInstallDir();
        }
        catch (Exception ex)
        {
            MessageBox.Show("卸载过程中出错：" + ex.Message, "卸载琉璃岛", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static List<Process> OtherInstances()
        => Process.GetProcessesByName("LiuliIsle").Where(p => p.Id != Environment.ProcessId).ToList();

    static void ScheduleDeleteInstallDir()
    {
        string dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        // 防误删保护：不删磁盘根目录、源码仓库目录，或不是琉璃岛程序目录的路径
        if (dir.Length < 4) return;
        if (File.Exists(Path.Combine(dir, "LiuliIsle.sln"))) return;
        if (!File.Exists(Path.Combine(dir, "LiuliIsle.exe"))) return;

        string escaped = dir.Replace("'", "''");
        string script =
            $"Start-Sleep -Milliseconds 1800; " +
            $"if (Test-Path -LiteralPath '{escaped}') {{ Remove-Item -LiteralPath '{escaped}' -Recurse -Force -ErrorAction SilentlyContinue }}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -WindowStyle Hidden -EncodedCommand {encoded}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}
