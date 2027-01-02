using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;

namespace Qingyao;

/// <summary>全局服务容器（本版的依赖关系很浅，用一个单例容器比引入 DI 框架更清楚）。</summary>
public sealed class ModServices
{
    public static ModServices Shared { get; } = new();

    private readonly List<string> _recentLog = new();

    private ModServices()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        Http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"Qingyao/{ModBase.AppVersion} (Avalonia)");

        Config = ModConfig.Shared;
        Repository = new ModVersion(Http);
        Installer = new ModVersionInstaller(Http, Repository);
        Game = new ModGame();
        Game.LogReceived += line => AppendLog(line, fromGame: true);
        Game.Exited += code => GameExited?.Invoke(code);
    }

    public HttpClient Http { get; }
    public ModConfig Config { get; }
    public ModVersion Repository { get; }
    public ModVersionInstaller Installer { get; }
    public ModGame Game { get; }

    public event Action<string>? LogAppended;

    /// <summary>跟 LogAppended 同时发，多带一个「这行是游戏进程输出还是启动器自己写的」标记（启动日志窗口要按来源上色、补时间）。</summary>
    public event Action<string, bool>? LogLine;
    public event Action<int>? GameExited;

    public IReadOnlyList<string> RecentLog
    {
        get
        {
            lock (_recentLog) return _recentLog.ToArray();
        }
    }

    public void AppendLog(string line, bool fromGame = false)
    {
        lock (_recentLog)
        {
            _recentLog.Add(line);
            if (_recentLog.Count > 600) _recentLog.RemoveRange(0, _recentLog.Count - 600);
        }
        LogAppended?.Invoke(line);
        LogLine?.Invoke(line, fromGame);
    }

    public void ClearLog()
    {
        lock (_recentLog) _recentLog.Clear();
    }
}
