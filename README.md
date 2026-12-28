# 琉璃岛 · LiuliIsle

> 把桌面图标收进一块块「琉璃」卡片里的 Windows 桌面整理工具。

琉璃岛把散落在桌面上的图标按组收进毛玻璃卡片，桌面从此干净清爽。卡片支持拖动、排序，圆角 / 模糊 / 阴影 / 液态玻璃折射等外观实时可调；还内置了 Windows 11 任务栏毛玻璃（无需安装 Windhawk）。

![desktop](docs/screenshots/desktop.jpg)

## 下载安装

### [➜ 点击打开下载页面](https://golcl.github.io/liuli-isle/)

下载页面：<https://golcl.github.io/liuli-isle/>

也可以直接下载最新版安装包：[LiuliIsle-Setup-0.3.4.exe](https://github.com/Golcl/liuli-isle/releases/download/v0.3.4/LiuliIsle-Setup-0.3.4.exe)（已自带 .NET 运行时，无需另装），历史版本和免安装 zip 见 [Releases](https://github.com/Golcl/liuli-isle/releases)。

1. 下载并双击运行 `LiuliIsle-Setup-0.3.4.exe` 安装包，按提示选择安装位置并安装
2. 安装完成后会自动启动琉璃岛（也可从开始菜单点击「琉璃岛」），程序常驻托盘（图标默认在托盘折叠区）
3. 托盘右键 →「桌面管理器」开始分组；卸载可直接在 Windows「设置 → 应用 → 安装的应用」里找到「琉璃岛」卸载

> 当前版本：v0.3.4 · Windows 10 2004+ / Windows 11（x64）

## 功能

- **桌面分组**：把桌面快捷方式、文件和文件夹拖进分组卡片；组内图标会被自动隐藏，退出时原样还原（连同原来的桌面格子位置）
- **卡片外观**：背景效果（默认 / 透明 / 毛玻璃）、白雾浓度、圆角、阴影强度、毛玻璃参数、液态玻璃边缘折射……改完立刻生效
- **分组管理**：新建 / 重命名 / 删除分组；卡片可拖动换位、调整大小、整组排序
- **桌面框选**：在桌面空白处左键拖出选框，一次选中多张分组卡片，按住任意一张的标题栏即可整组移动（Esc 或点击空白处取消）
- **桌面功能卡片**：管理器新增独立「卡片」页，勾选即可在桌面显示时间卡片（滚轮翻字动画、24 小时制 / 秒数切换）或农历日历卡片（农历月日、节气节日、点击标题切换日 / 月 / 年视图、直接切月按钮），取消勾选立即移除
- **拖动智能对齐**：拖动位置或调整尺寸时自动吸附其它卡片的边缘与中心并显示参考线（按住 Alt 临时关闭，可在通用页开关）
- **桌面管理器**：分组、卡片、外观、通用 四页设置
- **新版本提醒与一键更新**：自动检查 GitHub 最新版本，有新版本时弹出更新说明，点「下载并重启更新」即可下载安装包、自动安装并重启升级；托盘右键和管理器侧栏 / 通用页均可手动「检查更新」
- **任务栏毛玻璃**：内置任务栏样式模块（Windows 11），可调圆角、模糊、色调
- **托盘常驻**：托盘图标 + 深色圆角右键菜单（图标列 / 分隔线 / 悬停高亮），双击打开管理器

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

## 使用

运行 `LiuliIsle.exe` 后常驻托盘（图标默认在托盘折叠区）：

| 操作 | 说明 |
| --- | --- |
| 托盘右键 | 打开桌面管理器 / 退出 |
| 托盘双击 | 打开桌面管理器 |
| `LiuliIsle.exe --manager` | 启动时直接打开管理器 |
| `LiuliIsle.exe --exit` | 让正在运行的实例正常退出（还原桌面图标与任务栏） |
| 桌面空白处左键拖动 | 框选分组卡片（框住的卡片亮起蓝色描边）；松开后按住任意一张的标题栏即可整组移动 |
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
