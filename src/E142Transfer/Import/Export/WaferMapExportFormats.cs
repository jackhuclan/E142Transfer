namespace E142Transfer.Import.Export;

/// <summary>
/// 系统支持的图谱导出格式注册表（单一事实来源）。界面格式下拉框由此生成，
/// 新增格式只需在此加一个 <see cref="IWaferMapExportWriter"/> 实现。
/// </summary>
public static class WaferMapExportFormats
{
    public static IReadOnlyList<IWaferMapExportWriter> All { get; } =
    [
        new BinSummaryCsvExportWriter(),
        new CsvXyBinExportWriter(),
    ];

    /// <summary>按界面索引取 writer；越界返回 null，由调用方给出明确提示。</summary>
    public static IWaferMapExportWriter? ByIndex(int index) =>
        index >= 0 && index < All.Count ? All[index] : null;

    public static IReadOnlyList<string> DisplayNames => All.Select(w => w.DisplayName).ToArray();
}
