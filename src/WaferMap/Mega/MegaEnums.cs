namespace WaferMap.Mega;

/// <summary>
/// 图谱文件类型。与参考项目 <c>InteVega.CBB.AOI.Wafer.Enum.MapFileType</c> 的取值与语义保持一致。
/// </summary>
public enum MapFileType
{
    /// <summary>二进制数据流，日本东京精密株式会社（Tokyo Seimitsu Co., Ltd.）开发的 map 测试数据格式。</summary>
    Tsk = 0,

    /// <summary>二进制数据流，日本东京电子（Tokyo Electron）公司开发的 map 测试数据格式，V0 版本。</summary>
    Tel = 1,

    /// <summary>二进制数据流，泰瑞达公司（Teradyne）公司开发的（ATE）数据格式。</summary>
    STDF = 2,

    /// <summary>Xml，SECS 行业标准协议网页载体格式。</summary>
    SemiG85 = 3,

    /// <summary>CSV 表格形式（Comma-Separated Values）格式。</summary>
    CSV = 4,

    /// <summary>文本载体，KLARF 格式，美国科磊公司（KLA Corporation）开发的 map 测试数据格式。</summary>
    Klarf = 5,

    /// <summary>文本载体，Mega 开发解析 TXT 格式。</summary>
    MegaTXT = 6,

    /// <summary>脚本，C# 语言的脚本文件，包含生成 map 数据的解析及导出逻辑和规则。</summary>
    Script = 7,

    /// <summary>人工智能（AI）图谱。</summary>
    AI = 8,

    /// <summary>CAD，DWG 格式文件。</summary>
    DWG = 9,
}

/// <summary>
/// 图谱方向。与参考项目 <c>InteVega.CBB.AOI.Wafer.Enum.MapDirection</c> 的取值与语义保持一致。
/// </summary>
public enum MapDirection
{
    /// <summary>从左向右，从上向下。</summary>
    LU,

    /// <summary>从右向左，从上向下。</summary>
    RU,

    /// <summary>从右向左，从下向上。</summary>
    RD,

    /// <summary>从左向右，从下向上。</summary>
    LD,
}

/// <summary>
/// Die 类型。与参考项目 <c>Mega.Blade.Core.Models.DieType</c> 的取值与语义保持一致。
/// </summary>
public enum DieType
{
    /// <summary>良品 Die。</summary>
    GoodDie,

    /// <summary>检测之后良品 Die（参考项目标记为过时，保留以对齐枚举值）。</summary>
    GoodDie_Defaut,

    /// <summary>检测默认的缺陷 Die（参考项目标记为过时，保留以对齐枚举值）。</summary>
    DefectDie_Defaut,

    /// <summary>缺陷 Die。</summary>
    DefectDie,

    /// <summary>参考 Die。</summary>
    ReferenceDie,

    /// <summary>来料缺陷 Die。</summary>
    OriginalDie,

    /// <summary>空白 Die。</summary>
    BlankDie,

    /// <summary>无效 Die。</summary>
    ForBiddenDie,

    /// <summary>匹配失败 Die。</summary>
    MatchFailDie,

    /// <summary>异常 Die。</summary>
    ExceptionDie,
}
