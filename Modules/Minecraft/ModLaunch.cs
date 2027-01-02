using System;
using System.Collections.Generic;
using System.Linq;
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
                var injectorJar = await ModAuthInjector.EnsureAsync(_services.Http, gameRoot, line => _services.AppendLog(line), System.Threading.CancellationToken.None).ConfigureAwait(false);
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

        // 启动前检查客户端 jar：Fabric/Forge/NeoForge 实例自己没有 jar，
        // jar 在 inheritsFrom 指向的父版本目录里，要沿继承链找
        var jar = ModVersion.ResolveClientJar(gameRoot, versionId)
                  ?? ModVersion.ResolveClientJar(gameRoot, detail.VersionDirName);
        if (jar is null)
        {
            return "这个版本还没装完整（缺少客户端 jar）：请到「游戏版本下载」重新安装一次。";
        }

        // 版本隔离：按「设置 · 启动 · 默认实例隔离」算游戏目录。
        // 不隔离 → 直接用启动器文件夹；隔离所有实例 → versions/<版本>；
        // 仅隔离模组与配置 → 仍是 versions/<版本>，但存档等用链接共用。
        ModInstance.EnsureSeeded(cfg, versionId);
        ModInstance.EnsureShared(cfg, versionId);
        var instanceDir = ModInstance.Dir(cfg, versionId);

        // 模组前置预检：缺前置时 Fabric 会直接崩在加载阶段（界面上只看到「退出码 1」），
        // 所以启动前先扫一遍 mods，能自动补装就补，补不上就把缺什么讲清楚。
        var depError = await EnsureModDependenciesAsync(gameRoot, versionId, instanceDir).ConfigureAwait(false);
        if (depError is not null) return depError;

        // ---- 设置 · 启动：这些选项直接进 java 命令 ----
        var extraFlags = new List<string>();
        switch (cfg.Text("java", "launch", "ip_preference"))
        {
            case "ipv4": extraFlags.Add("-Djava.net.preferIPv4Stack=true"); break;
            case "ipv6": extraFlags.Add("-Djava.net.preferIPv6Addresses=true"); break;
        }
        var jvmArgs = string.Join(' ', extraFlags);
        if (settings.JvmArguments.Length > 0)
            jvmArgs = jvmArgs.Length > 0 ? jvmArgs + " " + settings.JvmArguments : settings.JvmArguments;

        // 锁定内存分配：-Xms 跟 -Xmx 一样大
        var initialMemory = settings.InitialMemoryMb;
        if (cfg.Flag(false, "launch", "lock_memory")) initialMemory = settings.MemoryMb;

        var gameArgs = ModLaunchSettings.QuickPlayArguments(settings.Server, detail.JavaMajor);
        foreach (var extra in cfg.Text("", "launch", "game_arguments")
                     .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            gameArgs.Add(extra);

        LaunchPlan plan;
        try
        {
            plan = await ModLaunchBuilder.BuildAsync(_services.Repository, gameRoot, versionId,
                account.Name, account.Uuid, settings.MemoryMb, java.ExePath, jvmArgs,
                accessToken, userType, xuid, preJvm,
                initialMemory, settings.WindowTitle, gameArgs, instanceDir).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return $"构造启动命令失败：{ex.Message}";
        }

        // 启动前执行命令（设置 · 启动 · 高级）
        var preCommand = cfg.Text("", "launch", "pre_command").Trim();
        if (preCommand.Length > 0)
        {
            try
            {
                _services.AppendLog($"执行启动前命令：{preCommand}");
                var psi = OperatingSystem.IsWindows()
                    ? new System.Diagnostics.ProcessStartInfo("cmd", "/c " + preCommand)
                    : new System.Diagnostics.ProcessStartInfo("/bin/sh", "-c " + preCommand);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using var prep = System.Diagnostics.Process.Start(psi);
                prep?.WaitForExit(15000);
            }
            catch (Exception ex)
            {
                _services.AppendLog($"启动前命令没有执行成功：{ex.Message}");
            }
        }

        try
        {
            _services.AppendLog($"正在启动 {versionId} …");
            _services.Game.Start(plan);
            ApplyProcessPriority(cfg.Text("normal", "launch", "priority"));
            ModLaunchBehavior.NotifyStarted(cfg.Text("keep", "launch", "launcher_visibility"));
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

    /// <summary>进程优先级：macOS / Linux 用 renice 调低（高优先级需要权限，失败就当没设）。</summary>
    private void ApplyProcessPriority(string mode)
    {
        if (mode is not ("low" or "high")) return;
        var pid = _services.Game.Pid;
        if (pid is null) return;
        try
        {
            var nice = mode == "low" ? "10" : "-5";
            var psi = new System.Diagnostics.ProcessStartInfo("renice", $"{nice} -p {pid}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            System.Diagnostics.Process.Start(psi)?.WaitForExit(2000);
        }
        catch
        {
            // 权限不够就保持默认优先级
        }
    }

    /// <summary>
    /// 启动前把实例的模组前置补齐。返回 null 表示可以继续启动，否则是人话错误信息。
    /// 只处理 Fabric 系（读 fabric.mod.json）；Forge/NeoForge 的依赖交给加载器自己报。
    /// </summary>
    private async Task<string?> EnsureModDependenciesAsync(string gameRoot, string versionId, string instanceDir)
    {
        var modsDir = System.IO.Path.Combine(instanceDir, "mods");
        ModDepCheck check;
        try
        {
            check = ModModDeps.Scan(modsDir);
        }
        catch
        {
            return null; // 扫不动就按原来的方式启动，别拦着人
        }
        if (check.Missing.Count == 0) return null;

        var loader = "";
        var mcVersion = versionId;
        try
        {
            var versionsDir = System.IO.Path.Combine(gameRoot, "versions");
            var jsonPath = System.IO.Path.Combine(versionsDir, versionId, versionId + ".json");
            if (System.IO.File.Exists(jsonPath))
            {
                var text = System.IO.File.ReadAllText(jsonPath);
                loader = ModVersion.DetectLoader(text, versionId);
            }

            // 前置文件的筛选要用真正的 Minecraft 版本（Fabric 实例继承 26.4 这种父版本）
            var current = versionId;
            for (var i = 0; i < 6; i++)
            {
                var json = System.IO.Path.Combine(versionsDir, current, current + ".json");
                if (!System.IO.File.Exists(json)) break;
                var node = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(json))
                    as System.Text.Json.Nodes.JsonObject;
                var parent = node?["inheritsFrom"]?.ToString();
                if (string.IsNullOrWhiteSpace(parent)) break;
                current = parent!;
            }
            mcVersion = current;
        }
        catch
        {
            // 判不出来就用实例名
        }

        if (loader is "forge" or "neoforge") return null;

        _services.AppendLog($"实例 {versionId} 缺 {check.Missing.Count} 个模组前置：{ModModDeps.Describe(check.Missing)}，正在自动补装…");
        var (installed, failed) = await ModModDeps
            .AutoInstallAsync(check.Missing, modsDir, mcVersion, loader.Length > 0 ? loader : "fabric")
            .ConfigureAwait(false);

        if (installed.Count > 0)
            _services.AppendLog($"已自动装上前置：{string.Join("、", installed)}");

        if (failed.Count == 0) return null;

        var missingText = ModModDeps.Describe(check.Missing.Where(m => failed.Contains(m.ModId)).ToList());
        return $"缺模组前置：{missingText}。启动器没能自动装上，请到「游戏版本下载 → 模组」里搜到它装进这个实例。";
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

/// <summary>游戏进程刚起来时的通知：设置 · 启动 里的「启动器可见性」靠它落地。</summary>
public static class ModLaunchBehavior
{
    /// <summary>参数是 keep / minimize / hide。</summary>
    public static event Action<string>? Started;

    public static void NotifyStarted(string mode) => Started?.Invoke(mode);
}
