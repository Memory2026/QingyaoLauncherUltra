using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
namespace Qingyao;

public partial class PageLoginAuthlib : UserControl, IBuiltinModal
{
    private readonly ModServices _services = ModServices.Shared;
    private const string DefaultApiRoot = "https://littleskin.cn/api/yggdrasil";
    private bool _busy;
    private bool _wired;
    private bool _closed;
    private bool _awaitingSave;
    private string _pendingApiRoot = "";
    private string _pendingUser = "";
    private string _pendingPassword = "";
    private string _pendingServerName = "";
    private YggdrasilSession? _session;

    public AccountInfo? Result { get; private set; }

    // 登录成功传账户；取消传 null。宿主收到后收起对话框。
    public event EventHandler<AccountInfo?>? Completed;

    public PageLoginAuthlib()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public void Start()
    {
        if (!_wired)
        {
            var apiBox = this.FindControl<TextBox>("ApiBox")!;
            var saved = _services.Config.Root["auth"]?["external_api_root"]?.ToString();
            apiBox.Text = string.IsNullOrWhiteSpace(saved) ? DefaultApiRoot : saved;

            this.FindControl<Button>("CancelButton")!.Click += (_, _) => Cancel();
            this.FindControl<Button>("CloseButton")!.Click += (_, _) => Cancel();

            var loginButton = this.FindControl<Button>("LoginButton")!;
            loginButton.Click += async (_, _) => await LoginAsync();

            this.FindControl<TextBox>("PasswordBox")!.KeyDown += async (_, args) =>
            {
                if (args.Key == Avalonia.Input.Key.Enter) await LoginAsync();
            };

            // 邮箱 / 用户名右侧的下拉菜单：列出保存过的账户，点一个自动填入并登录
            this.FindControl<Button>("SavedAccountsButton")!.Flyout = BuildSavedAccountsMenu();

            this.FindControl<Button>("SaveAccountButton")!.Click += (_, _) => ResolveSavePrompt(true);
            this.FindControl<Button>("DontSaveButton")!.Click += (_, _) => ResolveSavePrompt(false);
            _wired = true;
        }

        this.FindControl<TextBox>("UserBox")?.Focus();
    }

    // 按 Esc 或点取消 / 关闭：清掉密码并通知宿主收起浮层；保存询问阶段按 Esc 等于「不保存」，登录结果照常保留
    public void Cancel()
    {
        if (_awaitingSave)
        {
            ResolveSavePrompt(false);
            return;
        }
        if (_closed) return;
        _closed = true;
        _pendingPassword = "";
        this.FindControl<TextBox>("PasswordBox")!.Text = "";
        Completed?.Invoke(this, null);
    }

