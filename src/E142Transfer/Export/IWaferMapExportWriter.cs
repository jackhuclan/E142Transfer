namespace E142Transfer.Export;

/// <summary>
/// 图谱导出适配器。系统支持的导出格式由此接口的实现集合决定
/// （见 <see cref="WaferMapExportFormats"/>），界面只呈现已注册的格式。
/// 与 <see cref="E142Transfer.Import.Abstractions.IWaferMapWriter"/> 不同：导出源是
/// 「当前图中展示的 die」快照，而非导入时的中性模型。
/// </summary>
public interface IWaferMapExportWriter
{
    /// <summary>稳定标识（用于测试与定位）。</summary>
    string Key { get; }

    /// <summary>界面下拉框显示名。</summary>
    string DisplayName { get; }

    /// <summary>默认文件扩展名（含点）。</summary>
    string FileExtension { get; }

    /// <summary>保存对话框的文件类型过滤串。</summary>
    string FilterText { get; }

    /// <summary>按所选格式生成文件。</summary>
    void Write(WaferMapExportData data, string path);
}
