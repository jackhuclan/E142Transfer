using WaferMap.Import.Abstractions;
using WaferMap.Models;

namespace WaferMap.Import.Model;

/// <summary>中性 bin 类别。屏蔽各格式对 pass/fail/null 的不同叫法。</summary>
public enum NeutralBinClass
{
    Unknown = 0,
    Pass,
    Fail,
    Null,
    Reference,
    Skip,
    Edge,
    /// <summary>
    /// 已标记但未判定的 die（如 G85/Camtek 的 BinQuality="None" / Marked Bin）。
    /// 它是有效 die，但既非良品也非明确不良，禁止进入 GoodDies； disposition 需人工确认。
    /// </summary>
    Marked,
}

/// <summary>中性 bin 码定义：码值 → 语义。</summary>
public sealed class NeutralBinDefinition
{
    public required string Code { get; init; }
    public string Description { get; init; } = string.Empty;
    public NeutralBinClass Class { get; init; } = NeutralBinClass.Unknown;

    public bool IsPass => Class == NeutralBinClass.Pass;
    public bool IsNull => Class == NeutralBinClass.Null;

    public static NeutralBinClass FromQuality(BinQuality quality) => quality switch
    {
        BinQuality.Pass => NeutralBinClass.Pass,
        BinQuality.Fail => NeutralBinClass.Fail,
        BinQuality.Null => NeutralBinClass.Null,
        BinQuality.Reference => NeutralBinClass.Reference,
        BinQuality.Skip => NeutralBinClass.Skip,
        BinQuality.Edge => NeutralBinClass.Edge,
        BinQuality.Marked => NeutralBinClass.Marked,
        _ => NeutralBinClass.Unknown,
    };
}

/// <summary>
/// 图谱文件声明的一个 bin 分类（如 wm2 的 CategoryN）。
///
/// Ordinal / Name / Mark 都是文件事实：导入后必须按 Ordinal 升序原样保存与使用，
/// 展示与导出都不得按字母、语义或颜色重排，也不得重命名或重新分配 Mark。
/// </summary>
/// <param name="Ordinal">文件里的分类序号（Category1..CategoryN 的 N，从 1 起）。</param>
/// <param name="Name">文件里的分类名称（CategoryNName）。</param>
/// <param name="Mark">文件里的单字符类别标记（CategoryNMark），即网格字符。</param>
public sealed record NeutralBinCategory(int Ordinal, string Name, string Mark);

/// <summary>中性 die 记录。坐标一律为文件坐标，坐标变换交给 CoordinateNormalizer。</summary>
public readonly record struct NeutralDie(int X, int Y)
{
    public string BinCode { get; init; } = string.Empty;
    public NeutralBinClass Class { get; init; } = NeutralBinClass.Unknown;
    public bool IsDie => Class != NeutralBinClass.Null;
}

/// <summary>
/// 一条缺陷记录。KLARF 这类"缺陷清单"格式的 die 级类别是由缺陷聚合出来的，
/// 原始缺陷必须保留——否则 die 只能得到一个二值 pass/fail，丢失类别、尺寸和复核图。
/// </summary>
public sealed record NeutralDefect
{
    public int DefectId { get; init; }

    /// <summary>缺陷所在 die 的阵列坐标（KLARF 的 XINDEX/YINDEX，0 基）。</summary>
    public int DieX { get; init; }
    public int DieY { get; init; }

    /// <summary>缺陷中心绝对坐标（µm，原点为晶圆中心）。</summary>
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>缺陷中心相对所在 die 原点的偏移（µm，0..DiePitch）。</summary>
    public double XRel { get; init; }
    public double YRel { get; init; }

    /// <summary>缺陷外接框尺寸（µm）。</summary>
    public double SizeX { get; init; }
    public double SizeY { get; init; }

    /// <summary>缺陷面积（µm²）。各厂口径不同，不保证等于 SizeX×SizeY。</summary>
    public double Area { get; init; }

    /// <summary>等效直径（µm），原样保留，勿自行换算。</summary>
    public double Size { get; init; }

    public int ClassNumber { get; init; }
    public string ClassName { get; init; } = string.Empty;
    public int TestNumber { get; init; }
    public int ClusterNumber { get; init; }

    /// <summary>复核图片文件名（可为空）。</summary>
    public string ImageFile { get; init; } = string.Empty;
}

/// <summary>一条坐标转移记录（E142 TransferMap 的 &lt;T&gt; 中性化）。</summary>
public readonly record struct NeutralTransfer(
    int FX, int FY, int TX, int TY,
    string? Fid, string? Tid,
    SubstrateType FromSubstrateType, string FromSubstrateId,
    SubstrateType TargetSubstrateType, string TargetSubstrateId);

/// <summary>解析过程中发现的非致命问题。</summary>
public sealed record ImportIssue(string Code, string Message, bool IsWarning = true);

/// <summary>中性 Layout：把各格式对网格的描述收敛成同一组字段。</summary>
public sealed class NeutralLayout
{
    public int Columns { get; init; }
    public int Rows { get; init; }
    public double StepSizeX { get; init; }
    public double StepSizeY { get; init; }
    public OriginLocation OriginLocation { get; init; } = OriginLocation.LowerLeft;
    public AxisDirection AxisDirection { get; init; } = AxisDirection.UpRight;
    public WaferOrientation Orientation { get; init; } = WaferOrientation.Degree0;
    public bool IsValid => Columns > 0 && Rows > 0;
}

