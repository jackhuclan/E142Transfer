namespace WaferMapStudio.ViewModel.Services;

/// <summary>
/// 导出格式选择服务（宿主能力接口）。
///
/// 与 <see cref="IFileDialogService"/> 同理：ViewModel 层禁止依赖 WPF 类型，
/// 所以「弹出一个带格式下拉框的确认窗口」也抽象成接口，实现在 Shell 层，
/// 测试注入假实现。
///
/// 导出流程：点「导出图谱」→ 本服务弹出格式选择窗口 → 用户确认后返回所选
/// 格式在注册表（<c>E142Transfer.Export.WaferMapExportFormats.All</c>）中的索引，
/// 再由调用方继续弹出保存文件对话框完成写盘；用户取消则返回 null。
/// </summary>
public interface IExportFormatDialogService
{
    /// <summary>弹出导出格式选择窗口。返回所选格式索引；用户取消返回 null。</summary>
    int? PickExportFormat();
}
