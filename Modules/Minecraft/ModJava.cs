using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Qingyao;

public sealed record JavaRuntime(string ExePath, int Major, string VersionText, string Source)
{
    public string Display => $"Java {Major} · {Source}";
}

/// <summary>
/// Java 探测：优先级 = 用户指定 → JAVA_HOME → Mojang 自带 runtime → 系统/发行版安装目录。
/// 只认真实执行 ``java -version`` 解析出来的大版本，不猜。
/// </summary>
public static class ModJava
{
    private static readonly Dictionary<string, JavaRuntime?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock = new();

    private static string ExeName => OperatingSystem.IsWindows() ? "java.exe" : "java";

    public static IReadOnlyList<JavaRuntime> Detect(string? gameRoot = null, string? configured = null)
    {
        var result = new List<JavaRuntime>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, source) in Candidates(gameRoot, configured))
        {
            if (!seen.Add(path)) continue;
            var runtime = Probe(path, source);
            if (runtime is not null) result.Add(runtime);
        }

        return result.OrderByDescending(r => r.Major).ToList();
    }

    public static JavaRuntime? PickBest(IEnumerable<JavaRuntime> runtimes, int requiredMajor)
    {
        var list = runtimes.ToList();
        if (list.Count == 0) return null;
        // 优先与版本要求一致的大版本，其次取不低于要求的最低版本，最后兜底最高版本
        var exact = list.Where(r => r.Major == requiredMajor)
            .OrderByDescending(r => r.VersionText, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (exact is not null) return exact;

        var higher = list.Where(r => r.Major > requiredMajor).OrderBy(r => r.Major).FirstOrDefault();
        if (higher is not null) return higher;

        return list.OrderByDescending(r => r.Major).First();
    }

    private static IEnumerable<(string Path, string Source)> Candidates(string? gameRoot, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var clean = configured.Trim().Trim('"');
            yield return (NormalizeExe(clean), ModLang.T("java.source.user"));
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
            yield return (Path.Combine(javaHome, "bin", ExeName), "JAVA_HOME");

        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            var runtimeRoot = Path.Combine(gameRoot, "runtime");
            foreach (var exe in FindJavaUnder(runtimeRoot, depth: 6))
                yield return (exe, exe.Contains("qingyao-java-", StringComparison.OrdinalIgnoreCase)
                    ? ModLang.T("java.source.preset")
                    : ModLang.T("java.source.bundled"));
        }

        foreach (var exe in SystemCandidates())
            yield return (exe, ModLang.T("java.source.system"));
    }

    private static IEnumerable<string> SystemCandidates()
    {
        if (OperatingSystem.IsMacOS())
        {
            foreach (var dir in new[]
                     {
                         "/Library/Java/JavaVirtualMachines",
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                             "Library", "Java", "JavaVirtualMachines"),
                     })
            {
                foreach (var home in JvmHomes(dir)) yield return Path.Combine(home, "bin", ExeName);
            }

            foreach (var pattern in new[]
                     {
                         "/opt/homebrew/opt/openjdk*/bin",
                         "/usr/local/opt/openjdk*/bin",
                         "/Library/Java/JavaVirtualMachines/*/Contents/Home/bin",
                     })
            {
                foreach (var exe in Glob(pattern + "/" + ExeName)) yield return exe;
            }

            // brew cellar 里按版本摆放的目录
            foreach (var exe in Glob("/opt/homebrew/Cellar/openjdk*/*/bin/java")) yield return exe;
            foreach (var exe in Glob("/Library/Internet Plug-Ins/JavaAppletPlugin.plugin/Contents/Home/bin/java")) yield return exe;
            yield return "/usr/bin/java";
        }
        else if (OperatingSystem.IsWindows())
        {
            var roots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Java"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Java"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Eclipse Adoptium"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Zulu"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Amazon Corretto"),
            };
            foreach (var root in roots)
            {
                foreach (var exe in FindJavaUnder(root, depth: 4))
                    yield return exe;
            }
        }
        else
        {
            foreach (var pattern in new[]
                     {
                         "/usr/lib/jvm/*/bin/java",
                         "/usr/java/*/bin/java",
                         "/opt/*/bin/java",
                     })
            {
                foreach (var exe in Glob(pattern)) yield return exe;
            }
            yield return "/usr/bin/java";
        }
    }

    private static IEnumerable<string> JvmHomes(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var home = Path.Combine(sub, "Contents", "Home");
            if (File.Exists(Path.Combine(home, "bin", ExeName))) yield return home;
            else if (File.Exists(Path.Combine(sub, "bin", ExeName))) yield return sub;
        }
    }

    private static IEnumerable<string> FindJavaUnder(string root, int depth)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
        var stack = new Stack<(string Dir, int Level)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (dir, level) = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir, ExeName); }
            catch { continue; }
            foreach (var f in files) yield return f;
            if (level >= depth) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch { continue; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name is "cache" or "log_configs") continue;
                stack.Push((s, level + 1));
            }
        }
    }

    private static IEnumerable<string> Glob(string pattern)
    {
        var dir = Path.GetDirectoryName(pattern);
        var file = Path.GetFileName(pattern);
        if (dir is null || !Directory.Exists(dir)) yield break;
        string[] matches;
        try { matches = Directory.GetFiles(dir, file); }
        catch { yield break; }
        foreach (var m in matches) yield return m;
    }

    private static string NormalizeExe(string path)
    {
        if (Directory.Exists(path))
        {
            var asBundle = Path.Combine(path, "Contents", "Home", "bin", ExeName);
            if (File.Exists(asBundle)) return asBundle;
            var asHome = Path.Combine(path, "bin", ExeName);
            if (File.Exists(asHome)) return asHome;
        }
        return path;
    }

    public static JavaRuntime? Probe(string exePath, string source = "")
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        lock (CacheLock)
        {
            if (Cache.TryGetValue(exePath, out var cached)) return cached;
        }

        JavaRuntime? runtime = null;
        try
        {
            if (!File.Exists(exePath))
            {
                lock (CacheLock) Cache[exePath] = null;
                return null;
            }
            var psi = new ProcessStartInfo(exePath, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                lock (CacheLock) Cache[exePath] = null;
                return null;
            }
            var err = proc.StandardError.ReadToEnd();
            var outp = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(); } catch { }
            }

            var text = string.IsNullOrWhiteSpace(err) ? outp : err;
            var match = Regex.Match(text, "version \"(\\d+)(?:\\.(\\d+))?");
            if (match.Success)
            {
                var major = int.Parse(match.Groups[1].Value);
                if (major == 1 && match.Groups[2].Success) major = int.Parse(match.Groups[2].Value);
                var firstLine = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                runtime = new JavaRuntime(exePath, major, firstLine, source);
            }
        }
        catch
        {
            runtime = null;
        }

        lock (CacheLock) Cache[exePath] = runtime;
        return runtime;
    }
}
