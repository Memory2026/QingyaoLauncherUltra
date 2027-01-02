using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace Qingyao;

/// <summary>
/// 无界面自检/命令行入口（等价于 Python 版的 ``python main.py --check``）：
///   Qingyao --check              打印环境、版本、Java 探测结果
///   Qingyao --install 26.4.1     安装指定原版版本（下载进度打到终端）
///   Qingyao --launch 26.4        按 .minecraft 目录直接启动（用于验证启动链路）
///   Qingyao --shortcut           在桌面建一个双击即开的入口（macOS 是 .app，不弹终端）
///   Qingyao --login-ms           走一遍正版登录拿码 + 开网页（验证授权码自动复制与自动填入）
/// </summary>
public static class ModCli
{
    public static int Run(string[] args)
    {
        var cfg = ModServices.Shared.Config;
        cfg.Load();
        var services = ModServices.Shared;

        try
        {
            switch (args[0])
            {
                case "--check":
                    PrintCheck(services);
                    return 0;
                case "--install":
                    return InstallAsync(services, args.ElementAtOrDefault(1) ?? "").GetAwaiter().GetResult();
                case "--launch":
                    return LaunchAsync(services, args.ElementAtOrDefault(1) ?? "").GetAwaiter().GetResult();
                case "--shortcut":
                    Console.WriteLine(ModShortcut.Create());
                    return 0;
                case "--repair":
                    return RepairMods(services);
                case "--login-ms":
                    return LoginMsAsync(services, args.ElementAtOrDefault(1) ?? "otc").GetAwaiter().GetResult();
                case "--install-pack":
                    return InstallPackAsync(services, args.ElementAtOrDefault(1) ?? "", args.ElementAtOrDefault(2))
                        .GetAwaiter().GetResult();
                default:
                    Console.Error.WriteLine($"未知参数：{args[0]}（可用：--check / --install <版本> / --launch <版本> / --repair / --shortcut / --login-ms [otc|plain] / --install-pack <整合包或模组> [实例名]）");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"失败：{ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 走一遍正版登录的"拿设备码 → 复制 → 开网页"前半段（不轮询、不改账户），
    /// 用来验证授权码自动复制与网页自动填充。参数 otc 用于测试带码链接，plain 用原始链接。
    /// </summary>
    private static async Task<int> LoginMsAsync(ModServices services, string mode)
    {
        var code = await ModAuthMs.RequestDeviceCodeAsync(
            services.Http, services.Config.MicrosoftClientId, CancellationToken.None);
        Console.WriteLine($"授权码：{code.UserCode}");

        var copied = await ModClipboard.SetTextAsync(null, code.UserCode);
        Console.WriteLine($"复制到剪贴板：{(copied ? "成功" : "失败")}");
        Console.WriteLine($"剪贴板回读：{await ModClipboard.ReadTextAsync(null)}");

        var url = mode == "plain" ? code.VerificationUri : ModAuthMs.DeviceCodeUrl(code);
        Console.WriteLine($"打开网页：{url}");
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"打开失败：{ex.Message}");
        }

        return 0;
    }

    /// <summary>无界面地走一遍"拖拽安装"：识别整合包 → 装原版/加载器 → 下整合包内容。</summary>
    private static async Task<int> InstallPackAsync(ModServices services, string path, string? name)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.Error.WriteLine("用法：Qingyao --install-pack <整合包.zip | .mrpack | 模组.jar> [实例名]");
            return 2;
        }

        Console.WriteLine($"识别：{path}");
        var pack = await ModPack.InspectAsync(path);
        if (!pack.Ok)
        {
            Console.Error.WriteLine($"识别失败：{pack.Message}");
            return 1;
        }

        Console.WriteLine($"{pack.SourceLabel}｜{pack.Name} {pack.Version}｜MC {pack.Minecraft}｜{pack.LoaderLabel}｜{pack.Files.Count} 个文件");
        foreach (var file in pack.Files.Take(10))
            Console.WriteLine($"  · {(file.Manual ? "需手动" : "自动")} {file.Label}");

        var progress = new Progress<InstallProgress>(p => Console.WriteLine($"[{p.Stage}] {p.Message}"));
        var result = await ModPack.InstallAsync(pack,
            string.IsNullOrWhiteSpace(name) ? pack.Name : name!, services.Config.GameRoot, progress,
            System.Threading.CancellationToken.None, services.Config.SelectedVersion);
        ModPack.Cleanup(pack);

