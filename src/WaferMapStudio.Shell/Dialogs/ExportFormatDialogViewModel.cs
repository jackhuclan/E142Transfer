using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using E142Transfer.Export;

namespace WaferMapStudio.Shell.Dialogs;

/// <summary>
/// 导出格式选择对话框的视图模型：列出一份可导出的图谱格式，
/// 用户选中后点「确认」即返回该格式在注册表中的索引；取消则返回 null。
/// </summary>
public sealed partial class ExportFormatDialogViewModel : ObservableObject
{
    /// <summary>可导出的格式显示名（与注册表同源，按注册顺序呈现）。</summary>
    public IReadOnlyList<string> Formats { get; }

    [ObservableProperty]
    private int selectedIndex;

    /// <summary>用户在对话框点「确认」后得到的格式索引；取消或未确认则为 null。</summary>
    public int? ConfirmedIndex { get; private set; }

    public ExportFormatDialogViewModel()
    {
        Formats = WaferMapExportFormats.DisplayNames;
        SelectedIndex = 0;
    }

    /// <summary>确认导出：记录当前选中格式索引并关闭对话框。</summary>
    [RelayCommand]
    private void Confirm(object? window)
    {
        ConfirmedIndex = SelectedIndex;
        Close(window);
    }

    /// <summary>取消导出：清空确认结果并关闭对话框。</summary>
    [RelayCommand]
    private void Cancel(object? window)
    {
        ConfirmedIndex = null;
        Close(window);
    }

    private static void Close(object? window)
    {
        if (window is System.Windows.Window w)
        {
            w.DialogResult = true;
            w.Close();
        }
    }
}
