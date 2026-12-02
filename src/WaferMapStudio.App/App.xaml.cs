using System.Windows;
using WaferMapStudio.App.ViewModels;
using WaferMapStudio.Shell.Hosting;

namespace WaferMapStudio.App;

/// <summary>
/// 图谱解析独立入口：只装配「图谱解析」相关服务与主窗口，不感知插补算法。
/// Host 生命周期复用共享模块 <see cref="StudioHost"/>；注册表见 <see cref="AppServices"/>。
/// </summary>
public partial class App : Application
{
    private readonly StudioHost _host = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host.Start(services => services.AddMapParsingApp());

        MainWindow = _host.Resolve<MainWindow>();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host.Dispose();
        base.OnExit(e);
    }
}
