using WaferMap.Import.Model;

namespace WaferMap.Import.Abstractions;

/// <summary>已知晶圆图格式。新增格式只需在此加一个枚举值 + 一个 Reader。</summary>
public enum WaferMapFormat
{
    Unknown = 0,
    E142,
    CsvXyBin,
    Sinf,
    /// <summary>SEMI G85-1101 XML（Amkor / Camtek OQA 等老牌 probe 数据）。</summary>
    G85,
    /// <summary>TSK（Tokyo Seimitsu）探针台逐 die 二进制记录 .DAT（OP 头 + 6 字节网格记录）。</summary>
    TskDat,
    /// <summary>天通 Bump Bonder .wm2 文本图谱（INI 头 + [BinList] 逐字符类别网格）。</summary>
    Wm2,
    /// <summary>湖北三安 CSV 测试图谱（元数据区 + TEST/BIN/量测/PosX/PosY/POLAR 逐 die 节点记录）。</summary>
    SanAnCsv,
    /// <summary>大圭（DG）纯文本测试图谱（题头 Good Bin 声明 + 等长字符网格，逐 die bin 码可多位）。</summary>
    DgTxt,
    /// <summary>
    /// Wafer Information TXT 图谱（"============ Wafer Information() ===========" 题头 +
    /// ROWCT/COLCT/BinN 计数声明 + 等长字符网格，CR-only 换行，'.' 为空位）。
    /// </summary>
    WafInfoTxt,
    Klarf,
    Tel,
    Tff,
    /// <summary>SEMI STDF V4 测试记录流（.stdf/.stf），取 PRR 逐 die 坐标与 HARD_BIN 构图。</summary>
    Stf,
    /// <summary>Amkor 私有二进制 EG 图谱（.eg）：定长头 + 逐行变长 die 记录。</summary>
    Eg = 15,
    /// <summary>东京电子 TEL P8 V0 私有二进制图谱（.dat）：ASCII 头 + 逐行 (bin,flag) 记录。</summary>
    TelV0 = 16,
    /// <summary>东京电子 TEL P8 V1 私有二进制图谱（.rmp）：u16 行数 + 逐行 6 字节头 + 5 字节/die（Parity 位域 + dieData）。</summary>
    TelV1 = 17,
    Other,
}

/// <summary>
/// 格式探测输入。只读前若干字节 + 扩展名 + 可选厂内提示，
/// 保证识别过程不读整个大文件、不依赖第三方库。
/// </summary>
public readonly record struct FormatProbe(
    string? Extension,
    ReadOnlyMemory<byte> Head,
    string? Hint = null)
{
    /// <summary>把文件头解码为文本（宽松解码，坏字节替换为 U+FFFD）。</summary>
    public string HeadText => System.Text.Encoding.UTF8.GetString(Head.Span);
}

/// <summary>
/// 格式读取适配器。所有格式统一实现此接口，输出 NeutralWaferMap。
/// 这是"多对一"收敛点：分析层永远只见中性模型，不见文件格式。
/// </summary>
public interface IWaferMapReader
{
    WaferMapFormat Format { get; }

    IReadOnlyList<string> SupportedExtensions { get; }

    /// <summary>0..1 的匹配置信度，0 表示完全不匹配。</summary>
    double DetectConfidence(in FormatProbe probe);

    /// <summary>读取并归一化为中性模型；解析问题记录到 map.Issues，不轻易抛异常。</summary>
    NeutralWaferMap Read(string path);
}

/// <summary>格式写出适配器。目前提供 CSV/XYBin，后续可加 E142/SINF。</summary>
public interface IWaferMapWriter
{
    WaferMapFormat Format { get; }

    void Write(NeutralWaferMap map, string path);
}
