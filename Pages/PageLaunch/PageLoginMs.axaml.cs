using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
namespace Qingyao;

// 启动器内置的正版登录对话框（不另开窗口）：由 WinMain 的模态层托起，形如 PCL 的那张小窗口。
public partial class PageLoginMs : UserControl
{
    private readonly ModServices _services = ModServices.Shared;
    private CancellationTokenSource? _cts;
    private DeviceCodeInfo? _deviceCode;
    private bool _running;
    private bool _wired;

    public AccountInfo? Result { get; private set; }
    public string? ErrorMessage { get; private set; }

    // 登录成功传账户；取消传 null。宿主收到后收起对话框。
    public event EventHandler<AccountInfo?>? Completed;

    public PageLoginMs()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public void Start()
    {
        if (!_wired)
        {
            this.FindControl<Button>("CancelButton")!.Click += (_, _) => Finish(null);
            this.FindControl<Button>("ReopenButton")!.Click += (_, _) => OpenBrowser();
            this.FindControl<Button>("CopyCodeButton")!.Click += async (_, _) => await CopyCodeAsync(true);
            _wired = true;
        }

        _ = StartAsync();
    }

    // 宿主收起对话框时调用，结束后台轮询。
    public void Stop()
    {
        _cts?.Cancel();
    }

    private void Finish(AccountInfo? account)
    {
        _cts?.Cancel();
        Result = account;
        Completed?.Invoke(this, account);
    }

    private async Task StartAsync()
    {
        if (_running) return;
        _running = true;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            SetStatus("正在向微软申请授权码…");
            _deviceCode = await ModAuthMs.RequestDeviceCodeAsync(_services.Http, _services.Config.MicrosoftClientId, ct);
            ShowCode(_deviceCode.UserCode);
            this.FindControl<TextBlock>("AltText")!.Text =
                $"你也可以用其他设备打开 {_deviceCode.VerificationUri} 并输入上述授权码。";
            SetStatus("登录网页会自动打开并填好授权码，点「允许存取」后登录微软账号，这里会等待结果。");

            await CopyCodeAsync(false);   // PCL 的做法：拿到码就自动复制
            OpenBrowser();

            var token = await ModAuthMs.PollForTokenAsync(
                _services.Http, _services.Config.MicrosoftClientId, _deviceCode, SetStatus, ct);

            if (token is null)
            {
                SetStatus("你在微软页面取消了授权，点「取消」退出后可以再登录一次。");
                return;
            }

            var account = await ModAuthMs.AuthenticateMinecraftAsync(
                _services.Http, token.Value.AccessToken, token.Value.RefreshToken, SetStatus, ct);

            var saved = _services.Config.SaveMicrosoftAccount(
                account.Name, account.Uuid, account.AccessToken, account.RefreshToken, account.ExpiresAtUnix, account.Xuid);

            SetStatus($"登录成功：{account.Name}。");
            Finish(saved);
        }
        catch (OperationCanceledException)
        {
            SetStatus("已取消。");
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            SetStatus("登录失败：" + ex.Message);
        }
        finally
        {
            _running = false;
        }
    }

    // 正文里那句「请在网页中输入授权码 XXXX（已自动复制）」：码单独加粗，便于一眼找到
    private void ShowCode(string code)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowCode(code));
            return;
        }

        var block = this.FindControl<TextBlock>("StepText");
        if (block is null) return;
        block.Inlines ??= new InlineCollection();
        block.Inlines.Clear();
        block.Inlines.Add(new Run { Text = "登录网页将自动开启，并把授权码替你填好： " });
        block.Inlines.Add(new Run
        {
            Text = code,
            FontWeight = FontWeight.SemiBold,
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
        });
        block.Inlines.Add(new Run { Text = "（已复制到剪贴板，也已填入网页）。" });
    }

    // 复制要放在 UI 线程做（登录链路里用了 ConfigureAwait(false)），并回读校验一次，
    // 剪贴板偶尔被别的程序占着，失败了重试几次。
    private async Task<bool> CopyCodeAsync(bool announce)
    {
        var code = _deviceCode?.UserCode;
        if (string.IsNullOrEmpty(code)) return false;

        var ok = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return false;
            for (var i = 0; i < 3; i++)
            {
                try
                {
                    await clipboard.SetTextAsync(code);
                    var back = await clipboard.TryGetTextAsync();
                    if (string.Equals(back, code, StringComparison.Ordinal)) return true;
                }
                catch { /* 剪贴板被占用，等一下再试 */ }
                await Task.Delay(120);
            }
            return false;
        });

        if (announce)
            SetStatus(ok ? "授权码已再次复制到剪贴板。" : "复制失败，请手动选中上面的授权码复制。");
        return ok;
    }

    private void OpenBrowser()
    {
        var url = ModAuthMs.DeviceCodeUrl(_deviceCode);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus($"自动打开浏览器失败，请手动访问 {url} 并输入 {_deviceCode?.UserCode}。（{ex.Message}）");
        }
    }

    private void SetStatus(string text)
    {
        // 登录链路里用了 ConfigureAwait(false)，进度回调可能来自线程池，必须切回 UI 线程再改控件。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetStatus(text));
            return;
        }
        var block = this.FindControl<TextBlock>("StatusText");
        if (block is not null) block.Text = text;
    }
}
