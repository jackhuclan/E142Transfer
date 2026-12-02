using WaferMapStudio.Shell.Dialogs;
using WaferMapStudio.ViewModel.Services;

namespace WaferMapStudio.Shell.Services;

/// <summary>
/// 导出格式选择服务：弹出 <see cref="ExportFormatDialog"/> 窗口，
/// 返回用户确认的格式索引（在导出格式注册表中的位置）；取消返回 null。
/// </summary>
public sealed class ExportFormatDialogService : IExportFormatDialogService
{
    public int? PickExportFormat()
    {
        var dialog = new ExportFormatDialog
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };

        var accepted = dialog.ShowDialog() == true;
        // 只有用户点了「确认」且拿到了索引才算成功；取消/直接关窗返回 null。
        return accepted ? dialog.ViewModel.ConfirmedIndex : null;
    }
}
