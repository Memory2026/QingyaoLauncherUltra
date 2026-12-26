using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
namespace Qingyao;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Name = "Qingyao";
        ModConfig.Shared.Load();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ModTheme.Apply(ModConfig.Shared.Theme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new WinMain();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
