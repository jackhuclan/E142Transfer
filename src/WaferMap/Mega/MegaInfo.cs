namespace WaferMap.Mega;

/// <summary>
/// 图谱信息。字段与参考项目 <c>InteVega.CBB.AOI.Wafer.MapInfo</c> 对齐。
/// </summary>
public class MapInfo
{
    /// <summary>图谱名称，唯一识别码。</summary>
    public string? Name { get; set; }

    /// <summary>图谱文件绝对路径。</summary>
    public string? Path { get; set; }

    /// <summary>Die-X 间距。</summary>
    public float XDIES { get; set; }

    /// <summary>Die-Y 间距。</summary>
    public float YDIES { get; set; }

    /// <summary>Die 总数。</summary>
    public int TotalDice { get; set; }

    /// <summary>Row 总数。</summary>
    public int RowCount { get; set; }

    /// <summary>Col 总数。</summary>
    public int ColCount { get; set; }

    /// <summary>图谱方向。</summary>
    public MapDirection Direction { get; set; } = MapDirection.LU;

    /// <summary>图谱列偏移。</summary>
    public int ColOffset { get; set; } = 0;

    /// <summary>图谱行偏移。</summary>
    public int RowOffset { get; set; } = 0;

    /// <summary>参考 Die-Row。</summary>
    public int ReferenceDieX { get; set; }

    /// <summary>参考 Die-Col。</summary>
    public int ReferenceDieY { get; set; }

    /// <summary>参考点距圆心的物理距离（参考 die - 圆心）。</summary>
    public float REFPX2Circle { get; set; }

    /// <summary>参考点距圆心的物理距离（参考 die - 圆心）。</summary>
    public float REFPY2Circle { get; set; }

    public string? Device { get; set; }

    public string? Lot { get; set; }

    public string? Wafer { get; set; }

    public string? FlatPosition { get; set; }

    public string? DUTMS { get; set; }

    public string? BCEQU { get; set; }
}

/// <summary>
/// Bin 汇总模型。字段与参考项目 <c>InteVega.CBB.AOI.Wafer.BinSumModel</c> 对齐。
/// </summary>
public class BinSumModel
{
    public string? CategoryName;

    public string? BinCode;

    public int Index;

    public int Count;
}

/// <summary>
/// TXT 解析规则信息。字段与参考项目 <c>InteVega.CBB.AOI.Wafer.ImportMapInfo</c> 对齐。
/// 中性模型不携带 TXT 解析规则，转换时保留默认值。
/// </summary>
public class ImportMapInfo
{
    public int TopColCount;

    public int MapColCount;

    public int MapRowCount;

    public int BonColCount;

    public int ReColCount;

    public int DigitCount;

    public int Numeralsystem;

    public int TailColCount;

    public string? SplitSymbol;

    public string ScriptName = string.Empty;
}

/// <summary>
/// 图谱信息聚合。字段与参考项目 <c>InteVega.CBB.AOI.Wafer.WaferMapInfo</c> 对齐，
/// 是中性与参考图谱数据之间的桥接载体。
/// </summary>
public class WaferMapInfo
{
    /// <summary>图谱类型。</summary>
    public MapFileType MapType { get; set; } = MapFileType.Tsk;

    /// <summary>二进制数据流，原始图谱数据（中性模型不携带，保留为空）。</summary>
    public byte[]? DATBytes { get; set; }

    /// <summary>Die 集合。</summary>
    public List<Die> DieList { get; set; } = [];

    /// <summary>TXT 文件中记录的 TXT 解析规则。</summary>
    public ImportMapInfo TXTInfo = new();

    /// <summary>图谱信息，包含图谱方向、图谱偏移、参考点距圆心的物理距离等信息。</summary>
    public MapInfo MapInfo { get; set; } = new();

    /// <summary>Bin 汇总分类。</summary>
    public List<BinSumModel> Categories { get; set; } = [];
}
