using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;

namespace Qingyao.Core;

/// <summary>全局服务容器（本版的依赖关系很浅，用一个单例容器比引入 DI 框架更清楚）。</summary>
public sealed class AppServices
{
    public static AppServices Shared { get; } = new();

    private readonly List<string> _recentLog = new();

    private AppServices()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        Http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"Qingyao/{AppPaths.AppVersion} (Avalonia)");

        Config = ConfigStore.Shared;
        Repository = new Minecraft.VersionRepository(Http);
        Installer = new Minecraft.VersionInstaller(Http, Repository);
        Game = new Minecraft.GameSession();
        Game.LogReceived += line => AppendLog(line);
        Game.Exited += code => GameExited?.Invoke(code);
    }

    public HttpClient Http { get; }
    public ConfigStore Config { get; }
    public Minecraft.VersionRepository Repository { get; }
    public Minecraft.VersionInstaller Installer { get; }
    public Minecraft.GameSession Game { get; }

    public event Action<string>? LogAppended;
    public event Action<int>? GameExited;

    public IReadOnlyList<string> RecentLog
    {
        get
        {
            lock (_recentLog) return _recentLog.ToArray();
        }
    }

    public void AppendLog(string line)
    {
        lock (_recentLog)
        {
            _recentLog.Add(line);
            if (_recentLog.Count > 600) _recentLog.RemoveRange(0, _recentLog.Count - 600);
        }
        LogAppended?.Invoke(line);
    }

    public void ClearLog()
    {
        lock (_recentLog) _recentLog.Clear();
    }
}
