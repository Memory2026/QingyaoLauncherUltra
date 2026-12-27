using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 工具页：左边二级导航（联机 → 大厅，奇妙小工具 → 百宝箱），右边白卡内容。
/// 结构和设置页完全一致，只是条目少。
/// </summary>
public sealed class PageTools : UserControl, IRefreshablePage
{
    private static SideNavGroup[] BuildGroups() => new[]
    {
        new SideNavGroup(ModLang.T("tools.group.link"),
            new SideNavItem("hall", ModLang.T("tools.nav.hall"), "users")),
        new SideNavGroup(ModLang.T("tools.group.misc"),
            new SideNavItem("test", ModLang.T("tools.nav.box"), "box")),
    };

    private readonly Dictionary<string, Control> _cache = new();
    private readonly PageSideNav _nav;
    private readonly ContentControl _host;

    public PageTools()
    {
        _nav = new PageSideNav(BuildGroups(), "test");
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

        Show("test");
    }

    private void Show(string key)
    {
        if (!_cache.TryGetValue(key, out var page))
        {
            page = key == "hall" ? new PageToolsHall() : new PageToolsTest();
            _cache[key] = page;
        }

        _host.Content = page;
        if (page is IRefreshablePage refreshable) refreshable.OnShown();
    }

    public void OnShown()
    {
        if (_host.Content is IRefreshablePage refreshable) refreshable.OnShown();
    }
}
