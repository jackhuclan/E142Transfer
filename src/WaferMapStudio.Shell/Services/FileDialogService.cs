using Microsoft.Win32;
using WaferMapStudio.ViewModel.Services;

namespace WaferMapStudio.Shell.Services;

/// <summary>
/// WPF <see cref="OpenFileDialog"/> 实现（ViewModel 层通过接口使用，
/// 共享模块是唯一允许依赖 WPF UI 类型的地方；两个入口通过 <see cref="ShellServices"/> 复用）。
/// </summary>
public sealed class FileDialogService : IFileDialogService
{
    private const string Filter =
        "晶圆图文件|*.xml;*.csv;*.txt;*.sinf;*.xybin;*.e142;*.klarf;*.kdf;*.dat"
        + "|SEMI E142 / G85 XML|*.xml"
        + "|CSV / XYBin|*.csv;*.xybin"
        + "|SINF|*.sinf;*.txt"
        + "|TSK 探针台 DAT（配同名 .XTR）|*.dat;*.XTR"
        + "|KLARF 缺陷清单（AOI）|*.klarf;*.kdf"
        + "|全部文件|*.*";

    public string? PickWaferMapFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择晶圆图文件",
            Filter = Filter,
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>导出用的保存对话框；格式过滤串由所选 Writer 提供。</summary>
    public string? PickExportFile(string title, string filter, string defaultExtension)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            DefaultExt = defaultExtension.TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            CheckPathExists = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