    private MenuFlyout BuildSavedAccountsMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var saved = ModSavedLogins.List(_services.Config);
        if (saved.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "还没有保存的账户信息", IsEnabled = false });
            return menu;
        }
        foreach (var entry in saved)
        {
            var item = entry;
            var menuItem = new MenuItem { Header = SavedLoginLabel(item) };
            menuItem.Click += async (_, _) => await UseSavedLoginAsync(item);
            menu.Items.Add(menuItem);
        }
        return menu;
    }

    private static string SavedLoginLabel(SavedLogin entry)
    {
        var server = entry.ServerName;
        if (string.IsNullOrWhiteSpace(server))
        {
            try { server = new Uri(entry.ApiRoot).Host; }
            catch { server = ""; }
        }
        return string.IsNullOrWhiteSpace(server) ? entry.Username : $"{entry.Username} · {server}";
    }

    /// <summary>从下拉菜单选了保存过的账户：填好 API Root、用户名、密码并直接自动登录。</summary>
    private async Task UseSavedLoginAsync(SavedLogin entry)
    {
        if (_busy || _closed || _awaitingSave) return;

        this.FindControl<TextBox>("ApiBox")!.Text = entry.ApiRoot;
        this.FindControl<TextBox>("UserBox")!.Text = entry.Username;

        var password = ModSavedLogins.DecryptPassword(_services.Config, entry.ApiRoot, entry.Username);
        var passwordBox = this.FindControl<TextBox>("PasswordBox")!;
        if (string.IsNullOrEmpty(password))
        {
            passwordBox.Text = "";
            SetStatus("已填入保存的账户，但本机密钥无法解密密码，请重新输入密码。");
            passwordBox.Focus();
            return;
        }
        passwordBox.Text = password;
        await LoginAsync();
    }

    private async Task LoginAsync()
    {
        if (_busy || _closed) return;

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
        _pendingApiRoot = apiText;
        _pendingUser = user;
        _pendingPassword = password;
        _pendingServerName = "";
        try
        {
            SetStatus("正在连接认证服务器…");
            this.FindControl<StackPanel>("RoleGroup")!.IsVisible = false;
            var session = await ModAuthYggdrasil.LoginWithRolesAsync(
                _services.Http, apiText, user, password, CancellationToken.None);
            if (_closed) return;
            _session = session;
            _pendingApiRoot = session.ApiRoot;
            _pendingServerName = session.ServerName;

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
            if (_closed) return;
            _pendingPassword = "";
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

            var fallback = new TextBlock
            {
                Text = role.Name.Length > 0 ? role.Name[..1].ToUpperInvariant() : "?",
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var avatarImage = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(avatarImage, BitmapInterpolationMode.None);
            var avatar = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = Res("QaSurface2Brush"),
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Grid { Children = { fallback, avatarImage } },
            };
            _ = FillRoleAvatarAsync(avatarImage, fallback, session.ApiRoot, role.Uuid);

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

    /// <summary>把角色卡片左侧的首字母占位换成该角色在认证服务器上所用皮肤的头像；拿不到就保留首字母。</summary>
    private async Task FillRoleAvatarAsync(Image image, TextBlock fallback, string apiRoot, string uuid)
    {
        try
        {
            var head = await ModSkin.ResolveYggdrasilHeadAsync(_services.Http, apiRoot, uuid);
            if (head is null) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                image.Source = head;
                fallback.IsVisible = false;
            });
        }
        catch
        {
            // 网络不通或服务器没给皮肤就保留首字母占位
        }
    }

    private async Task FinishAsync(YggdrasilRole role)
    {
        if (_session is null || _closed) return;

        SetStatus($"正在切到角色 {role.Name} …");
        var account = await ModAuthYggdrasil.PickRoleAsync(_services.Http, _session, role, CancellationToken.None);
        if (_closed) return;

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
        _pendingApiRoot = account.ApiRoot;
        _pendingServerName = account.ServerName;

        this.FindControl<TextBox>("PasswordBox")!.Text = "";
        SetStatus($"登录成功：{account.Name}（{account.ServerName}）");
        ShowSavePrompt();
    }

    /// <summary>每次登录成功后都询问一次是否保存账户信息，选完才关闭对话框。</summary>
    private void ShowSavePrompt()
    {
        if (_closed) return;
        _awaitingSave = true;
        var panel = this.FindControl<Border>("SavePromptPanel");
        if (panel is not null) panel.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => this.FindControl<Button>("SaveAccountButton")?.Focus(),
            Avalonia.Threading.DispatcherPriority.Input);
    }

    private void ResolveSavePrompt(bool save)
    {
        if (!_awaitingSave || _closed) return;
        _awaitingSave = false;
        var panel = this.FindControl<Border>("SavePromptPanel");
        if (panel is not null) panel.IsVisible = false;

        if (save && _pendingPassword.Length > 0)
            ModSavedLogins.Save(_services.Config, _pendingApiRoot, _pendingUser, _pendingPassword, _pendingServerName);
        else if (!save)
            ModSavedLogins.Remove(_services.Config, _pendingApiRoot, _pendingUser);

        Complete(Result);
    }

    private void Complete(AccountInfo? account)
    {
        if (_closed) return;
        _closed = true;
        _pendingPassword = "";
        this.FindControl<TextBox>("PasswordBox")!.Text = "";
        Completed?.Invoke(this, account);
    }

    private void SetStatus(string text)
    {
        if (_closed) return;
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
