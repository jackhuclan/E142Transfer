using Microsoft.Extensions.DependencyInjection;
using WaferMapStudio.App.ViewModels;
using WaferMapStudio.Shell;
using WaferMapStudio.ViewModel;

namespace WaferMapStudio.App;

/// <summary>
/// 图谱解析入口的服务注册（单一事实来源）。只注册解析相关的 VM/窗口，
/// 共享宿主能力由 <see cref="ShellServices.AddStudioShell"/> 提供。
/// </summary>
public static class AppServices
{
    /// <summary>注册图谱解析入口的全部服务。</summary>
    public static IServiceCollection AddMapParsingApp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddStudioShell();

        services.AddSingleton<WaferMapBrowserViewModel>();
        services.AddSingleton<MapParsingMainViewModel>();
        services.AddSingleton<MainWindow>();

        return services;
    }
}
