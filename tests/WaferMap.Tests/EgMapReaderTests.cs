using System.Buffers.Binary;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// EG 读取器测试：格式识别、样本同构字段映射、头部元数据保留、
/// 混合字节序、末行无尾标记，以及各类结构性错误。
/// </summary>
public sealed class EgMapReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-EgReader-" + Guid.NewGuid().ToString("N"));

    public EgMapReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteSample(byte[]? bytes = null, string name = "sample.eg")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes ?? EgTestSupport.Sample());
        return path;
    }

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_ShouldRecognizeEg_ByMagicAndVersion()
    {
        var bytes = EgTestSupport.Sample();
        var probe = new FormatProbe(".eg", bytes.AsMemory(0, Math.Min(2048, bytes.Length)));

        var (reader, score) = WaferMapFormatDetector.CreateDefault().DetectWithScore(probe);

        Assert.IsType<EgMapReader>(reader);
        Assert.True(score >= 0.99, $"置信度应接近 1，实际 {score:F2}");
    }

    [Fact]
    public void Detect_ShouldRejectWrongMagic()
    {
        var probe = new FormatProbe(".eg", "XX    WAFER-EG-01"u8.ToArray().AsMemory());
        Assert.Equal(0, new EgMapReader().DetectConfidence(probe));
    }

    [Fact]
    public void Detect_ShouldWeightExtensionLowerThanContent()
    {
        var bytes = EgTestSupport.Sample();
        var withExt = new FormatProbe(".eg", bytes.AsMemory(0, 64));
        var noExt = new FormatProbe(".dat", bytes.AsMemory(0, 64));
        Assert.True(new EgMapReader().DetectConfidence(withExt) > new EgMapReader().DetectConfidence(noExt));
    }

    [Fact]
    public void Import_WithNonEgBinary_ShouldThrowUnsupported()
    {
        var path = Path.Combine(_dir, "plain.eg");
        File.WriteAllBytes(path, "this is not an EG map"u8.ToArray());
        Assert.Throws<UnsupportedWaferMapFormatException>(() => new WaferMapImporter().Import(path));
    }

    // ---------- 正常解析 ----------

    [Fact]
    public void Read_Sample_ShouldParse96DiesWithMappedGrid()
    {
        var map = new EgMapReader().Read(WriteSample());

        Assert.Equal(WaferMapFormat.Eg, map.Format);
        Assert.Equal(12, map.Layout.Columns);
        Assert.Equal(10, map.Layout.Rows);
        Assert.Equal(96, map.Dies.Count);
        Assert.Equal(87, map.GoodDies.Count());
        Assert.Equal(9, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(2, map.BinDefinitions.Count);
    }

    [Fact]
    public void Read_Sample_ShouldMapOneBasedStartColumnToZeroBasedX()
    {
        var map = new EgMapReader().Read(WriteSample());

        // EG 第 1 行从起始列 4（1 基）开始 → 中性 X=3..8, Y=0，全为良品。
        Assert.Null(map.GetDie(0, 0));
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal("1", map.GetDie(3, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(8, 0)?.Class);

        // EG 第 2 行从起始列 3 开始，第 3 颗为缺陷 → 中性 (X=4, Y=1)。
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
        Assert.Equal("2", map.GetDie(4, 1)?.BinCode);
    }

    [Fact]
    public void Read_Sample_ShouldPreserveRawHeaderInMetadata()
    {
        var map = new EgMapReader().Read(WriteSample());

        Assert.Equal("WAFER-EG-01", map.Metadata["EgVersion"]);
        Assert.Equal("40", map.Metadata["EgFieldA"]);
        Assert.Equal("40", map.Metadata["EgFieldB"]);
        Assert.Equal("87", map.Metadata["EgField5A"]);
        Assert.Equal(EgMapReader.HeaderSize * 2, map.Metadata["EgRawHeader"].Length);
        Assert.Equal(EgTestSupport.Sample().AsSpan(0, EgMapReader.HeaderSize).ToArray(),
            Convert.FromHexString(map.Metadata["EgRawHeader"]));
    }

    [Fact]
    public void Read_WithMultipleRunsPerRow_ShouldAllowNonContinuousSegments()
    {
        // 头部 Rows=1, Columns=8；两条记录同属第 1 行，(1..2) 与 (5..6) 两段。
        var bytes = EgTestSupport.Minimal(1, 8, 1, 1, omitTail: false, 1, 1);
        var buf = new List<byte>(bytes);
        EgTestSupport.AppendRecord(buf, 5, 1, 2, _ => 2);
        File.WriteAllBytes(Path.Combine(_dir, "two-runs.eg"), buf.ToArray());

        var map = new EgMapReader().Read(Path.Combine(_dir, "two-runs.eg"));

        Assert.Equal(4, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 0)?.Class);
        Assert.Null(map.GetDie(2, 0));
    }

    [Fact]
    public void Read_WithCustomPassFailBins_ShouldReclassify()
    {
        var map = new EgMapReader(passBin: 3, failBin: 4).Parse(EgTestSupport.Minimal(1, 3, 1, 1, 3, 4, 5));

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 0)?.Class);
        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(2, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "EG_UNKNOWN_BIN");
    }

    [Fact]
    public void Read_ShouldFlagNonZeroFlagsAndTerminator()
    {
        var bytes = EgTestSupport.Minimal(1, 4, 1, 1, omitTail: false, 1, 1);
        var buf = new List<byte>(bytes);
        // 第一条记录标志位在 0x76+6..7；追加的第二条记录带非零尾标记。
        buf[0x76 + 6] = 0;
        buf[0x76 + 7] = 9;
        EgTestSupport.AppendRecord(buf, 3, 1, 1, _ => 2, omitTail: true);
        EgTestSupport.AppendU32Be(buf, 0x01020304);

        var map = new EgMapReader().Parse(buf.ToArray());

        Assert.Contains(map.Issues, i => i.Code == "EG_NONZERO_FLAGS");
        Assert.Contains(map.Issues, i => i.Code == "EG_NONZERO_TERMINATOR");
    }

    [Fact]
    public void Read_WithShortTail_ShouldRecordIssueNotThrow()
    {
        var bytes = EgTestSupport.Minimal(1, 2, 1, 1, 1, 1);
        var buf = new List<byte>(bytes) { 0x00, 0x00 }; // 不足 4 字节尾标记

        var map = new EgMapReader().Parse(buf.ToArray());

        Assert.Equal(2, map.Dies.Count);
        Assert.Contains(map.Issues, i => i.Code == "EG_SHORT_TERMINATOR");
    }

    // ---------- 结构性错误 ----------

    [Fact]
    public void Parse_WithTooShortData_ShouldThrowEgParseException()
    {
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(new byte[10]));
    }

    [Fact]
    public void Parse_WithWrongMagic_ShouldThrowEgParseException()
    {
        var bytes = EgTestSupport.Sample();
        bytes[0] = (byte)'X';
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithUnsupportedVersion_ShouldThrowEgParseException()
    {
        var bytes = EgTestSupport.Sample();
        bytes[0x06] = (byte)'X';
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithZeroRowsOrColumns_ShouldThrowEgParseException()
    {
        var noRows = EgTestSupport.Sample();
        BinaryPrimitives.WriteUInt16LittleEndian(noRows.AsSpan(0x4E, 2), 0);
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(noRows));

        var noCols = EgTestSupport.Sample();
        BinaryPrimitives.WriteUInt16LittleEndian(noCols.AsSpan(0x52, 2), 0);
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(noCols));
    }

    [Fact]
    public void Parse_WithColumnOverflow_ShouldThrowEgParseException()
    {
        // 起始列 10 + 2 die > 列数 8
        var bytes = EgTestSupport.Minimal(1, 8, 10, 1, 1, 1);
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithRowOutOfRange_ShouldThrowEgParseException()
    {
        var bytes = EgTestSupport.Minimal(2, 8, 1, 5, 1);
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithTruncatedDieData_ShouldThrowEgParseException()
    {
        var bytes = EgTestSupport.Minimal(1, 8, 1, 1, 1, 1, 1);
        var truncated = bytes[..^2]; // 砍掉 2 个 die 字节
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(truncated));
    }

    [Fact]
    public void Parse_WithDuplicateCoordinates_ShouldThrowEgParseException()
    {
        var bytes = EgTestSupport.Minimal(1, 8, 1, 1, omitTail: false, 1, 1);
        var buf = new List<byte>(bytes);
        EgTestSupport.AppendRecord(buf, 2, 1, 1, _ => 2); // 与首条 (X=1) 重叠
        Assert.Throws<EgParseException>(() => new EgMapReader().Parse(buf.ToArray()));
    }

    [Fact]
    public void Parse_WithTrailingPartialHeader_ShouldRecordIssueNotThrow()
    {
        var bytes = EgTestSupport.Minimal(1, 8, 1, 1, omitTail: false, 1);
        var buf = new List<byte>(bytes) { 0x00, 0x01, 0x02 }; // 3 字节残缺记录头

        var map = new EgMapReader().Parse(buf.ToArray());

        Assert.Single(map.Dies);
        Assert.Contains(map.Issues, i => i.Code == "EG_TRAILING_BYTES");
    }

    [Fact]
    public void Read_WithMissingFile_ShouldThrowFileNotFound()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new EgMapReader().Read(Path.Combine(_dir, "missing.eg")));
    }
}
