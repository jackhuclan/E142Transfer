using E142Transfer.Import.Model;

namespace E142Transfer.Import.Export;

/// <summary>
/// 导出明细中的单个 die。坐标与 bin 均取自「当前图中展示的 die」，
/// 不是导入时的快照——图中新增/删除/改过的 bin 会原样进入导出。
/// </summary>
public sealed record ExportDie(
    int X,
    int Y,
    string BinCode,
    NeutralBinClass Class,
    string Description);

/// <summary>
/// 按 bin 码分组的统计。数量在生成导出数据时由当前 die 逐颗累加，
/// 绝不读取导入时声明的 BinCount、历史缓存或固定配方。
/// </summary>
public sealed record ExportBinCount(
    string BinCode,
    NeutralBinClass Class,
    int Count,
    string Description);

/// <summary>
/// 导出用的中性快照。所有派生统计都从 <see cref="Dies"/> / <see cref="BinCounts"/>
/// 现算，不缓存任何数量，保证导出的统计与当前图谱始终一致。
/// </summary>
public sealed class WaferMapExportData
{
    /// <summary>die 有类别但缺 bin 码时的显式占位，避免把「无 bin」悄悄丢掉。</summary>
    public const string EmptyBinCode = "(空 bin)";

    public required string SourcePath { get; init; }
    public required string SubstrateId { get; init; }
    public required string DeviceId { get; init; }
    public required int Columns { get; init; }
    public required int Rows { get; init; }

    /// <summary>批次号（SINF LOT / G85 LotId / E142 LotId）。当前图未提供时为空。</summary>
    public string LotId { get; init; } = string.Empty;

    /// <summary>die 步距（µm），用于 SINF XDIES/YDIES、G85 StepSize、KLARF DiePitch。</summary>
    public double StepSizeX { get; init; }
    public double StepSizeY { get; init; }

    /// <summary>参考 die（0 基），用于 SINF REFPX/REFPY。</summary>
    public (int X, int Y)? ReferenceDie { get; init; }

    /// <summary>当前图中实际存在的 die（不含 Null 空位）。</summary>
    public required IReadOnlyList<ExportDie> Dies { get; init; }

    private IReadOnlyDictionary<(int X, int Y), ExportDie>? _dieByCell;

    /// <summary>按格位索引当前 die，供各格式重建完整网格（含空位）时使用。</summary>
    public IReadOnlyDictionary<(int X, int Y), ExportDie> DieByCell =>
        _dieByCell ??= Dies.ToDictionary(d => (d.X, d.Y));

    /// <summary>取指定格位的当前 die；空位返回 null。</summary>
    public ExportDie? DieAt(int x, int y) => DieByCell.TryGetValue((x, y), out var die) ? die : null;

    /// <summary>按 bin 码重新累计的数量，与 <see cref="Dies"/> 同源。</summary>
    public required IReadOnlyList<ExportBinCount> BinCounts { get; init; }

    /// <summary>
    /// 从导入文件继承的分类表（名称/标记/顺序）；导出时只有数量允许重算，
    /// 名称、标记与顺序必须原样写回。非声明式格式为空。
    /// </summary>
    public IReadOnlyList<NeutralBinCategory> BinCategories { get; init; } = [];

    /// <summary>
    /// 导入文件的列标尺（000 行）。导出时若列数未变则原样写回，
    /// 避免无谓改动客户文件的 "+/|" 刻度。
    /// </summary>
    public string? ColumnRuler { get; init; }

    /// <summary>有效 die 数：以 bin 统计为准，天然等于明细行数。</summary>
    public int TotalDies => BinCounts.Sum(b => b.Count);

    public int GoodDies => BinCounts
        .Where(b => b.Class == NeutralBinClass.Pass)
        .Sum(b => b.Count);

    /// <summary>未知类别或无 bin 的 die 数（单列统计，不丢弃、不猜成良品）。</summary>
    public int UnknownDies => BinCounts
        .Where(b => b.Class == NeutralBinClass.Unknown || b.BinCode == EmptyBinCode)
        .Sum(b => b.Count);

    public bool HasUnknown => UnknownDies > 0;

    /// <summary>空图谱：当前图中没有任何有效 die。</summary>
    public bool IsEmpty => TotalDies == 0;

    public double? Yield => TotalDies > 0
        ? GoodDies * 100.0 / TotalDies
        : null;

    /// <summary>按类别汇总（由 bin 统计聚合，用于日志与汇总行）。</summary>
    public IReadOnlyDictionary<NeutralBinClass, int> ClassCounts() => BinCounts
        .GroupBy(b => b.Class)
        .ToDictionary(g => g.Key, g => g.Sum(b => b.Count));

    /// <summary>完整统计摘要：bin 种类、有效 die、良品/未知、良率。</summary>
    public string Summary()
    {
        var classes = string.Join(" · ", ClassCounts().OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key} {kv.Value}"));
        var yield = Yield is { } y ? $"{y:F2}%" : "—";
        return $"有效 die {TotalDies} · bin {BinCounts.Count} 种 · {classes} · 良率 {yield}";
    }
}
