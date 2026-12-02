using CommunityToolkit.Mvvm.ComponentModel;
using WaferMapStudio.ViewModel;

namespace WaferMapStudio.App.ViewModels;

/// <summary>
/// 图谱解析入口的主窗口视图模型：只持有晶圆图浏览器 VM。
/// 拆分后本入口不再包含功能导航/插补状态，页内业务逻辑仍全部在浏览器 VM 内。
/// </summary>
public sealed partial class MapParsingMainViewModel : ObservableObject
{
    public MapParsingMainViewModel(WaferMapBrowserViewModel browser) => Browser = browser;

    /// <summary>晶圆图浏览器（打开 / 切换 / 解析信息的唯一编排者）。</summary>
    public WaferMapBrowserViewModel Browser { get; }

    public string Version =>
        typeof(MapParsingMainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
}
