namespace WaferMapStudio.ViewModel.Services;

/// <summary>
/// 文件选择服务（宿主能力接口）。
///
/// ViewModel 层禁止依赖 WPF 类型（须可跨平台单测），所以文件对话框
/// 抽象成接口：接口在此层定义，实现在 Shell 层（<c>Services/FileDialogService</c>），
/// 测试注入假实现。
/// </summary>
public interface IFileDialogService
{
    /// <summary>弹出打开文件对话框；用户取消返回 null。</summary>
    string? PickWaferMapFile();

    /// <summary>
    /// 弹出保存文件对话框（导出用）；用户取消返回 null。
    /// 默认实现便于只测加载的旧桩无需改动；导出测试注入返回路径的假实现。
    /// </summary>
    string? PickExportFile(string title, string filter, string defaultExtension) => null;
}
