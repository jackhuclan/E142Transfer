using CommunityToolkit.Mvvm.ComponentModel;
using WaferMapStudio.ViewModel;

namespace WaferMapStudio.InterpolationApp.ViewModels;

/// <summary>
/// 插补算法入口的主窗口视图模型：只持有插补演示 VM。
/// 拆分后本入口不再包含功能导航/图谱解析状态，算法与参数编排仍在 <see cref="InterpolationViewModel"/> 内。
/// </summary>
public sealed partial class InterpolationMainViewModel : ObservableObject
{
    public InterpolationMainViewModel(InterpolationViewModel interpolation) => Interpolation = interpolation;

    /// <summary>插补算法演示页（参数输入 / 执行 / 结果预览）。</summary>
    public InterpolationViewModel Interpolation { get; }

    public string Version =>
        typeof(InterpolationMainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
}
