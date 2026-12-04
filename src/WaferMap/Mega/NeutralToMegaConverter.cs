using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;

namespace WaferMap.Mega;

/// <summary>
/// 中性模型 <see cref="NeutralWaferMap"/> → 参考图谱结构 <see cref="WaferMapInfo"/> 的转换器。
///
/// <para>本转换器是只读、非破坏性的：不改动输入的中性模型，也不改动现有导入/导出模块，
/// 仅作为桥接，把项目内部的中性表示翻译成 Mega 模块约定的 <see cref="WaferMapInfo"/>。</para>
///
/// <para>字段映射与坐标约定（关键，保证语义一致）：</para>
/// <list type="bullet">
/// <item>坐标轴互换 + 0 基→1 基：中性 <c>NeutralDie(X=列, Y=行, 0 基)</c>
///   译为 <c>Die.Coordinate(X=行, Y=列, 1 基)</c>，即
///   <c>Coordinate.X = Y + 1</c>、<c>Coordinate.Y = X + 1</c>（与参考项目 Klarf.cs
///   <c>new Point(maxY - y + 1, x - minX + 1)</c> 的约定一致）。</item>
/// <item>bin 类别 → Die 类型：Pass→GoodDie、Fail→DefectDie、Null/Edge→BlankDie、
///   Skip→ForBiddenDie、Reference→ReferenceDie、Marked→OriginalDie、Unknown→ExceptionDie。</item>
/// <item>DieLevel 沿用参考项目的语义化编码：GoodDie=0、BlankDie=-2、ForBiddenDie=-1、
///   其余类别用正数占位（中性模型无缺陷类号字段，故不做数值猜测）。</item>
/// </list>
/// </summary>
public static class NeutralToMegaConverter
{
    /// <summary>把中性 map 转换为 Mega 模块的 <see cref="WaferMapInfo"/>。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> 为 null。</exception>
    public static WaferMapInfo ToWaferMapInfo(NeutralWaferMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var layout = map.Layout ?? new NeutralLayout();
        var result = new WaferMapInfo
        {
            MapType = MapFormat(map.Format),
            MapInfo = new MapInfo
            {
                Name = map.SubstrateId,
                Path = map.SourcePath,
                ColCount = layout.Columns,
                RowCount = layout.Rows,
                XDIES = (float)PickPitch(layout.StepSizeX, map.DieSizeX),
                YDIES = (float)PickPitch(layout.StepSizeY, map.DieSizeY),
                TotalDice = map.Dies.Count,
                Direction = MapDirection.LU,
                Device = map.DeviceId,
                Lot = map.LotId,
                Wafer = map.SubstrateId,
                FlatPosition = GetMeta(map, "ORGFNLOC", "FNLOC"),
                DUTMS = GetMeta(map, "DUTMS"),
                BCEQU = GetMeta(map, "BCEQU"),
            },
            DieList = [],
            Categories = [],
        };

        if (map.ReferenceDie is { } reference)
        {
            // 参考 die：中性 (X=列, Y=行, 0 基) → Mega (ReferenceDieX=行, ReferenceDieY=列, 1 基)
            result.MapInfo.ReferenceDieX = reference.Y + 1;
            result.MapInfo.ReferenceDieY = reference.X + 1;
        }

        foreach (var (x, y) in map.Dies.Keys.OrderBy(k => k.Y).ThenBy(k => k.X))
        {
            var die = map.Dies[(x, y)];
            result.DieList.Add(new Die
            {
                DieCode = die.BinCode,
                DieType = ToDieType(die.Class),
                DieLevel = ToDieLevel(die.Class),
                Coordinate = new MegaPoint(y + 1, x + 1),
            });
        }

        result.Categories = BuildCategories(map);
        return result;
    }

