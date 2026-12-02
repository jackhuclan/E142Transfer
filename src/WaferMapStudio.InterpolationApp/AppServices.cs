using Microsoft.Extensions.DependencyInjection;
using WaferMapStudio.InterpolationApp.ViewModels;
using WaferMapStudio.ViewModel;

namespace WaferMapStudio.InterpolationApp;

/// <summary>
/// 插补算法入口的服务注册（单一事实来源）。只注册插补相关的 VM/窗口，
/// 不引用任何图谱解析服务，与图谱解析入口彼此独立。
/// </summary>
public static class AppServices
{
    /// <summary>注册插补算法入口的全部服务。</summary>
    public static IServiceCollection AddInterpolationApp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<InterpolationViewModel>();
        services.AddSingleton<InterpolationMainViewModel>();
        services.AddSingleton<MainWindow>();

        return services;
    }
}
