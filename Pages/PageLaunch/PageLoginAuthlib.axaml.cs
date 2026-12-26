using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
namespace Qingyao;

public partial class PageLoginAuthlib : Window
{
    private readonly ModServices _services = ModServices.Shared;
    private const string DefaultApiRoot = "https://littleskin.cn/api/yggdrasil";
    private bool _busy;

    public AccountInfo? Result { get; private set; }

    public PageLoginAuthlib()
    {
        AvaloniaXamlLoader.Load(this);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        var apiBox = this.FindControl<TextBox>("ApiBox")!;
        var saved = _services.Config.Root["auth"]?["external_api_root"]?.ToString();
        apiBox.Text = string.IsNullOrWhiteSpace(saved) ? DefaultApiRoot : saved;

        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Close();

        var loginButton = this.FindControl<Button>("LoginButton")!;
        loginButton.Click += async (_, _) => await LoginAsync();

        this.FindControl<TextBox>("PasswordBox")!.KeyDown += async (_, args) =>
        {
            if (args.Key == Avalonia.Input.Key.Enter) await LoginAsync();
        };
    }

    private async Task LoginAsync()
    {
        if (_busy) return;

        var apiText = this.FindControl<TextBox>("ApiBox")!.Text?.Trim() ?? "";
        var user = this.FindControl<TextBox>("UserBox")!.Text?.Trim() ?? "";
        var password = this.FindControl<TextBox>("PasswordBox")!.Text ?? "";

        if (apiText.Length == 0)
        {
            SetStatus("请先填认证服务器地址，例如 https://littleskin.cn/api/yggdrasil");
            return;
        }
        if (user.Length == 0 || password.Length == 0)
        {
            SetStatus("邮箱 / 用户名和密码都要填。");
            return;
        }

        _busy = true;
        var button = this.FindControl<Button>("LoginButton")!;
        button.IsEnabled = false;
        try
        {
            SetStatus("正在连接认证服务器…");
            var account = await ModAuthYggdrasil.LoginAsync(_services.Http, apiText, user, password, CancellationToken.None);

            var config = _services.Config;
            if (config.Root["auth"] is not System.Text.Json.Nodes.JsonObject auth)
            {
                auth = new System.Text.Json.Nodes.JsonObject();
                config.Root["auth"] = auth;
            }
            auth["external_api_root"] = account.ApiRoot;
            config.Save();

            Result = config.SaveExternalAccount(
                account.ApiRoot, account.ServerName, account.Name, account.Uuid, account.AccessToken, account.ClientToken);

            this.FindControl<TextBox>("PasswordBox")!.Text = "";
            SetStatus($"登录成功：{account.Name}（{account.ServerName}），正在返回首页…");
            Close(Result);
        }
        catch (Exception ex)
        {
            SetStatus("登录失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            button.IsEnabled = true;
        }
    }

    private void SetStatus(string text)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(text));
            return;
        }
        var block = this.FindControl<TextBlock>("StatusText");
        if (block is not null) block.Text = text;
    }
}
