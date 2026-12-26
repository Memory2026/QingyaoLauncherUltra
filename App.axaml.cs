using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Qingyao.Core;
using Qingyao.Views;

namespace Qingyao;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Name = "Qingyao";
        ConfigStore.Shared.Load();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ThemeManager.Apply(ConfigStore.Shared.Theme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
