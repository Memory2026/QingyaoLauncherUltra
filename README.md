# Qingyao（青瑶）Avalonia 版

把原来 Python + PySide6 的启动器重写成 **C# / .NET 10 + Avalonia 12** 的原生桌面程序。
「启动器文件夹」按 PCL 的口径放在用户主目录：Windows 是 `%USERPROFILE%\.minecraft`，macOS 是 `~/minecraft`；
同名文件夹已经被别的启动器占用（里面有东西但没有 Qingyao 的 `.qingyao-home` 标记）时，最外层换成 `~/QingyaoLauncher`。

```
~/minecraft/                 ← 启动器文件夹（游戏也在这里）
├─ versions/  assets/  libraries/  mods/  config/ …
└─ .qingyao/                 ← 启动器自己的数据
   ├─ config.json
   └─ logs/
```

旧版的 `~/Library/Application Support/qingyao`（配置）和自定义游戏目录（例如 `~/Qingyao/游戏版本`）会在首次启动时自动搬进新结构，`install_game_dir`、`version_profiles` 里的绝对路径一起改写。

## 现在能用什么

| 功能 | 状态 |
| --- | --- |
| 离线账户（登录 / 切换 / 退出，UUID 与 Java 版离线 UUID 算法一致） | ✅ 可用 |
| 官方版本清单（Mojang manifest，936 个版本，可筛选正式版/快照/旧版） | ✅ 可用 |
| 版本安装（客户端 jar、libraries、natives、assetIndex、assets objects、logging，sha1 校验、并发下载、断点续传式跳过） | ✅ 可用 |
| 启动游戏（Java 探测与版本要求匹配、classpath、natives、`-XstartOnFirstThread`、内存与 JVM 参数、日志落盘） | ✅ 可用 |
| 模组管理（扫描 mods 目录、从任意位置安装 .jar、启用 / 禁用 / 删除 / 定位） | ✅ 可用 |
| 四套主题（明亮 / 雾灰 / 深色 / 灰蓝）+ 五套主题色（墨黑 / 海蓝 / 森绿 / 暮紫 / 暖橙），在「设置 · 个性化」切换并即时生效 | ✅ 可用 |
| 自定义背景图（选择图片 / 不透明度 / 模糊，卡片自动磨砂半透明） | ✅ 可用（启动器全局） |
| 首页实时日志、实例摘要、快捷入口（选择版本 / 版本设置 / 模组管理 / 打开目录）、`Cmd/Ctrl+Enter` 启动 | ✅ 可用 |
| 设置（游戏目录、Java 路径、内存、额外 JVM 参数） | ✅ 可用 |
| 数字标题栏（保留 macOS 交通灯，双击最大化） | ✅ 可用 |
| 窗口尺寸记忆（`ui.window_width` / `ui.window_height`） | ✅ 可用 |
| 微软正版登录（设备码流程：Live → Xbox Live → XSTS → Minecraft 档案，令牌到期自动续期） | ✅ 可用 |
| 外置登录（authlib-injector / Yggdrasil，启动时自动挂 `-javaagent`，jar 自动下载并校验 SHA-256） | ✅ 可用 |
| 模组 / 资源包的**在线**下载（CurseForge、Modrinth） | ⏳ 未迁移（本地文件管理已可用） |
| 界面语言切换（简体中文 / 繁體中文 / English，跟随系统） | ✅ 可用 |
| 音乐播放器（内置 Muonium：发现页热搜 / 排行榜、搜索、我的收藏、播放队列、同步歌词浮层、底部播放条，自动探测 Java 21+，缺失时可在页内安装） | ✅ 可用（独立「音乐」页） |

> 这一版的目标是"能真实把游戏启起来"，所以凡是没做完的功能都明确标注，不做假按钮。

## 贡献者

