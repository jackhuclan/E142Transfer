using System.Windows;

namespace WaferMapStudio.Shell.Dialogs;

/// <summary>
/// 导出格式选择对话框：一个格式下拉框 + 确认/取消按钮。
/// 确认返回所选格式索引，取消返回 null（通过 <see cref="ExportFormatDialogViewModel.ConfirmedIndex"/>）。
/// </summary>
public partial class ExportFormatDialog : Window
{
    public ExportFormatDialog()
    {
        InitializeComponent();

        var viewModel = new ExportFormatDialogViewModel();
        DataContext = viewModel;
        ViewModel = viewModel;
    }

    /// <summary>对话框视图模型（服务读取确认结果用）。</summary>
    public ExportFormatDialogViewModel ViewModel { get; }
}
