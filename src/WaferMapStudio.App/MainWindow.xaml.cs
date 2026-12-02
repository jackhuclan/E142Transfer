using System.Windows;
using WaferMapStudio.App.ViewModels;
using WaferMapStudio.Rendering;

namespace WaferMapStudio.App;

/// <summary>图谱解析主窗口：布局与绑定全部在 XAML；代码后台只做 InitializeComponent。</summary>
public partial class MainWindow : Window
{
    public MainWindow(MapParsingMainViewModel viewModel)
    {
        InitializeComponent();

        // 标题栏/任务栏图标由 csproj 的 <ApplicationIcon>（Assets\mega.ico）提供，
        // Windows 会自动用 exe 图标，无需在代码里再设 Window.Icon。
        DataContext = viewModel;
    }

    /// <summary>图谱视图工具栏「加载图谱」→ 复用浏览器 VM 的打开文件命令。</summary>
    private void OnMapLoadRequested(object sender, RoutedEventArgs e) =>
        ((MapParsingMainViewModel)DataContext).Browser.OpenFileCommand.Execute(null);

    /// <summary>图谱视图工具栏「导出图谱」→ 复用浏览器 VM 的导出命令。</summary>
    private void OnMapExportRequested(object sender, RoutedEventArgs e) =>
        ((MapParsingMainViewModel)DataContext).Browser.ExportCommand.Execute(null);

    /// <summary>图谱视图工具栏「删除」→ 复用浏览器 VM 的删除命令。</summary>
    private void OnMapDeleteRequested(object sender, RoutedEventArgs e) =>
        ((MapParsingMainViewModel)DataContext).Browser.DeleteCommand.Execute(null);
}
