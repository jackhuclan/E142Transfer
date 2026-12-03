namespace WaferMap.Mega;

/// <summary>
/// 图谱翻转类型。与参考项目 <c>InteVega.CBB.AOI.Wafer.Models.Recipe.Die.MapReserveType</c> 的取值与语义保持一致。
/// </summary>
public enum MapReserveType
{
    None,

    /// <summary>水平翻转。</summary>
    Horizontal,

    /// <summary>垂直旋转。</summary>
    Vertical,

    /// <summary>90 度旋转。</summary>
    Rotate90,

    /// <summary>180 度旋转。</summary>
    Rotate180,

    /// <summary>270 度旋转。</summary>
    Rotate270,
}

/// <summary>
/// 行方向。与参考项目 <c>Mega.Blade.Core.Enums.MapRowDirection</c> 的取值与语义保持一致。
/// </summary>
public enum MapRowDirection
{
    UpToDown,
    DownToUp,
    无指定,
}

/// <summary>
/// 列方向。与参考项目 <c>Mega.Blade.Core.Enums.MapColDirection</c> 的取值与语义保持一致。
/// </summary>
public enum MapColDirection
{
    LeftToRight,
    RightToLeft,
    无指定,
}

/// <summary>
/// SINF 图谱 Die 记录。字段与参考项目 <c>Mega.Blade.Core.Models.SinfDie</c> 对齐：
/// <list type="bullet">
/// <item><see cref="Coordinate"/> 用 <see cref="MegaPoint"/> 替代 <c>System.Drawing.Point</c>
///   （避免在跨平台库中引入 System.Drawing 依赖）。</item>
/// <item>参考项目中的 <c>DiePosInWaferMap</c> / <c>RectInMapLocate</c>（<c>RectangleF</c>）
///   属于设备视场/平台坐标，中性模型不携带，故不保留。</item>
/// </list>
/// </summary>
public class SinfDie
{
    /// <summary>
    /// 行列坐标。
    /// <para>X → 行（1 基）</para>
    /// <para>Y → 列（1 基）</para>
    /// </summary>
    public MegaPoint Coordinate { get; set; }

    /// <summary>DieCode。</summary>
    public string DieCode { get; set; } = string.Empty;

    /// <summary>Die 层级。</summary>
    public int DieLevel { get; set; }

    /// <summary>Die 类型。</summary>
    public DieType DieType { get; set; } = DieType.GoodDie;

    public override string ToString() => $"{Coordinate.X}-{Coordinate.Y}";
}

/// <summary>
/// SINF 图谱配方信息。字段与参考项目 <c>Mega.Blade.Core.Models.SinfDieInfo</c> 对齐：
/// <list type="bullet">
/// <item>不携带 ProtoBuf 特性（<c>[ProtoContract]</c> / <c>[ProtoMember]</c>），序列化由消费方自行处理。</item>
/// <item><c>Lazy&lt;List&lt;SinfDie&gt;&gt;</c> 简化为普通 <see cref="List{T}"/> 属性。</item>
/// <item>参考项目中的 <c>SmoothingMode</c> / <c>InterpolationMode</c>（<c>System.Drawing.Drawing2D</c>）
///   属于渲染参数，与图谱数据语义无关，故不保留。</item>
/// <item>中性模型不携带的 MPW / DAT 二进制等字段保留为默认值，见 <see cref="NeutralToSinfDieConverter"/>。</item>
/// </list>
/// </summary>
public class SinfDieInfo
{
    public string Device { get; set; } = string.Empty;

    public string Lot { get; set; } = string.Empty;

    public string Wafer { get; set; } = string.Empty;

    /// <summary>Flat 位置。</summary>
    public string FlatPosition { get; set; } = string.Empty;

    /// <summary>Row 总数。</summary>
    public int RowCount { get; set; }

    /// <summary>Col 总数。</summary>
    public int ColCount { get; set; }

    /// <summary>BCEQU 条码。</summary>
    public string BCEQU { get; set; } = string.Empty;

    /// <summary>参考 Die-Row。</summary>
    public int ReferenceDieX { get; set; }

    /// <summary>参考 Die-Col。</summary>
    public int ReferenceDieY { get; set; }

    public string DUTMS { get; set; } = string.Empty;

    /// <summary>Die-X 间距。</summary>
    public float XDIES { get; set; }

    /// <summary>Die-Y 间距。</summary>
    public float YDIES { get; set; }

    /// <summary>图谱类型。</summary>
    public MapFileType SinfType { get; set; } = MapFileType.Tsk;

    /// <summary>原始 DAT 文件名（中性模型只保留来源路径的文件名部分）。</summary>
    public string OriginDATName { get; set; } = string.Empty;

    /// <summary>原始 DAT 二进制数据（中性模型不携带，保留为空）。</summary>
    public byte[]? DATBytes { get; set; }

    /// <summary>Die 集合。</summary>
    public List<SinfDie> SinfDieList { get; set; } = [];

    /// <summary>图谱翻转类型（与原始图谱对比）。</summary>
    public MapReserveType ReserveType { get; set; } = MapReserveType.None;

    /// <summary>Die 总数。</summary>
    public int TotalDice { get; set; }

    /// <summary>导入的版本号。</summary>
    public int Version { get; set; }

    /// <summary>参考点距圆心的物理距离（参考 die - 圆心）。</summary>
    public float REFPX2Circle { get; set; }

    /// <summary>参考点距圆心的物理距离（参考 die - 圆心）。</summary>
    public float REFPY2Circle { get; set; }

    /// <summary>SinfDieInfo 自身的结构版本号。</summary>
    public int SinfDieInfoVersion { get; set; }

    /// <summary>数据区行头部（仅 MegaTXT 等文本格式有意义）。</summary>
    public string RowHead { get; set; } = string.Empty;

    /// <summary>列偏移。</summary>
    public int ColOffset { get; set; }

    /// <summary>行偏移。</summary>
    public int RowOffset { get; set; }

    /// <summary>行方向。</summary>
    public MapRowDirection RowDirection { get; set; } = MapRowDirection.无指定;

    /// <summary>列方向。</summary>
    public MapColDirection ColDirection { get; set; } = MapColDirection.无指定;

    /// <summary>数据区行尾部（仅 MegaTXT 等文本格式有意义）。</summary>
    public string RowBottom { get; set; } = string.Empty;

    /// <summary>图谱晶圆尺寸。</summary>
    public int WaferSize { get; set; }

    /// <summary>OKCodes 条码（良品 Die 的 bin 码去重列表）。</summary>
    public List<string> OkSelectDieCodes { get; set; } = [];

    /// <summary>MPW 图谱 Die 类型映射（中性模型不携带，保留为空）。</summary>
    public List<RegionTypeInfo> RegionTypeInfos { get; set; } = [];

    public List<double> MPWDieWidth { get; set; } = [];

    public List<double> MPWDieHeight { get; set; } = [];

    /// <summary>
    /// MPW。字段与参考项目 <c>Mega.Blade.Core.Models.RegionTypeInfo</c> 对齐。
    /// </summary>
    public class RegionTypeInfo
    {
        /// <summary>Die 类型。</summary>
        public string DieRegionType { get; set; } = string.Empty;

        /// <summary>Bin 等级。</summary>
        public HashSet<int> BinLevel { get; set; } = [];
    }
}
