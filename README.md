<div align="center">

# TrayStack

**轻量、无侵入的 Windows 11 任务栏堆栈与智能回收站工具**

[![Release](https://img.shields.io/github/v/release/WaterCalm/TrayStack?style=flat-square&color=blue)](https://github.com/WaterCalm/TrayStack/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011-0078D6?style=flat-square&logo=windows11)](https://github.com/WaterCalm/TrayStack)
[![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-MIT-green?style=flat-square)](LICENSE)

不替换、不篡改原生 Windows 11 任务栏，以极低资源占用还原 macOS Dock 般的文件夹堆栈、弹簧加载跨级拖拽与智能回收站体验。

</div>

---

## ✨ 核心特性

### 1. 任务栏寄生与自由悬浮双模式
* **无侵入锚定**：精准锚定在 Windows 11 原生任务栏空闲区域，支持按住 `Alt` 键拖动微调位置，自动避让截图软件与全屏应用，按下 `Win + D` 依然稳稳常驻。
* **自由悬浮窗模式**：取消“锁定在任务栏上”后，可在屏幕任意位置自由摆放，支持自定义**平常半透明 + 悬停/拖拽渐显**，弹出面板自动根据屏幕位置智能选择向上或向下展开。

### 2. 智能回收站
* **拖拽放大删除**：将任意文件拖近回收站图标时平滑向上放大，松手静默移入系统回收站。
* **高度可定制**：支持自动识别空/满状态或强制锁定显示状态，支持分别自定义空/满状态的图标，支持在工具栏中自由排序或隐藏。
* **极简交互**：双击打开系统回收站，右键提供极简菜单（清空回收站 / 退出程序）。

### 3. 文件夹堆栈（Stacks）与弹簧加载拖拽
* **双向拖拽**：
  * **向外拖出**：支持从弹出面板及多级子菜单中直接将文件拖至桌面、回收站或任意第三方软件。
  * **向内拖入与弹簧加载**：直接拖入文件到任务栏文件夹图标即可移入根目录；**按住悬停 1.5 秒**，图标闪烁后自动弹出列表面板，划过子文件夹实时展开下级菜单，实现丝滑的跨层级投放。
* **资源管理器级体验**：支持列表/网格双视图、图片与视频异步高清缩略图、多级子文件夹悬停级联展开（带防误触延迟收起）、自然排序（`StrCmpLogicalW`）及文件夹置顶。
* **顺势切换**：一级面板展开状态下，鼠标划过其他文件夹或软件分组图标即可直接切换，无需二次点击。

### 4. 软件分组抽屉与快捷小工具
* **软件分组**：支持创建常用软件抽屉，直接拖入 `.exe` / `.lnk` / `.bat` / `.ps1` 聚合启动。
* **内置轻量小工具**：支持一键锁屏、切换静音、剪贴板历史、显示/恢复桌面及自定义命令/脚本，可独立放置于任务栏或收进软件分组。

### 5. 绿色便携与极致轻量化
* **低资源占用**：纯原生 `.NET 8 + WPF + Win32 API` 实现，无 WebView 开销，静止常驻内存约 **23~35 MB**，空闲 CPU **0%**。
* **完全绿色**：配置（`config.json`）与自定义图标缓存（`icons/`）均保存在程序同级目录，原图删除或拷贝至其他设备均不丢失；内置单实例防多开保护，重复启动自动唤醒设置窗口。

---

## 🖱️ 常用交互速查

| 操作 | 效果 |
| :--- | :--- |
| **单击** 文件夹 / 软件分组图标 | 展开 / 收起弹出面板 |
| **鼠标划过** 其他图标（面板已展开时） | 自动顺势切换至对应面板 |
| **双击** 文件夹图标 / 面板内子文件夹 / 回收站 | 直接用资源管理器打开对应目录或回收站 |
| **单击** 面板内普通文件 | 直接调用默认程序打开文件 |
| **拖拽文件悬停 1.5 秒** 在文件夹图标上 | 图标闪烁并弹出面板，支持跨级拖入子文件夹 |
| **按住 `Alt` + 左键拖动** | 调整工具栏在任务栏的水平位置（悬浮模式下可自由移动） |
| **右键** 工具栏空白处 / 文件夹图标 | 打开完整菜单（设置 / 配置目录 / 关于 / 退出） |
| **右键** 回收站图标 | 打开专属菜单（清空回收站 / 退出程序） |

---

## 📦 下载与运行

1. 前往 [Releases 页面](https://github.com/WaterCalm/TrayStack/releases) 下载最新版本的便携版 `TrayStack.exe`。
2. 确保系统已安装 [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)（如已安装可跳过）。
3. 将 `TrayStack.exe` 放入任意独立文件夹，双击即可运行。

---

## 🛠️ 从源码构建与打包

**环境要求**：Windows 11 + [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)

```powershell
# 克隆仓库
git clone [https://github.com/WaterCalm/TrayStack.git](https://github.com/WaterCalm/TrayStack.git)
cd TrayStack

# 开发运行
dotnet run --project src/TrayStack.App

# 打包单文件便携版（框架依赖，体积最小）
dotnet publish src/TrayStack.App/TrayStack.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist/TrayStack-portable

```

---

## 📝 更新日志

### v1.0.2

* **新增**：一级面板展开时，鼠标划过其他文件夹/软件分组图标自动顺势切换。
* **新增**：防多开单实例保护，重复启动时自动唤醒并置顶已运行实例的设置窗口。
* **优化**：精简回收站右键菜单，仅保留「清空回收站」与「退出程序」。
* **修复**：彻底解决多级子菜单偶发残留及点击桌面空白处一级面板偶发不关闭的问题。

### v1.0.1

* **新增**：自定义图标自动缓存至同级 `icons/` 目录，原图删除或重启电脑后不再丢失。
* **优化**：二级及以上子菜单增加 350ms 防误触延迟自动收起机制，避免遮挡上级目录。

### v1.0.0

* 首个正式版本发布：支持任务栏锚定与自由悬浮双模式、智能回收站、文件夹堆栈、1.5 秒弹簧加载跨级拖拽、软件分组抽屉、轻量小工具及完整可视化设置面板。

---

## 📄 开源协议

本项目基于 [MIT License](https://www.google.com/search?q=LICENSE) 开源。