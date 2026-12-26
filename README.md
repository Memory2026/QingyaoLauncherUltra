# Qingyao（青瑶）Avalonia 版

把原来 Python + PySide6 的启动器重写成 **C# / .NET 10 + Avalonia 12** 的原生桌面程序。
配置、游戏目录、账号、日志全部沿用 Python 版的路径与 `config.json` 字段，两个版本可以共用同一份数据。

## 现在能用什么

| 功能 | 状态 |
| --- | --- |
| 离线账户（登录 / 切换 / 退出，UUID 与 Java 版离线 UUID 算法一致） | ✅ 可用 |
| 官方版本清单（Mojang manifest，936 个版本，可筛选正式版/快照/旧版） | ✅ 可用 |
| 版本安装（客户端 jar、libraries、natives、assetIndex、assets objects、logging，sha1 校验、并发下载、断点续传式跳过） | ✅ 可用 |
| 启动游戏（Java 探测与版本要求匹配、classpath、natives、`-XstartOnFirstThread`、内存与 JVM 参数、日志落盘） | ✅ 可用 |
| 模组管理（扫描 mods 目录、从任意位置安装 .jar、启用 / 禁用 / 删除 / 定位） | ✅ 可用 |
| 四套主题（明亮 / 雾灰 / 深色 / 灰蓝），写入 `appearance.theme` | ✅ 可用 |
| 设置（游戏目录、Java 路径、内存、额外 JVM 参数） | ✅ 可用 |
| 数字标题栏（保留 macOS 交通灯，双击最大化） | ✅ 可用 |
| 窗口尺寸记忆（`ui.window_width` / `ui.window_height`） | ✅ 可用 |
| 微软登录、外置（Yggdrasil）登录 | ⏳ 未迁移（界面已禁用并注明原因） |
| 模组 / 资源包的**在线**下载（CurseForge、Modrinth） | ⏳ 未迁移（本地文件管理已可用） |
| 联机 / 音乐 / 自定义背景图 / 语言切换 | ⏳ 未迁移（页面显示"迁移中"） |

> 这一版的目标是"能真实把游戏启起来"，所以凡是没做完的功能都明确标注，不做假按钮。

## 运行

```bash
# 直接跑
dotnet run --project Qingyao.Avalonia

# 编译
dotnet build -c Release
```

命令行自检（等价于 Python 版的 `--check`）：

```bash
./bin/Debug/net10.0/Qingyao --check          # 数据目录、配置、游戏目录、账号、本机版本、已装 Java
./bin/Debug/net10.0/Qingyao --install 26.4.1 # 只走安装流程，进度打到终端
./bin/Debug/net10.0/Qingyao --launch 26.4    # 直接启动指定版本并把日志回显到终端
```

## 打包

- macOS：`./打包_macOS.command`，产物在 `dist/Qingyao.app`（self-contained，自动区分 arm64 / x64，含 icns 图标）。
- Windows：`build_windows.bat`，产物在 `dist\win-x64\`。

## CI（GitHub Actions）

工作流在仓库根的 `.github/workflows/build.yml`：

- 触发：push 到 `master` / `main`、PR、手动 `workflow_dispatch`、推送 `v*` 标签
- 矩阵：macOS arm64、macOS x64（都在 `macos-14` 上交叉发布）、Windows x64
- 步骤：`setup-dotnet 10.0.x` → 缓存 NuGet → `dotnet build` → `dotnet publish`（self-contained）
  → macOS 组装 `.app`（`AppBundle/Info.plist` + `sips`/`iconutil` 生成 icns + ad-hoc 签名）→ 上传 artifact
- 打 `v*` 标签时额外跑 `release` job，把三个 zip 挂到 GitHub Release

发版只要一句：

```bash
git tag v20.0 && git push origin v20.0
```

## 目录结构

```
Qingyao.Avalonia/
├─ Program.cs                 入口（带 `--` 参数时转 CLI）
├─ App.axaml(.cs)             颜色与控件主题
├─ Assets/                    图标与头像占位图
├─ Styles/Theme.axaml         card / inset / title / mono 等样式
├─ Core/
│  ├─ AppPaths.cs             数据目录、日志目录（与 Python 版一致）
│  ├─ ConfigStore.cs          config.json 读写（未知键原样保留、原子写入）
│  ├─ JavaDetector.cs         多来源 Java 探测 + 按版本要求挑选
│  ├─ ThemeManager.cs         四套配色
│  ├─ LaunchSettingsResolver.cs 全局/版本级设置的按键取值
│  ├─ LaunchCoordinator.cs    选 Java → 找客户端 jar → 组命令 → 启动
│  ├─ AppServices.cs          单例（HttpClient、日志总线、各模块）
│  └─ Cli.cs                  --check / --install / --launch
├─ Minecraft/
│  ├─ VersionModels.cs        清单与版本 json 模型
│  ├─ VersionRepository.cs    清单缓存、inheritsFrom 合并、rules 求值
│  ├─ VersionInstaller.cs     下载与落盘
│  ├─ LaunchBuilder.cs        变量替换、classpath、natives、日志配置
│  └─ GameSession.cs          Process 管理 + stdout/stderr 流式日志
└─ Views/                     首页、版本下载、设置、外观、占位页、选版本/版本设置弹窗
```

## 与 Python 版的对照

| Python（PySide6） | C#（Avalonia） |
| --- | --- |
| `launcher/core/Config.py` | `Core/ConfigStore.cs` + `Core/AppPaths.cs` |
| `launcher/install/VersionInstaller/*` | `Minecraft/VersionInstaller.cs` |
| `launcher/install/Launcher.py` | `Minecraft/LaunchBuilder.cs` + `Core/LaunchCoordinator.cs` |
| `launcher/install/LaunchProfile.py` | `Core/LaunchSettingsResolver.cs` |
| `launcher/install/VersionInstaller/JavaDetect.py` | `Core/JavaDetector.cs` |
| `launcher/ui_qt/Theme.py` | `Core/ThemeManager.cs` + `Styles/Theme.axaml` |
| `minecraft-launcher-lib` 的下载/解析 | `VersionRepository` / `VersionInstaller`（自实现，不依赖 mclib） |

配置字段保持一致：`GameRoot`、`SelectedVersion`、`MemoryMb`、`JavaPath`、`JvmArguments`、
`Theme`、`Accounts`、`ActiveAccount`、`version_profiles`、`appearance.theme`、`ui.window_*`。
