# FanTaskbar

![Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?logo=windows&logoColor=white)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?logo=dotnet&logoColor=white)
![Zero Dependencies](https://img.shields.io/badge/Dependencies-Zero-22C55E)
![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)

**macOS Dock–inspired Fan Stack folders for the Windows Taskbar — with native taskbar behaviors preserved.**

受 macOS 程序坞（Dock）**扇形堆栈（Fan Stack）** 启发的轻量级 Windows 任务栏应用文件夹工具。把多个应用收纳进独立的**任务栏文件夹**，点击沿微弯弧线弹性扇形展开，并且**完整保留应用原本在 Windows 任务栏上的核心功能**。

- 单文件原生 C# / WPF（.NET Framework 4.8），**无需安装任何运行库或第三方依赖**，编译产物不足 100 KB。

---

## 核心特性 / Features

### 1. 多分组任务栏应用文件夹
- 内置 **任务栏文件夹管理器**（直接运行 `FanTaskbar.exe` 或托盘右键「管理任务栏文件夹分组...」）。
- 支持创建任意多个分组（如 `AI`、`开发工具`、`办公软件`），支持直接拖入 `.lnk` / `.exe` / 商店应用快捷方式。
- 一键生成带 **四宫格合成文件夹图标** 与独立 `AppUserModelID` 的 `.lnk` 快捷方式，可同时将**多个不同分组文件夹**固定到 Windows 任务栏。

### 2. 扇形展开后保留原生任务栏功能
- **运行状态指示条 & 多窗口角标**：已运行应用下方显示 Windows 11 风格状态指示条（前台激活为蓝色长条，后台运行为白色圆点），多窗口时右上角显示窗口数量角标。
- **智能左键交互**：
  - 未运行时：启动程序；
  - 已运行且在后台或最小化：恢复并切换到前台窗口；
  - 已是当前前台窗口：点击最小化。
- **中键 / `Shift + 左键`**：强制打开新窗口（启动新实例）。
- **悬停窗口列表**：悬停运行中的应用时，旁边弹出已打开窗口列表，支持一键跳转指定窗口或点击 `×` 关闭单个窗口。
- **右键任务栏菜单**：支持切换窗口、打开新窗口、以管理员身份运行、打开文件所在位置、关闭窗口 / 关闭所有窗口。

### 3. 丝滑的扇形物理动画
- 透明无边框置顶窗口，基于 `CompositionTarget.Rendering` 的阻尼弹簧物理引擎（`Spring1D`）。
- 图标沿微弯弧线错峰弹射展开，带轻微倾角与半透明胶囊标签；悬停微放大并高亮标签。
- 再次点击任务栏图标、点击空白处、按 `Esc` 或失焦立即平滑收起；靠近屏幕边缘自动镜像弧线与标签方向。

---

## 快速开始 / Quick Start

### 方式一：下载 Release（推荐）
从 GitHub Releases 下载 `FanTaskbar-win64.zip` 解压即可使用。

### 方式二：从源码一键编译（零依赖）
Windows 10/11 自带 `.NET Framework 4.8` 编译器 `csc.exe`，无需安装 Visual Studio 或任何 SDK：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

编译完成后会在项目根目录生成 `FanTaskbar.exe`。

### 创建并固定你的任务栏文件夹
1. 运行 `FanTaskbar.exe` 打开「任务栏应用文件夹管理」。
2. 新建一个分组名称（例如 `ai`），点击 **添加应用** 或直接将 `.lnk` / `.exe` 拖入右侧列表。
3. 点击 **生成任务栏文件夹图标 (.lnk)**，在打开的 `taskbar_pins\` 目录中右键 `<分组名>.lnk` → **固定到任务栏**。
4. 如需开机后台预热（首次点击零延迟），右键系统托盘图标勾选 **开机自动后台启动**。

---

## 配置项 / Configuration

编辑同目录下的 `config.json`（修改后自动热重载）：

```json
{
  "mode": "both",
  "shortcutsFolder": "shortcuts",
  "sortBy": "name",
  "appearance": {
    "iconSize": 52,
    "itemSpacing": 64,
    "arcRadius": 860,
    "hoverScale": 1.22,
    "maxItems": 10,
    "showTrayIcon": true
  },
  "items": []
}
```

| 字段 | 说明 | 默认值 |
| --- | --- | --- |
| `appearance.iconSize` | 图标尺寸（DIP） | `52` |
| `appearance.itemSpacing` | 图标间距（DIP） | `64` |
| `appearance.arcRadius` | 弧线半径（越小越弯曲） | `860` |
| `appearance.hoverScale` | 悬停放大倍率 | `1.22` |
| `appearance.maxItems` | 扇形最多展示的图标数量 | `10` |
| `appearance.showTrayIcon` | 是否显示系统托盘图标 | `true` |

---

## 命令行参数 / CLI Arguments

| 命令 | 说明 |
| --- | --- |
| `FanTaskbar.exe` | 打开任务栏应用文件夹管理窗口 |
| `FanTaskbar.exe --group "<分组名>"` | 展开 / 收起指定分组的扇形堆栈 |
| `FanTaskbar.exe --folder "<路径>"` | 展开 / 收起任意本地文件夹的扇形堆栈 |
| `FanTaskbar.exe --build-pin "<分组名>"` | 为指定分组生成合成图标与任务栏快捷方式 |
| `FanTaskbar.exe --manage` | 打开分组管理窗口 |
| `FanTaskbar.exe --daemon` | 静默后台常驻（适合开机自启） |
| `FanTaskbar.exe --exit` | 退出后台常驻实例 |

---

## 项目结构 / Project Structure

```text
fantaskbar/
├── src/
│   ├── Program.cs             # 入口、DPI 感知、单实例 Mutex + WM_COPYDATA IPC
│   ├── FanWindow.cs           # 透明置顶 WPF 窗口、弧线布局、弹簧物理与任务栏交互
│   ├── WindowTracker.cs       # Win32 运行窗口追踪、MSIX/UWP 匹配与窗口切换/关闭
│   ├── GroupManagerWindow.cs  # 分组管理 UI、四宫格合成图标与独立 AUMID 快捷方式生成
│   ├── ShortcutLoader.cs      # .lnk / .url / .exe 动态加载与启动
│   ├── IconExtractor.cs       # Windows Shell IShellItemImageFactory 高清图标提取
│   ├── TrayController.cs      # 系统托盘菜单与开机自启管理
│   └── Config.cs              # JSON 配置读写
├── build.ps1                  # 零依赖一键编译脚本（调用系统内置 csc.exe）
├── config.json                # 默认配置文件
└── .github/workflows/         # GitHub Actions 自动构建与 Release 发布
```

## License

[MIT](LICENSE)