    /// <summary>
    /// 中性 bin 类别 → 参考 Die 类型。
    /// 映射依据参考项目 Klarf.cs / SemiG85.cs / MegaTXT.cs 的惯例：
    /// Null 与边缘空位为 BlankDie、Skip 为 ForBiddenDie、良/不良/参考一一对应；
    /// Marked（有效但未判定）与 Unknown（无法归类）无直接对应，分别落到语义最接近的
    /// OriginalDie（来料缺陷）与 ExceptionDie（异常），避免误判为良品或缺陷。
    /// </summary>
    public static DieType ToDieType(NeutralBinClass cls) => cls switch
    {
        NeutralBinClass.Pass => DieType.GoodDie,
        NeutralBinClass.Fail => DieType.DefectDie,
        NeutralBinClass.Null => DieType.BlankDie,
        NeutralBinClass.Edge => DieType.BlankDie,
        NeutralBinClass.Skip => DieType.ForBiddenDie,
        NeutralBinClass.Reference => DieType.ReferenceDie,
        NeutralBinClass.Marked => DieType.OriginalDie,
        NeutralBinClass.Unknown => DieType.ExceptionDie,
        _ => DieType.ExceptionDie,
    };

    /// <summary>沿用参考项目的 DieLevel 语义化编码：GoodDie=0、BlankDie=-2、ForBiddenDie=-1。</summary>
    public static int ToDieLevel(NeutralBinClass cls) => cls switch
    {
        NeutralBinClass.Pass => 0,
        NeutralBinClass.Null => -2,
        NeutralBinClass.Edge => -2,
        NeutralBinClass.Skip => -1,
        NeutralBinClass.Fail => 1,
        _ => 0,
    };

    /// <summary>中性格式 → 参考图谱格式。两者不是一一对应，未匹配的落到默认 Tsk。</summary>
    public static MapFileType MapFormat(WaferMapFormat format) => format switch
    {
        WaferMapFormat.TskDat => MapFileType.Tsk,
        WaferMapFormat.Tel => MapFileType.Tel,
        WaferMapFormat.Stf => MapFileType.STDF,
        WaferMapFormat.G85 => MapFileType.SemiG85,
        WaferMapFormat.CsvXyBin => MapFileType.CSV,
        // EG 为 Amkor 私有二进制图谱，参考项目无对应枚举，按二进制图谱归到 Tsk 默认档。
        WaferMapFormat.Eg => MapFileType.Tsk,
        // TelV0 是东京电子 P8 V0 图谱，参考项目已有 Tel 枚举，直接对应。
        WaferMapFormat.TelV0 => MapFileType.Tel,
        // TelV1（RMP）同属东京电子 P8 图谱，一并映射到参考项目的 Tel 档。
        WaferMapFormat.TelV1 => MapFileType.Tel,
        WaferMapFormat.Klarf => MapFileType.Klarf,
        WaferMapFormat.Sinf => MapFileType.MegaTXT,
        WaferMapFormat.Wm2 => MapFileType.MegaTXT,
        WaferMapFormat.E142 => MapFileType.MegaTXT,
        _ => MapFileType.Tsk,
    };

    /// <summary>由 bin 定义与类别计数生成汇总分类（BinSumModel），保持与 DieList 一致。</summary>
    private static List<BinSumModel> BuildCategories(NeutralWaferMap map)
    {
        var categories = new List<BinSumModel>();

        // 优先用文件声明的 bin 定义（按 Code 排序保证确定性），统计实际 die 数。
        var counts = map.Dies.Values.GroupBy(d => d.BinCode)
            .ToDictionary(g => g.Key, g => g.Count());

        var index = 0;
        foreach (var def in map.BinDefinitions.Values.OrderBy(d => d.Code, StringComparer.Ordinal))
        {
            counts.TryGetValue(def.Code, out var count);
            categories.Add(new BinSumModel
            {
                CategoryName = def.Description,
                BinCode = def.Code,
                Index = index++,
                Count = count,
            });
        }

        // 声明表中未出现、但实际存在于网格的 bin 码，追加到末尾。
        foreach (var (code, count) in counts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (map.BinDefinitions.ContainsKey(code))
                continue;
            categories.Add(new BinSumModel
            {
                CategoryName = string.Empty,
                BinCode = code,
                Index = index++,
                Count = count,
            });
        }

        return categories;
    }

    /// <summary>间距取值：优先布局步距（StepSize），缺失时回退 die 物理尺寸（DieSize）。</summary>
    private static double PickPitch(double stepSize, double dieSize) =>
        stepSize > 0 && double.IsFinite(stepSize) ? stepSize : dieSize;

    /// <summary>从元数据里按候选键取值（大小写不敏感），取第一个命中的非空值。</summary>
    private static string GetMeta(NeutralWaferMap map, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.Metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;
        }
        return string.Empty;
    }
}
