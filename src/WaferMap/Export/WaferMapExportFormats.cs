using WaferMap.Import.Abstractions;

namespace WaferMap.Export;

/// <summary>
/// 系统支持的图谱导出格式注册表（单一事实来源）。界面格式下拉由此生成，
/// 新增格式只需在此加一个 <see cref="IWaferMapExportWriter"/> 实现。
///
/// 每个 Writer 同时决定：真实文件内容 + 默认扩展名 + 过滤串，三者严格一致——
/// 选 SINF 就产出可被 SINF Reader 读回的 .sinf，选 WM2 就产出 .wm2，以此类推。
/// </summary>
public static class WaferMapExportFormats
{
    public static IReadOnlyList<IWaferMapExportWriter> All { get; } =
    [
        new E142MapExportWriter(),
        new G85MapExportWriter(),
        new SinfMapExportWriter(),
        new Wm2MapExportWriter(),
        new CsvXyBinExportWriter(),
        new KlarfMapExportWriter(),
        new TskDatMapExportWriter(),
        new StfMapExportWriter(),
        new EgMapExportWriter(),
        new TelV0MapExportWriter(),
        new TelV1MapExportWriter(),
        new WafInfoTxtExportWriter(),
        // 统计报告（CSV）保留为附加能力，但不再是唯一的"图谱格式"。
        new BinSummaryCsvExportWriter(),
    ];

    /// <summary>按界面索引取 writer；越界返回 null，由调用方给出明确提示。</summary>
    public static IWaferMapExportWriter? ByIndex(int index) =>
        index >= 0 && index < All.Count ? All[index] : null;

    /// <summary>按稳定标识取 writer。</summary>
    public static IWaferMapExportWriter? ByKey(string key) =>
        All.FirstOrDefault(w => string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>把图谱格式映射到对应的写出器；无对应格式（如 KLARF 的统计报告）返回 null。</summary>
    public static IWaferMapExportWriter? ByWaferMapFormat(WaferMapFormat format) =>
        format switch
        {
            WaferMapFormat.E142 => ByKey("E142"),
            WaferMapFormat.G85 => ByKey("G85"),
            WaferMapFormat.Sinf => ByKey("Sinf"),
            WaferMapFormat.Wm2 => ByKey("Wm2"),
            WaferMapFormat.CsvXyBin => ByKey("CsvXyBin"),
            WaferMapFormat.Klarf => ByKey("Klarf"),
            WaferMapFormat.TskDat => ByKey("TskDat"),
            WaferMapFormat.Stf => ByKey("Stf"),
            WaferMapFormat.Eg => ByKey("Eg"),
            WaferMapFormat.TelV0 => ByKey("TelV0"),
            WaferMapFormat.TelV1 => ByKey("TelV1"),
            WaferMapFormat.WafInfoTxt => ByKey("WafInfoTxt"),
            _ => null,
        };

    public static IReadOnlyList<string> DisplayNames => All.Select(w => w.DisplayName).ToArray();
}
