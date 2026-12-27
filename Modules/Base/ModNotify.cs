using System;

namespace Qingyao;

/// <summary>通知的四种脸色（勾 / i / 感叹号）。</summary>
public enum NotifyKind
{
    Success,
    Info,
    Warning,
    Error,
}

public sealed record NotifyItem(Guid Id, NotifyKind Kind, string Title, string Detail, DateTime At);

/// <summary>
/// 照着 PCL CE 做的通知中心：所有「装完了 / 失败了 / 登录成功」这类结果都从这里发一条，
/// 由主窗口右下角的通知层负责显示（旧的往上顶，新的出现在固定位置）。
/// </summary>
public static class ModNotify
{
    /// <summary>新通知。订阅方（主窗口通知层）负责画出来。</summary>
    public static event Action<NotifyItem>? Posted;

    public static NotifyItem Success(string title, string detail = "") =>
        Send(NotifyKind.Success, title, detail);

    public static NotifyItem Info(string title, string detail = "") =>
        Send(NotifyKind.Info, title, detail);

    public static NotifyItem Warning(string title, string detail = "") =>
        Send(NotifyKind.Warning, title, detail);

    public static NotifyItem Error(string title, string detail = "") =>
        Send(NotifyKind.Error, title, detail);

    private static NotifyItem Send(NotifyKind kind, string title, string detail)
    {
        var item = new NotifyItem(Guid.NewGuid(), kind, title ?? "", detail ?? "", DateTime.Now);
        try { Posted?.Invoke(item); } catch { /* 通知失败不能影响调用方 */ }
        return item;
    }
}