        Console.WriteLine(result.Message);
        foreach (var note in result.Notes) Console.WriteLine($"  · {note}");
        return result.Ok ? 0 : 1;
    }

    private static void PrintCheck(ModServices services)
    {
        var cfg = services.Config;
        Console.WriteLine($"Qingyao {ModBase.AppVersion}（{ModBase.BuildTag}）");
        Console.WriteLine($"数据目录：{ModBase.DataDir}");
        Console.WriteLine($"配置文件：{ModBase.ConfigPath}");
        Console.WriteLine($"游戏目录：{cfg.GameRoot}");
        Console.WriteLine($"当前版本：{(string.IsNullOrWhiteSpace(cfg.SelectedVersion) ? "未选择" : cfg.SelectedVersion)}");
        var isolation = ModInstance.Mode(cfg);
        var isolationLabel = isolation switch
        {
            ModInstance.IsolationMode.None => "不隔离（所有版本共用）",
            ModInstance.IsolationMode.Mods => "仅隔离模组与配置",
            _ => "隔离所有实例",
        };
        Console.WriteLine($"实例隔离：{isolationLabel} → {ModInstance.Dir(cfg, cfg.SelectedVersion)}");
        var account = cfg.ActiveAccount;
        Console.WriteLine($"当前账户：{(account is null ? "未登录" : $"{account.Name}（{account.Mode}，{account.Uuid}）")}");
        Console.WriteLine($"内存：{cfg.MemoryMb} MB");

        var locals = services.Repository.GetLocalVersions(cfg.GameRoot);
        Console.WriteLine($"本机已装版本（{locals.Count}）：{string.Join("、", locals.Select(v => v.Id))}");

        var runtimes = ModJava.Detect(cfg.GameRoot, cfg.JavaPath);
        Console.WriteLine($"检测到 {runtimes.Count} 个 Java：");
        foreach (var runtime in runtimes)
            Console.WriteLine($"  Java {runtime.Major} · {runtime.Source}\n    {runtime.ExePath}");
    }

    /// <summary>
    /// 全量扫一遍所有实例的 mods：把不属于该实例加载器的 jar 改名成 .jar.disabled。
    /// 只改名不删除，随时能在模组列表里启用回来。
    /// </summary>
    private static int RepairMods(ModServices services)
    {
        var cfg = services.Config;
        var locals = services.Repository.GetLocalVersions(cfg.GameRoot);
        var total = 0;
        foreach (var version in locals)
        {
            var disabled = ModInstance.QuarantineIncompatible(cfg.GameRoot, version.Id);
            if (disabled.Count == 0) continue;
            total += disabled.Count;
            Console.WriteLine($"{version.Id}（{ModInstance.LoaderOf(cfg.GameRoot, version.Id)}）禁用 {disabled.Count} 个：");
            foreach (var item in disabled) Console.WriteLine($"  - {item}");
        }
        Console.WriteLine(total == 0
            ? "没有发现和实例加载器不兼容的模组。"
            : $"共禁用 {total} 个不兼容模组（只改名为 .jar.disabled，文件仍在原处）。");
        return 0;
    }

    private static async Task<int> InstallAsync(ModServices services, string versionId)    {
        if (string.IsNullOrWhiteSpace(versionId))
        {
            Console.Error.WriteLine("用法：Qingyao --install <版本号>");
            return 2;
        }

        var lastPercent = -1;
        var progress = new Progress<InstallProgress>(p =>
        {
            var percent = (int)(p.Fraction * 100);
            if (percent == lastPercent && p.Total > 0 && p.Done % 25 != 0) return;
            lastPercent = percent;
            Console.WriteLine($"[{p.Stage}] {p.Done}/{p.Total} ({percent}%) {p.Current}");
        });

        var detail = await services.Installer.InstallAsync(versionId, services.Config.GameRoot, progress, CancellationToken.None);
        Console.WriteLine($"完成：{versionId}，主类 {detail.MainClass}，库 {detail.Libraries.Count} 条，需要 Java {detail.JavaMajor}。");
        return 0;
    }

    private static async Task<int> LaunchAsync(ModServices services, string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId))
        {
            Console.Error.WriteLine("用法：Qingyao --launch <版本号>");
            return 2;
        }

        services.Config.SelectedVersion = versionId;
        var error = await ModLaunch.Shared.LaunchAsync(versionId);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        Console.WriteLine("已启动，按 Ctrl+C 结束观察。");
        var done = new TaskCompletionSource<int>();
        services.Game.Exited += code => done.TrySetResult(code);
        services.Game.LogReceived += line => Console.WriteLine(line);
        var exitCode = await done.Task;
        Console.WriteLine($"游戏退出，退出码 {exitCode}。");
        return 0;
    }
}
