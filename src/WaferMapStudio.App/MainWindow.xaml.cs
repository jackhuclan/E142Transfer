using System.Windows;
using WaferMapStudio.App.ViewModels;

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
}