/// <summary>
/// 所有格式适配器共用的内部表示。对应 Artwork 的"neutral map structure"：
/// 先读成它，再从它写出任意目标格式，避免 N×M 个转换器。
/// </summary>
public sealed class NeutralWaferMap
{
    public WaferMapFormat Format { get; init; }
    public string SourcePath { get; init; } = string.Empty;
    public string LotId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string SubstrateId { get; set; } = string.Empty;
    public SubstrateType SubstrateType { get; set; } = SubstrateType.Wafer;
    public NeutralLayout Layout { get; set; } = new();

    /// <summary>die 物理尺寸（µm），来自 G85 DeviceSizeX/Y 或 SINF XDIES/YDIES。</summary>
    public double DieSizeX { get; set; }
    public double DieSizeY { get; set; }

    /// <summary>参考 die（阵列坐标），用于对齐 map 与物理 die；G85 REFP1 / SINF REFPX/REFPY。</summary>
    public (int X, int Y)? ReferenceDie { get; set; }

    /// <summary>厂商扩展字段原样保留（G85 SupplierData：SLOT、FRAMEID、ORGFNLOC、DUTMS 等）。</summary>
    private readonly Dictionary<string, string> _metadata = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> Metadata => _metadata;
    public void SetMeta(string key, string value) => _metadata[key] = value;

    private readonly Dictionary<string, NeutralBinDefinition> _binDefinitions =
        new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, NeutralBinDefinition> BinDefinitions => _binDefinitions;

    private readonly List<NeutralBinCategory> _binCategories = [];
    /// <summary>
    /// 文件声明的分类表，严格按文件中 Category1..CategoryN 的顺序保存。
    /// 仅声明式格式（wm2 等）填充；其他格式的导出可自由分配标记。
    /// </summary>
    public IReadOnlyList<NeutralBinCategory> BinCategories => _binCategories;

    public void AddBinCategory(NeutralBinCategory category) => _binCategories.Add(category);

    private readonly Dictionary<(int X, int Y), NeutralDie> _dies = [];
    public IReadOnlyDictionary<(int X, int Y), NeutralDie> Dies => _dies;

    private readonly List<NeutralTransfer> _transfers = [];
    public IReadOnlyList<NeutralTransfer> Transfers => _transfers;

    /// <summary>
    /// die 附加属性列名，列顺序与 <see cref="DieAttributeValues"/> 中每个数组的下标一一对应。
    /// 仅支持逐 die 属性的格式会填充（如三安 CSV 的 TEST/BIN CODE/POLAR/量测列）；
    /// 其他格式为空列表，消费方必须先判空。
    /// </summary>
    private readonly List<string> _dieAttributeColumns = [];
    public IReadOnlyList<string> DieAttributeColumns => _dieAttributeColumns;

    public void SetDieAttributeColumns(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        _dieAttributeColumns.Clear();
        _dieAttributeColumns.AddRange(columns);
    }

    private readonly Dictionary<(int X, int Y), string[]> _dieAttributeValues = [];

    /// <summary>按 (X,Y) 取 die 属性值数组（列顺序同 <see cref="DieAttributeColumns"/>）。</summary>
    public IReadOnlyDictionary<(int X, int Y), string[]> DieAttributeValues => _dieAttributeValues;

    public void SetDieAttributes(int x, int y, string[] values) => _dieAttributeValues[(x, y)] = values;

    public bool TryGetDieAttributes(int x, int y, out string[]? values) =>
        _dieAttributeValues.TryGetValue((x, y), out values);

    private readonly List<NeutralDefect> _defects = [];

    /// <summary>缺陷明细（仅缺陷清单类格式会填充，如 KLARF）。</summary>
    public IReadOnlyList<NeutralDefect> Defects => _defects;

    private readonly List<ImportIssue> _issues = [];
    public IReadOnlyList<ImportIssue> Issues => _issues;

    public void AddBin(NeutralBinDefinition def) => _binDefinitions[def.Code] = def;

    public void AddDie(NeutralDie die) => _dies[(die.X, die.Y)] = die;

    public void AddTransfer(NeutralTransfer transfer) => _transfers.Add(transfer);

    public void AddDefect(NeutralDefect defect) => _defects.Add(defect);

    public void AddIssue(string code, string message, bool isWarning = true) =>
        _issues.Add(new ImportIssue(code, message, isWarning));

    public NeutralDie? GetDie(int x, int y) =>
        _dies.TryGetValue((x, y), out var die) ? die : null;

    public IEnumerable<NeutralDie> GoodDies =>
        _dies.Values.Where(d => d.IsDie && d.Class == NeutralBinClass.Pass);

    /// <summary>按 bin 类别统计，用于快速做 map 一致性校验。</summary>
    public IReadOnlyDictionary<NeutralBinClass, int> ClassCounts() =>
        _dies.Values.GroupBy(d => d.Class)
            .ToDictionary(g => g.Key, g => g.Count());
}
