using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
namespace Qingyao;

public partial class PageLoginAuthlib : Window
{
    private readonly ModServices _services = ModServices.Shared;
    private const string DefaultApiRoot = "https://littleskin.cn/api/yggdrasil";
    private bool _busy;
    private YggdrasilSession? _session;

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
            this.FindControl<StackPanel>("RoleGroup")!.IsVisible = false;
            var session = await ModAuthYggdrasil.LoginWithRolesAsync(
                _services.Http, apiText, user, password, CancellationToken.None);
            _session = session;

            // 只有一个角色：直接用它登录；多个角色：列出来让你挑
            if (session.Roles.Count <= 1)
            {
                var only = session.Roles[0];
                SetStatus($"正在用角色 {only.Name} 登录…");
                await FinishAsync(only);
                return;
            }

            RenderRoles(session);
            SetStatus($"这个账号下有 {session.Roles.Count} 个角色，选一个登录。");
            this.FindControl<TextBox>("PasswordBox")!.Text = "";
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

    /// <summary>PCL 的「选择游戏账户」：每个角色一行，点一下就切过去。</summary>
    private void RenderRoles(YggdrasilSession session)
    {
        var list = this.FindControl<StackPanel>("RoleList")!;
        list.Children.Clear();

        foreach (var role in session.Roles)
        {
            var isDefault = session.Selected is not null &&
                            string.Equals(session.Selected.Uuid, role.Uuid, StringComparison.OrdinalIgnoreCase);

            var avatar = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(6),
                Background = Res("QaSurface2Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = role.Name.Length > 0 ? role.Name[..1].ToUpperInvariant() : "?",
                    FontSize = 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            var nameLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            nameLine.Children.Add(new TextBlock { Text = role.Name, FontSize = 12.5 });
            if (isDefault)
                nameLine.Children.Add(new TextBlock
                {
                    Text = "上次使用",
                    FontSize = 10,
                    Classes = { "dim" },
                    VerticalAlignment = VerticalAlignment.Center,
                });
            text.Children.Add(nameLine);
            text.Children.Add(new TextBlock
            {
                Text = role.ShortUuid,
                FontSize = 10.5,
                Classes = { "dim" },
            });

            var chevron = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M3 2l4 4-4 4"),
                Width = 8,
                Height = 8,
                Stretch = Stretch.Uniform,
                Stroke = Res("QaMutedBrush"),
                StrokeThickness = 1.7,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 9 };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(chevron, 2);
            grid.Children.Add(avatar);
            grid.Children.Add(text);
            grid.Children.Add(chevron);

            var row = new Border
            {
                Child = grid,
                Padding = new Thickness(9, 7),
                CornerRadius = new CornerRadius(7),
                Background = Res("QaSurfaceBrush"),
                BorderBrush = Res("QaLineBrush"),
                BorderThickness = new Thickness(1),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            row.PointerEntered += (_, _) => row.Background = Res("QaHoverBrush");
            row.PointerExited += (_, _) => row.Background = Res("QaSurfaceBrush");
            row.PointerPressed += async (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                if (_busy) return;
                _busy = true;
                try
                {
                    await FinishAsync(role);
                }
                catch (Exception ex)
                {
                    SetStatus("切换角色失败：" + ex.Message);
                }
                finally
                {
                    _busy = false;
                }
            };
            list.Children.Add(row);
        }

        this.FindControl<StackPanel>("RoleGroup")!.IsVisible = true;
    }

    private async Task FinishAsync(YggdrasilRole role)
    {
        if (_session is null) return;

        SetStatus($"正在切到角色 {role.Name} …");
        var account = await ModAuthYggdrasil.PickRoleAsync(_services.Http, _session, role, CancellationToken.None);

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

    private static IBrush? Res(string key) => Application.Current?.Resources[key] as IBrush;
}
