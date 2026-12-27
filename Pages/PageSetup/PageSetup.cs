using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置页：左边二级导航（游戏 / 工具 / 启动器 / 关于 四组 11 项），右边白卡内容。
/// 版式照 PCL-CE，配色仍用启动器自己的黑白；每张子页第一次点开时才构建。
/// </summary>
public sealed class PageSetup : UserControl, IRefreshablePage
{
    private static SideNavGroup[] BuildGroups() => new[]
    {
        new SideNavGroup(ModLang.T("setup.group.game"),
            new SideNavItem("launch", ModLang.T("setup.nav.launch"), "play"),
            new SideNavItem("java", ModLang.T("setup.nav.java"), "java"),
            new SideNavItem("manage", ModLang.T("setup.nav.manage"), "sliders")),
        new SideNavGroup(ModLang.T("setup.group.tool"),
            new SideNavItem("link", ModLang.T("setup.nav.link"), "users")),
        new SideNavGroup(ModLang.T("setup.group.launcher"),
            new SideNavItem("personal", ModLang.T("setup.nav.personal"), "palette"),
            new SideNavItem("language", ModLang.T("setup.nav.language"), "globe"),
            new SideNavItem("misc", ModLang.T("setup.nav.misc"), "dots")),
        new SideNavGroup(ModLang.T("setup.group.about"),
            new SideNavItem("info", ModLang.T("setup.nav.info"), "info"),
            new SideNavItem("update", ModLang.T("setup.nav.update"), "refresh"),
            new SideNavItem("feedback", ModLang.T("setup.nav.feedback"), "message"),
            new SideNavItem("log", ModLang.T("setup.nav.log"), "logs")),
    };

    private readonly Dictionary<string, Control> _cache = new();
    private readonly PageSideNav _nav;
    private readonly ContentControl _host;

    public PageSetup()
    {
        _nav = new PageSideNav(BuildGroups(), "launch");
        _nav.Selected += key => Show(key);

        _host = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("196,*") };
        Grid.SetColumn(_nav, 0);
        grid.Children.Add(_nav);
        Grid.SetColumn(_host, 1);
        grid.Children.Add(_host);
        Content = grid;

        Show("launch");
    }

    private void Show(string key)
    {
        if (!_cache.TryGetValue(key, out var page))
        {
            page = Create(key);
            _cache[key] = page;
        }

        _host.Content = page;
        if (page is IRefreshablePage refreshable) refreshable.OnShown();
    }

    private static Control Create(string key) => key switch
    {
        "launch" => new PageSetupLaunch(),
        "java" => new PageSetupJava(),
        "manage" => new PageSetupManage(),
        "link" => new PageSetupLink(),
        "personal" => new PageSetupPersonal(),
        "language" => new PageSetupLanguage(),
        "misc" => new PageSetupMisc(),
        "info" => new PageSetupInfo(),
        "update" => new PageSetupUpdate(),
        "feedback" => new PageSetupFeedback(),
        "log" => new PageSetupLog(),
        _ => new PageSetupLaunch(),
    };

    public void OnShown()
    {
        if (_host.Content is IRefreshablePage refreshable) refreshable.OnShown();
    }
}
