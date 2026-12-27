using System;
using System.Threading.Tasks;
namespace Qingyao;

/// <summary>把「解析设置 → 选 Java → 拼命令 → 启动进程」串起来，首页和版本页共用同一套流程。</summary>
public sealed class ModLaunch
{
    public static ModLaunch Shared { get; } = new();

    private readonly ModServices _services = ModServices.Shared;

    /// <summary>启动游戏。成功返回 null，失败返回人话错误信息。</summary>
    public async Task<string?> LaunchAsync(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return "还没有选择版本：请先在「游戏版本下载」里安装并选中一个版本。";
        if (_services.Game.IsRunning) return "游戏已经在运行了。";

        var cfg = _services.Config;
        var account = cfg.ActiveAccount;
        if (account is null || string.IsNullOrWhiteSpace(account.Name))
            return "还没有账户：请在首页用离线登录 / 正版登录 / 外置登录创建一个账户。";

        var gameRoot = cfg.GameRoot;
        var settings = ModLaunchSettings.Resolve(cfg, versionId);

        // 按账户类型准备登录凭据
        var credential = cfg.Credential(account.Id);
        var accessToken = "0";
        var userType = "legacy";
        var xuid = "0";
        var preJvm = new System.Collections.Generic.List<string>();

        if (credential is { Mode: "msa" })
        {
            try
            {
                accessToken = await EnsureMicrosoftTokenAsync(credential).ConfigureAwait(false);
                userType = "msa";
                xuid = string.IsNullOrEmpty(credential.Xuid) ? "0" : credential.Xuid;
            }
            catch (Exception ex)
            {
                return $"正版账户的令牌不可用：{ex.Message}";
            }
        }
        else if (credential is { Mode: "external" })
        {
            if (string.IsNullOrEmpty(credential.AccessToken) || string.IsNullOrEmpty(credential.ApiRoot))
                return "外置账户的凭据不完整：请重新「外置登录」一次。";

            try
            {
                var injectorJar = await ModAuthInjector.EnsureAsync(_services.Http, gameRoot, _services.AppendLog, System.Threading.CancellationToken.None).ConfigureAwait(false);
                preJvm.Add($"-javaagent:{injectorJar}={credential.ApiRoot}");
            }
            catch (Exception ex)
            {
                return $"准备 authlib-injector 失败：{ex.Message}";
            }

            accessToken = credential.AccessToken;
            userType = "mojang";
        }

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
            java = ModJava.Probe(settings.JavaPath, "用户指定");
            if (java is null) return $"指定的 Java 路径不可用：{settings.JavaPath}";
        }
        else
        {
            var runtimes = ModJava.Detect(gameRoot);
            java = ModJava.PickBest(runtimes, detail.JavaMajor);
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

        // 版本隔离：这个版本的游戏目录是 versions/<版本>，第一次用时把老内容复制进去
        ModInstance.EnsureSeeded(cfg, versionId);
        var instanceDir = ModInstance.Dir(gameRoot, versionId);

        LaunchPlan plan;
        try
        {
            var quickPlay = ModLaunchSettings.QuickPlayArguments(settings.Server, detail.JavaMajor);
            plan = await ModLaunchBuilder.BuildAsync(_services.Repository, gameRoot, versionId,
                account.Name, account.Uuid, settings.MemoryMb, java.ExePath, settings.JvmArguments,
                accessToken, userType, xuid, preJvm,
                settings.InitialMemoryMb, settings.WindowTitle, quickPlay, instanceDir).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return $"构造启动命令失败：{ex.Message}";
        }

        try
        {
            _services.Game.Start(plan);
            cfg.SelectedVersion = versionId;
            ModInstance.EnsureCurrent(cfg);
            ModLaunchSettings.BumpLaunchCount(cfg, versionId);
            cfg.Save();
            return null;
        }
        catch (Exception ex)
        {
            return $"启动进程失败：{ex.Message}";
        }
    }

    /// <summary>微软令牌过期时用刷新令牌自动续期，并把新的 Minecraft 令牌写回配置。</summary>
    private async Task<string> EnsureMicrosoftTokenAsync(AccountCredential credential)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (credential.AccessToken.Length > 0 && credential.ExpiresAt - now > 300)
            return credential.AccessToken;

        if (string.IsNullOrEmpty(credential.RefreshToken))
            throw new InvalidOperationException("没有可用的刷新令牌，请重新用「正版登录」登录一次。");

        var clientId = _services.Config.MicrosoftClientId;
        var refreshed = await ModAuthMs.RefreshAsync(_services.Http, clientId, credential.RefreshToken, System.Threading.CancellationToken.None).ConfigureAwait(false);
        var account = await ModAuthMs.AuthenticateMinecraftAsync(_services.Http, refreshed.AccessToken, refreshed.RefreshToken, null, System.Threading.CancellationToken.None).ConfigureAwait(false);
        _services.Config.UpdateMicrosoftToken(credential.Id, account.AccessToken, account.ExpiresAtUnix, account.RefreshToken);
        _services.AppendLog($"微软令牌已自动续期（{account.Name}）。");
        return account.AccessToken;
    }
}
