# 琉璃岛 · LiuliIsle

> 把桌面图标收进一块块「琉璃」卡片里的 Windows 桌面整理工具，内置时间 / 农历日历卡片与自动更新。

琉璃岛把散落在桌面上的图标按组收进毛玻璃卡片，桌面从此干净清爽。卡片支持拖动、排序，圆角 / 模糊 / 阴影 / 液态玻璃折射等外观实时可调；除了图标分组，还提供独立显示在桌面上的**时间卡片**与**农历日历卡片**，并内置了 Windows 11 任务栏毛玻璃（无需安装 Windhawk）和新版本一键更新。

![desktop](docs/screenshots/desktop.jpg)

## 下载安装

### [➜ 点击打开下载页面](https://golcl.github.io/liuli-isle/)

下载页面：<https://golcl.github.io/liuli-isle/>

也可以直接下载最新版安装包：[LiuliIsle-Setup-0.3.7.exe](https://github.com/Golcl/liuli-isle/releases/download/v0.3.7/LiuliIsle-Setup-0.3.7.exe)（已自带 .NET 运行时，无需另装），历史版本和免安装 zip 见 [Releases](https://github.com/Golcl/liuli-isle/releases)。

1. 下载并双击运行 `LiuliIsle-Setup-0.3.7.exe` 安装包，按提示选择安装位置并安装
2. 安装完成后会自动启动琉璃岛（也可从开始菜单点击「琉璃岛」），程序常驻托盘（图标默认在托盘折叠区）
3. 单击托盘图标（或托盘右键 →「桌面管理器」）打开管理器开始分组；卸载可直接在 Windows「设置 → 应用 → 安装的应用」里找到「琉璃岛」卸载

> 当前版本：v0.3.7 · Windows 10 2004+ / Windows 11（x64）

## 功能

- **桌面分组**：把桌面快捷方式、文件和文件夹拖进分组卡片；组内图标会被自动隐藏，退出时原样还原（连同原来的桌面格子位置）
- **卡片外观**：背景效果（默认 / 透明 / 毛玻璃）、白雾浓度、圆角、阴影强度、毛玻璃参数、液态玻璃边缘折射……改完立刻生效
- **分组管理**：新建 / 重命名 / 删除分组；卡片可拖动换位、调整大小、整组排序
- **桌面框选**：在桌面空白处左键拖动即可同时框选经过的**桌面应用 / 文件图标**与**分组 / 功能卡片**——图标由 Windows 原生选中，卡片同步亮起蓝色选中边框；选中多张卡片后按住任意一张选中卡片即可整组移动（`Ctrl` 拖动可叠加选择，`Esc` 取消本次框选，点击空白处清除选中）
- **桌面功能卡片**：管理器「卡片」页选中即显示在桌面、取消即移除，包含翻字动画时间卡片与农历日历卡片（详见下方[桌面卡片模块](#桌面卡片模块)）
- **拖动智能对齐**：拖动位置或调整尺寸时自动吸附其它卡片的边缘与中心并显示参考线（按住 Alt 临时关闭，可在通用页开关）
- **桌面管理器**：分组、卡片、外观、通用 四页设置
- **新版本提醒与一键更新**：自动检查 GitHub 最新版本，有新版本时弹出更新说明，点「下载并重启更新」即可下载安装包、自动安装并重启升级；托盘右键和管理器侧栏 / 通用页均可手动「检查更新」
- **任务栏毛玻璃**：内置任务栏样式模块（Windows 11），可调圆角、模糊、色调
- **托盘常驻**：托盘图标 + 深色圆角右键菜单（图标列 / 分隔线 / 悬停高亮），单击图标即可打开管理器

## 桌面卡片模块

时间卡片和日历卡片是**独立的桌面组件**，不会放进图标分组里。打开「桌面管理器 → 卡片」页，选中想用的卡片类型，它就会立即出现在桌面上；取消选中则立即从桌面移除（和图标分组的增删逻辑完全分开）。

![桌面功能卡片：时间卡片与农历日历卡片](docs/screenshots/cards-overview.png)

| 时间卡片 | 农历日历卡片 |
| --- | --- |
| ![时间卡片](docs/screenshots/card-clock.png) | ![农历日历卡片](docs/screenshots/card-calendar.png) |

### 时间卡片

- **布局**：左上角显示 `M月d日 周X`，中间是大号 `HH:mm` 时间，右侧是独立的「秒」胶囊，底部细进度条表示今天已过去的时间比例。
- **翻字动画**：秒、分、小时变化时数字**自上而下滚轮翻动**，进位时高位从右往左依次接力；字号随卡片宽度自动缩放。
- **右键设置**：可切换 `24 小时制`（关闭后为 12 小时制并显示 AM/PM）和 `显示秒数`，这两项设置会在所有时间卡片间同步；也支持恢复默认大小、上移 / 下移、删除时间卡片。

### 农历日历卡片

- **公历 + 农历**：顶部显示今天的公历日期、星期和农历完整日期，右上角是 `今天 X` 胶囊按钮（点击回到本月并切回日视图）。
- **三级视图**：点击标题（如 `2026年12月`）可在 **日视图 → 月视图（12 个月）→ 十年视图** 之间切换；左右箭头按当前视图步进上一月 / 下一月、上一年 / 下一年或上一个十年 / 下一个十年。月视图点月份回到日视图，十年视图点年份进入该年的月视图；切换时内容区高度固定，卡片不会跳动。
- **农历与节日**：每个日期下方显示农历日、二十四节气或常见公历 / 农历节日（如元旦、春节、端午、中秋、大雪、冬至、圣诞节等，覆盖系统农历支持范围约 1901–2101 年，超出范围时自动留空农历副标签）；今天使用与悬浮框同形状的毛玻璃圆角高亮框，鼠标悬浮在日 / 月 / 年格子上也有毛玻璃高亮效果。
- **底部信息与右键菜单**：当月底部显示「本月剩余 N 天 · 今年第 N 周」，其它月份显示月份与天数信息。右键支持上一月 / 回到本月 / 下一月、开关「显示相邻月份日期」（相邻月份日期淡色显示）、恢复默认大小、上移 / 下移、删除日历卡片。

### 与分组一致的桌面交互

- **自由摆放与缩放**：直接按住卡片拖动位置、拖边角调整大小，支持「恢复默认大小」。
- **智能对齐**：移动或缩放时会自动吸附其它卡片（包括图标分组）的边缘和中心并显示参考线，按住 `Alt` 可临时关闭吸附。
- **统一外观**：自动共享「外观」页里的毛玻璃、圆角、白雾浓度、阴影、液态玻璃等设置，和图标分组保持同一套视觉风格。

## 截图

![桌面框选：框选多张分组卡片后整组移动](docs/screenshots/select.jpg)

| 桌面管理器 | 托盘菜单 |
| --- | --- |
| ![manager](docs/screenshots/manager.png) | ![tray](docs/screenshots/tray-menu.png) |

## 环境要求

- Windows 10 2004+（建议 Windows 11；任务栏毛玻璃仅 Windows 11 有效）
- [.NET 9 SDK](https://dotnet.microsoft.com/download)（仅构建时需要，发布版自带运行时）

## 构建

```powershell
dotnet build LiuliIsle.sln -c Debug
```

发布为自包含目录（win-x64，无需安装 .NET）：

```powershell
dotnet publish src\LiuliIsle\LiuliIsle.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o dist\LiuliIsle
```

构建 `.exe` 安装包（需先安装 [Inno Setup 6](https://jrsoftware.org/isinfo.php)。安装脚本从 `dist\pkg-<版本号>\LiuliIsle\` 读取发布文件，并会自动把仓库自带的 `installer/ChineseSimplified.isl` 简体中文语言包复制到 Inno Setup 的 `Languages` 目录）：

```powershell
$ver = ([xml](Get-Content src\LiuliIsle\LiuliIsle.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
dotnet publish src\LiuliIsle\LiuliIsle.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "dist\pkg-$ver\LiuliIsle"

# 默认查找 D:\tools\InnoSetup6\ISCC.exe，也可以显式传入其它安装路径
.\installer\build-installer.ps1 -IsccPath "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

生成结果位于 `dist\installer\LiuliIsle-Setup-<版本号>.exe`。

## 使用

运行 `LiuliIsle.exe` 后常驻托盘（图标默认在托盘折叠区）：

| 操作 | 说明 |
| --- | --- |
| 托盘单击 | 打开桌面管理器 |
| 托盘右键 | 打开桌面管理器 / 检查更新 / 退出 |
| `LiuliIsle.exe --manager` | 启动时直接打开管理器 |
| `LiuliIsle.exe --exit` | 让正在运行的实例正常退出（还原桌面图标与任务栏） |
| 桌面空白处左键拖动 | 同时框选桌面应用 / 文件图标与分组 / 功能卡片（卡片亮起蓝色描边，按住 Ctrl 可叠加选择）；松开后按住任意一张选中卡片的标题栏 / 拖动区即可整组移动 |
| 卡片标题栏拖动 | 移动这张卡片；多选状态下拖任意一张 = 整组一起移动 |
| Esc / 点击桌面空白处 | 取消卡片的选中 |

运行数据（分组、设置）保存在 `data/liuli.json`：开发运行时在仓库根目录，发布版在 exe 同级目录。

## 目录结构

```
LiuliIsle.sln
src/LiuliIsle/          WPF 主程序（.NET 9, net9.0-windows10.0.26100.0）
  native/               任务栏样式：极简宿主 stub + MinHook + 预编译的 taskbar-styler 模块
  Glass*.cs / *.xaml    毛玻璃卡片、玻璃菜单、背景折射等 UI
assets/                 图标 (icon.ico / icon.svg) 与默认壁纸
mockup/                 早期 HTML 视觉原型
docs/                   下载页面 index.html（GitHub Pages）与截图
installer/              Inno Setup 安装包脚本（LiuliIsle.iss）与简体中文语言包；dotnet publish 后用 build-installer.ps1 生成 .exe 安装包
```

## 第三方组件与许可

见 [src/LiuliIsle/native/NOTICE.txt](src/LiuliIsle/native/NOTICE.txt)：

- `taskbar-styler.dll` — Windows 11 Taskbar Styler（Windhawk mods，GPL-3.0-or-later）
- `libc++.whl` / `libunwind.whl` — Windhawk 附带的运行时库
- `MinHook` — BSD-2-Clause（`native/third_party/minhook`）

再分发时请遵守上述组件的许可条款（尤其是 GPL-3.0）。

