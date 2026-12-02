using E142Transfer.Import.Abstractions;
using E142Transfer.Import.Export;
using E142Transfer.Import.Model;

namespace WaferMapStudio.Core.Visuals;

/// <summary>
/// 「当前图中展示的 die」→ 导出快照的唯一入口。
///
/// 数据源只能是 <see cref="WaferMapVisual.Dies"/>（渲染网格）：图中被新增、删除、
/// 筛选或改过类别/bin 的 die 都在这里。绝不读取导入时的中性模型、BinCount 声明、
/// 历史缓存或固定配方，否则导出统计会与画面不一致。
/// </summary>
public static class WaferMapExportDataFactory
{
    public static WaferMapExportData FromVisual(WaferMapVisual visual)
    {
        ArgumentNullException.ThrowIfNull(visual);

        var dies = new List<ExportDie>();

        // 分组键含类别：同一 bin 码若图中被改成不同类别，统计必须分行反映，不能合并。
        var groups = new Dictionary<(string Code, NeutralBinClass Class), List<ExportDie>>();
        foreach (var die in visual.Dies)
        {
            // Null 空位只是晶圆外形，不是 bin，不参与导出统计
            if (!die.IsRealDie)
            {
                continue;
            }

            var code = string.IsNullOrWhiteSpace(die.BinCode)
                ? WaferMapExportData.EmptyBinCode
                : die.BinCode;
            var exportDie = new ExportDie(
                die.Col, die.Row, code, ToNeutral(die.Category), die.Description ?? string.Empty);

            dies.Add(exportDie);
            if (!groups.TryGetValue((code, exportDie.Class), out var bucket))
            {
                groups[(code, exportDie.Class)] = bucket = [];
            }
            bucket.Add(exportDie);
        }

        // 数量逐颗累加，天然等于明细行数；不取任何导入声明值。
        // 排序按文件声明的 Category1..N 顺序；文件未声明的 bin 排到末尾，
        // 不再按 Class / 字母重排，避免展示与导出的分类次序漂移。
        var declaredOrder = visual.BinCategories
            .Select((c, index) => (c.Mark, index))
            .GroupBy(x => x.Mark, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Min(x => x.index), StringComparer.Ordinal);
        var binCounts = groups
            .Select(g => new ExportBinCount(
                g.Key.Code, g.Key.Class, g.Value.Count, g.Value[0].Description))
            .OrderBy(b => declaredOrder.TryGetValue(b.BinCode, out var order)
                ? order : int.MaxValue)
            .ThenBy(b => b.Class)
            .ThenBy(b => b.BinCode, StringComparer.Ordinal)
            .ToArray();

        return new WaferMapExportData
        {
            SourcePath = visual.SourcePath,
            SubstrateId = visual.SubstrateId,
            DeviceId = visual.DeviceId,
            LotId = visual.LotId,
            StepSizeX = visual.StepSizeX,
            StepSizeY = visual.StepSizeY,
            ReferenceDie = visual.ReferenceDie is { } r ? (r.Col, r.Row) : null,
            Columns = visual.Columns,
            Rows = visual.Rows,
            Dies = dies,
            BinCounts = binCounts,
            BinCategories = visual.BinCategories,
            ColumnRuler = visual.ColumnRuler,
        };
    }

    private static NeutralBinClass ToNeutral(DieCategory category) => category switch
    {
        DieCategory.Pass => NeutralBinClass.Pass,
        DieCategory.Fail => NeutralBinClass.Fail,
        DieCategory.Marked => NeutralBinClass.Marked,
        DieCategory.Reference => NeutralBinClass.Reference,
        DieCategory.Skip => NeutralBinClass.Skip,
        DieCategory.Edge => NeutralBinClass.Edge,
        DieCategory.Unknown => NeutralBinClass.Unknown,
        _ => NeutralBinClass.Null,
    };
}