- [Claude Code](https://claude.com/claude-code) — 协作开发与代码实现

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

按 [PCL（Plain Craft Launcher）](https://github.com/Meloong-Git/PCL) 的框架整理：`Modules/` 放逻辑、`Pages/` 按功能分子目录放页面、`Controls/` 放自定义控件（`My` 前缀）、窗口以 `Win` 开头、模块类以 `Mod` 开头，全部使用同一个根命名空间（PCL 也是如此）。

```
Qingyao.Avalonia/
├─ Program.cs                 入口（带 `--` 参数时转 CLI）
├─ App.axaml(.cs)             颜色与控件主题
├─ WinMain.axaml(.cs)         主窗口：标题栏导航 + 页面容器
├─ Modules/                   逻辑层（Mod 前缀，全部是静态/无状态入口）
│  ├─ Base/
│  │  ├─ ModBase.cs           启动器文件夹（.minecraft / minecraft / QingyaoLauncher）、数据目录、旧路径迁移
│  │  ├─ ModConfig.cs         config.json 读写（未知键原样保留、原子写入）
│  │  ├─ ModServices.cs       单例容器（HttpClient、日志总线、各模块实例）
│  │  ├─ ModTheme.cs          四套配色
│  │  └─ ModCli.cs            --check / --install / --launch
│  ├─ Minecraft/
│  │  ├─ ModVersionModels.cs  清单与版本 json 模型
│  │  ├─ ModVersion.cs        清单缓存、inheritsFrom 合并、rules 求值
│  │  ├─ ModVersionInstaller.cs 下载与落盘
│  │  ├─ ModLaunchSettings.cs 全局/版本级设置的取值
│  │  ├─ ModLaunchBuilder.cs  变量替换、classpath、natives、日志配置
│  │  ├─ ModLaunch.cs         选 Java → 找 jar → 组命令 → 启动 / 令牌续期
│  │  ├─ ModGame.cs           Process 管理 + stdout/stderr 流式日志
│  │  └─ ModJava.cs           多来源 Java 探测 + 按版本要求挑选
│  └─ Auth/
│     ├─ ModAuthMs.cs         微软正版：设备码 → Xbox Live → XSTS → 档案
│     ├─ ModAuthYggdrasil.cs  外置登录：Yggdrasil /authserver/authenticate
│     └─ ModAuthInjector.cs   authlib-injector 下载、校验、-javaagent 参数
├─ Pages/                     界面层，按功能分子目录
│  ├─ PageLaunch/             PageLaunchHome（首页）、PageLoginMs、PageLoginAuthlib
│  ├─ PageDownload/           PageDownloadVersion（版本下载）、PageDownloadVersionPicker
│  ├─ PageInstance/           PageInstanceSetup（版本设置）、PageInstanceMod（模组）
│  ├─ PageSetup/              PageSetup（设置）
│  └─ PageOther/              PageOtherPlaceholder（未迁移页面）
├─ Resources/Theme.axaml      card / inset / title / mono 等样式
├─ Images/                    图标与头像占位图
└─ AppBundle/                 macOS 打包用 Info.plist
```

命名约定：

- 模块：`Modules/<领域>/Mod<功能>.cs`，类名与文件名一致，命名空间统一为 `Qingyao`。
- 页面：`Pages/Page<模块>/Page<功能>.axaml`，类名同步，如 `Qingyao.PageLaunchHome`。
- 弹窗/窗口：`Win<功能>.axaml`，主窗口即 `WinMain`。
- 自定义控件：新增控件时放 `Controls/My<控件>.axaml`（沿用 PCL 的 `MyButton` / `MyCard` 命名）。当前界面全部用样式类，还没有独立控件。
- 素材：`Images/`，代码里用 `avares://Qingyao/Images/...` 引用。

## 与 Python 版的对照

| Python（PySide6） | C#（Avalonia） |
| --- | --- |
| `launcher/core/Config.py` | `Modules/Base/ModConfig.cs` + `Modules/Base/ModBase.cs` |
| `launcher/install/ModVersionInstaller/*` | `Modules/Minecraft/ModVersionInstaller.cs` |
| `launcher/install/Launcher.py` | `Modules/Minecraft/ModLaunchBuilder.cs` + `ModLaunch.cs` |
| `launcher/install/LaunchProfile.py` | `Modules/Minecraft/ModLaunchSettings.cs` |
| `launcher/install/ModVersionInstaller/JavaDetect.py` | `Modules/Minecraft/ModJava.cs` |
| `launcher/ui_qt/Theme.py` | `Modules/Base/ModTheme.cs` + `Resources/Theme.axaml` |
| `minecraft-launcher-lib` 的下载/解析 | `ModVersion` / `ModVersionInstaller`（自实现，不依赖 mclib） |

配置字段保持一致：`GameRoot`、`SelectedVersion`、`MemoryMb`、`JavaPath`、`JvmArguments`、
`Theme`、`Accounts`、`ActiveAccount`、`version_profiles`、`appearance.theme`、`ui.window_*`。
