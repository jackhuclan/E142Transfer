using E142Transfer.Import.Model;

namespace E142Transfer.Import.Export;

/// <summary>
/// 各图谱格式写出器共享的网格/文本辅助。
/// 所有尺寸与 bin 数量都来自 <see cref="WaferMapExportData"/> 的当前图快照，
/// 不引用任何导入声明、历史缓存或固定配方。
/// </summary>
internal static class ExportGridSupport
{
    /// <summary>
    /// 有效网格尺寸：至少容纳声明尺寸，也至少容纳当前 die 的最大坐标，
    /// 避免图中新增到网格外的 die 被静默丢弃。
    /// </summary>
    public static (int Cols, int Rows) EffectiveSize(WaferMapExportData data)
    {
        var cols = Math.Max(1, data.Columns);
        var rows = Math.Max(1, data.Rows);
        foreach (var die in data.Dies)
        {
            if (die.X >= cols) cols = die.X + 1;
            if (die.Y >= rows) rows = die.Y + 1;
        }
        return (cols, rows);
    }

    /// <summary>为 bin 分配单字符标记，避开易混淆的 I/O 与空位标记 '.'。</summary>
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ1234567890abcdefghijkmnopqrstuvwxyz";

    public static char SingleCharMark(int index) => Alphabet[index % Alphabet.Length];

    /// <summary>XML 文本转义。</summary>
    public static string XmlEscape(string? text) =>
        System.Security.SecurityElement.Escape(text ?? string.Empty);

    /// <summary>文件中立类别 → E142 BinQuality 字符串。</summary>
    public static string E142Quality(NeutralBinClass cls) => cls switch
    {
        NeutralBinClass.Pass => "Pass",
        NeutralBinClass.Fail => "Fail",
        NeutralBinClass.Reference => "Reference",
        NeutralBinClass.Skip => "Skip",
        NeutralBinClass.Edge => "Edge",
        _ => "Unknown",
    };

    /// <summary>文件中立类别 → G85 BinQuality 字符串（None 表示 Marked Bin）。</summary>
    public static string G85Quality(NeutralBinClass cls) => cls switch
    {
        NeutralBinClass.Pass => "PASS",
        NeutralBinClass.Fail => "FAIL",
        NeutralBinClass.Reference => "REFERENCE",
        NeutralBinClass.Skip => "SKIP",
        NeutralBinClass.Edge => "EDGE",
        NeutralBinClass.Marked => "None",
        _ => "Unknown",
    };

    /// <summary>稳定输出所有 bin 定义（与 Register 顺序一致），供各格式共用。</summary>
    public static IReadOnlyList<ExportBinCount> OrderedBins(WaferMapExportData data) =>
        data.BinCounts
            .OrderBy(b => b.Class)
            .ThenBy(b => b.BinCode, StringComparer.Ordinal)
            .ToArray();
}
