using System;
using System.Threading.Tasks;
using Qingyao.Minecraft;

namespace Qingyao.Core;

/// <summary>把「解析设置 → 选 Java → 拼命令 → 启动进程」串起来，首页和版本页共用同一套流程。</summary>
public sealed class LaunchCoordinator
{
    public static LaunchCoordinator Shared { get; } = new();

    private readonly AppServices _services = AppServices.Shared;

    /// <summary>启动游戏。成功返回 null，失败返回人话错误信息。</summary>
    public async Task<string?> LaunchAsync(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return "还没有选择版本：请先在「游戏版本下载」里安装并选中一个版本。";
        if (_services.Game.IsRunning) return "游戏已经在运行了。";

        var cfg = _services.Config;
        var account = cfg.ActiveAccount;
        if (account is null || string.IsNullOrWhiteSpace(account.Name))
            return "还没有账户：请在首页用离线登录创建一个用户名。";

        var gameRoot = cfg.GameRoot;
        var settings = LaunchSettingsResolver.Resolve(cfg, versionId);

        // 需要版本要求的 Java 大版本，才能挑对运行时
        VersionDetail detail;
        try
        {
            detail = await _services.Repository.LoadDetailAsync(gameRoot, versionId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return $"读取版本 {versionId} 失败：{ex.Message}";
        }

        JavaRuntime? java;
        if (!string.IsNullOrWhiteSpace(settings.JavaPath))
        {
            java = JavaDetector.Probe(settings.JavaPath, "用户指定");
            if (java is null) return $"指定的 Java 路径不可用：{settings.JavaPath}";
        }
        else
        {
            var runtimes = JavaDetector.Detect(gameRoot);
            java = JavaDetector.PickBest(runtimes, detail.JavaMajor);
            if (java is null)
                return $"没有检测到 Java。该版本需要 Java {detail.JavaMajor}，请到设置页手动指定 java 可执行文件。";
            _services.AppendLog($"自动选择 Java {java.Major}（{java.ExePath}），版本要求 Java {detail.JavaMajor}。");
            if (java.Major < detail.JavaMajor)
                return $"检测到的 Java {java.Major} 低于该版本要求的 Java {detail.JavaMajor}，请安装对应版本后在设置页指定。";
        }

        // 启动前检查客户端 jar
        var jar = System.IO.Path.Combine(gameRoot, "versions", versionId, versionId + ".jar");
        if (!System.IO.File.Exists(jar) && !System.IO.File.Exists(
                System.IO.Path.Combine(gameRoot, "versions", detail.VersionDirName, detail.VersionDirName + ".jar")))
        {
            return "这个版本还没装完整（缺少客户端 jar）：请到「游戏版本下载」重新安装一次。";
        }

        LaunchPlan plan;
        try
        {
            plan = await LaunchBuilder.BuildAsync(_services.Repository, gameRoot, versionId,
                account.Name, account.Uuid, settings.MemoryMb, java.ExePath, settings.JvmArguments).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return $"构造启动命令失败：{ex.Message}";
        }

        try
        {
            _services.Game.Start(plan);
            cfg.SelectedVersion = versionId;
            cfg.Save();
            return null;
        }
        catch (Exception ex)
        {
            return $"启动进程失败：{ex.Message}";
        }
    }
}
