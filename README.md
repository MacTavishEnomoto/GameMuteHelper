# GameMuteHelper

Windows 后台降音量与双开智能让路工具：选定的游戏或程序**切到后台后自动平滑降低音量（最低 1% 即静音）**，并可按需开启**双开智能让路**（后台安全让核 + EcoQoS，前台满血加速）。纯 C# 模块化实现，零外部依赖。

## 核心特性

- **后台自动降音量（1%–90%）**：支持线性渐变过渡（时长可调，0 ms = 瞬间切换），按 `1 ↔ 5 ↔ 10 ↔ 15 ... ↔ 90` 对齐步进，切回前台自动恢复真实原音量。
- **双开智能让路**：
  - 后台：`BELOW_NORMAL` 优先级 + Windows 11 **EcoQoS** + 低内存/IO 优先级 + 安全尾核隔离（>= 8 核保留 2–4 尾核，**绝不锁死单核导致点不回前台**）；可选「后台自动最小化」大幅降低 3D 游戏显卡占用。
  - 前台：`ABOVE_NORMAL` 优先级 + **HighQoS** + 完整核心恢复，配合 `SetWinEventHook` 零延迟唤醒。
- **高可靠事件驱动引擎**：
  - 独立 MTA 线程单写者引擎（`MonitorEngine`），UI 线程零阻塞，杜绝跨线程 COM 损坏。
  - `WindowFocusWatcher` 监听系统前台/最小化/还原事件，毫秒级响应切换。
  - 持久化恢复状态（`recovery.json`），即使异常强杀/重启后先开游戏再开本程序，依然能还原真实原音量。
  - 完整枚举所有活跃播放端点，支持多音频设备与窗口/音频分离进程（如模拟器、UE4/UE5 游戏）。
- 托盘常驻、开机自启（计划任务，自动同步 EXE 路径）、扁平简约界面、实时搜索。

## 编译与运行

- 直接下载 [Releases](https://github.com/MacTavishEnomoto/GameMuteHelper/releases) 中的 `GameMuteHelper.exe` 双击运行；
- 或克隆仓库后双击 `Build_EXE.bat`，自动调用系统自带 `.NET Framework 4.x csc.exe` 编译全部 `src\*.cs`（约 1 秒，零外部依赖）。

## 目录结构

```
src/
  Program.cs                     入口、UAC 提权、单实例与异常兜底
  Models/                        配置规则与不可变引擎快照模型
  Storage/                       线程安全日志、原子配置与崩溃恢复存储
  Win32/                         Win32 P/Invoke、特权、进程亲缘、焦点事件钩子、开机自启
  Core/                          多端点 Core Audio 引擎、声明式自愈音频控制、安全让路调度器、MTA 监控引擎
  UI/                            扁平简约主题、自定义控件与轻量化响应式主窗体
GameMuteHelper.csproj            标准 C# 项目文件
Build_EXE.bat                    一键离线编译脚本
app.ico / app.manifest           多分辨率应用图标与 DPI/UAC 清单
```

## 配置与日志

- 配置：`%LOCALAPPDATA%\GameMuteHelper\config.json`
- 崩溃恢复记录：`%LOCALAPPDATA%\GameMuteHelper\recovery.json`
- 日志：`%LOCALAPPDATA%\GameMuteHelper\app.log`
