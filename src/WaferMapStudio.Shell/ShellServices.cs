using Microsoft.Extensions.DependencyInjection;
using WaferMapStudio.Shell.Services;
using WaferMapStudio.ViewModel.Services;

namespace WaferMapStudio.Shell;

/// <summary>
/// 共享服务注册（两个入口都会调用）。只放与具体功能无关、可复用的宿主能力，
/// 图谱解析/插补算法各自的 VM 与服务由对应入口自己注册，避免功能互相耦合。
/// </summary>
public static class ShellServices
{
    /// <summary>注册共享宿主能力（当前为文件对话框）。</summary>
    public static IServiceCollection AddStudioShell(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 宿主能力：文件对话框（接口在 ViewModel 层，实现在 Shell 层）
        services.AddSingleton<IFileDialogService, FileDialogService>();

        // 宿主能力：导出格式选择对话框（接口在 ViewModel 层，实现在 Shell 层）
        services.AddSingleton<IExportFormatDialogService, ExportFormatDialogService>();

        return services;
    }
}
