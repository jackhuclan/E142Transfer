using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// TelV0 读取器测试：格式识别、样本同构字段映射、头部元数据保留、flag 属性、
/// 网格推断、bin 口径覆盖，以及各类结构性错误与告警。
/// </summary>
public sealed class TelV0MapReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-TelV0Reader-" + Guid.NewGuid().ToString("N"));

    public TelV0MapReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteSample(byte[]? bytes = null, string name = "sample.dat")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes ?? TelV0TestSupport.Sample());
        return path;
    }

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_ShouldRecognizeTelV0_ByMagic()
    {
        var bytes = TelV0TestSupport.Sample();
        var probe = new FormatProbe(".dat", bytes.AsMemory(0, Math.Min(2048, bytes.Length)));

        var (reader, score) = WaferMapFormatDetector.CreateDefault().DetectWithScore(probe);

        Assert.IsType<TelV0MapReader>(reader);
        Assert.True(score >= 0.99, $"置信度应接近 1，实际 {score:F2}");
    }

    [Fact]
    public void Detect_ShouldRejectWrongMagic()
    {
        var probe = new FormatProbe(".dat", "XXL-P8-V0-DEMO"u8.ToArray().AsMemory());
        Assert.Equal(0, new TelV0MapReader().DetectConfidence(probe));
    }

    [Fact]
    public void Detect_ShouldWeightExtensionLowerThanContent()
    {
        var bytes = TelV0TestSupport.Sample();
        var withExt = new FormatProbe(".dat", bytes.AsMemory(0, 128));
        var noExt = new FormatProbe("", bytes.AsMemory(0, 128));
        Assert.True(new TelV0MapReader().DetectConfidence(withExt) >
                    new TelV0MapReader().DetectConfidence(noExt));
    }

    [Fact]
    public void Detect_ShouldNotConfuseWithTskDat()
    {
        // TSK DAT 同为 .dat 扩展名，但 magic 不同，互不抢占。
        var tskHead = "OP"u8.ToArray();
        Assert.Equal(0, new TelV0MapReader().DetectConfidence(
            new FormatProbe(".dat", tskHead.AsMemory())));
    }

    [Fact]
    public void Import_WithNonTelV0Binary_ShouldThrowUnsupported()
    {
        var path = Path.Combine(_dir, "plain.dat");
        File.WriteAllBytes(path, "this is not a TelV0 map"u8.ToArray());
        Assert.Throws<UnsupportedWaferMapFormatException>(() => new WaferMapImporter().Import(path));
    }

    // ---------- 正常解析 ----------

    [Fact]
    public void Read_Sample_ShouldParse96DiesWithInferredGrid()
    {
        var map = new TelV0MapReader().Read(WriteSample());

        Assert.Equal(WaferMapFormat.TelV0, map.Format);
        Assert.Equal(12, map.Layout.Columns);   // 由记录推断：max(起始列 + die数 - 1)
        Assert.Equal(10, map.Layout.Rows);      // 由记录条数推断
        Assert.Equal(96, map.Dies.Count);
        Assert.Equal(87, map.GoodDies.Count());
        Assert.Equal(9, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(2, map.BinDefinitions.Count);
    }

    [Fact]
    public void Read_Sample_ShouldMapOneBasedStartColumnToZeroBasedX()
    {
        var map = new TelV0MapReader().Read(WriteSample());

        // 第 1 行从起始列 4（1 基）开始 → 中性 X=3..8, Y=0，全为良品。
        Assert.Null(map.GetDie(0, 0));
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal("1", map.GetDie(3, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(8, 0)?.Class);

        // 第 2 行从起始列 3 开始，第 3 颗为缺陷 → 中性 (X=4, Y=1)。
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
        Assert.Equal("2", map.GetDie(4, 1)?.BinCode);
    }

    [Fact]
    public void Read_Sample_ShouldPreserveRawHeaderAndGridInferredFlag()
    {
        var map = new TelV0MapReader().Read(WriteSample());

        Assert.Equal("TEL-P8-V0-DEMO", map.Metadata["TelV0Magic"]);
        Assert.Equal("true", map.Metadata["TelV0GridInferred"]);
        Assert.Equal(TelV0MapReader.HeaderSize * 2, map.Metadata["TelV0RawHeader"].Length);
        Assert.Equal(TelV0TestSupport.Sample().AsSpan(0, TelV0MapReader.HeaderSize).ToArray(),
            Convert.FromHexString(map.Metadata["TelV0RawHeader"]));
    }

    [Fact]
    public void Read_Sample_ShouldPreserveFlagsAsDieAttributes()
    {
        var map = new TelV0MapReader().Read(WriteSample());

        Assert.Collection(map.DieAttributeColumns, c => Assert.Equal("TelV0Flag", c));
        Assert.True(map.TryGetDieAttributes(3, 0, out var passAttrs));
        Assert.Equal("0", passAttrs![0]);   // bin 1 → flag 0
        Assert.True(map.TryGetDieAttributes(4, 1, out var failAttrs));
        Assert.Equal("1", failAttrs![0]);   // bin 2 → flag 1
    }

    [Fact]
    public void Read_Sample_ShouldRecordNoIssues()
    {
        var map = new TelV0MapReader().Read(WriteSample());
        Assert.Empty(map.Issues);
    }

    [Fact]
    public void Read_WithCustomFlags_ShouldPreserveVerbatim()
    {
        // 构造头 + 两条自定义 flag 的 die（flag 与 bin 无关联，验证原样保留）。
        var buf = new List<byte>(TelV0TestSupport.Header());
        TelV0TestSupport.AppendRecord(buf, 1, 2,
            i => i == 0 ? ((byte)1, (byte)7) : ((byte)2, (byte)99));
        var map = new TelV0MapReader().Parse(buf.ToArray());

        Assert.True(map.TryGetDieAttributes(0, 0, out var a0));
        Assert.Equal("7", a0![0]);
        Assert.True(map.TryGetDieAttributes(1, 0, out var a1));
        Assert.Equal("99", a1![0]);
        // flag 不参与类别判定：bin 仍是类别依据。
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
    }

    [Fact]
    public void Read_WithCustomPassFailBins_ShouldReclassify()
    {
        var map = new TelV0MapReader(passBin: 3, failBin: 4)
            .Parse(TelV0TestSupport.Minimal(1, 3, 4, 5));

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 0)?.Class);
        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(2, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "TELV0_UNKNOWN_BIN");
    }

    [Fact]
    public void Read_WithMultipleRecordsPerRowConcept_ShouldInferColumns()
    {
        // 两条记录：起始列 2 宽 3 → 覆盖列 2..4；起始列 6 宽 2 → 覆盖列 6..7。
        // 行号由记录序号决定，因此这两条是第 1、2 行；列数推断为 max(4,7)=7。
        var buf = new List<byte>(TelV0TestSupport.Header());
        TelV0TestSupport.AppendBins(buf, 2, 1, 1, 1);
        TelV0TestSupport.AppendBins(buf, 6, 1, 1);
        var map = new TelV0MapReader().Parse(buf.ToArray());

        Assert.Equal(7, map.Layout.Columns);
        Assert.Equal(2, map.Layout.Rows);
        Assert.Equal(5, map.Dies.Count);
        Assert.Null(map.GetDie(0, 0));          // 第 1 行起始列 2 → X=1
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(1, 0)?.Class);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(5, 1)?.Class);
    }

    [Fact]
    public void Read_WithTrailingBytes_ShouldRecordIssueNotThrow()
    {
        var buf = new List<byte>(TelV0TestSupport.Minimal(1, 1));
        buf.AddRange([0x00, 0x01, 0x02]); // 3 字节残缺记录头

        var map = new TelV0MapReader().Parse(buf.ToArray());

        Assert.Single(map.Dies);
        Assert.Contains(map.Issues, i => i.Code == "TELV0_TRAILING_BYTES");
    }

    // ---------- 结构性错误 ----------

    [Fact]
    public void Parse_WithTooShortData_ShouldThrowTelV0ParseException()
    {
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(new byte[10]));
    }

    [Fact]
    public void Parse_WithWrongMagic_ShouldThrowTelV0ParseException()
    {
        var bytes = TelV0TestSupport.Sample();
        bytes[0] = (byte)'X';
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithWrongNewline_ShouldThrowTelV0ParseException()
    {
        var bytes = TelV0TestSupport.Sample();
        bytes[0x3D] = 0x20;
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithZeroStartColumn_ShouldThrowTelV0ParseException()
    {
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(
            TelV0TestSupport.Minimal(0, 1, 1)));
    }

    [Fact]
    public void Parse_WithOverflowColumn_ShouldThrowTelV0ParseException()
    {
        // 起始列 = 65535，die 数 = 2 → 列范围 65535..65536 超出上限。
        var overflow = new List<byte>(TelV0TestSupport.Header());
        overflow.Add(0xFF); overflow.Add(0xFF); overflow.Add(0x00); overflow.Add(0x00);
        overflow.Add(2);
        overflow.AddRange([1, 0, 1, 0]);
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(overflow.ToArray()));
    }

    [Fact]
    public void Parse_WithTruncatedDieData_ShouldThrowTelV0ParseException()
    {
        var bytes = TelV0TestSupport.Sample();
        var truncated = bytes[..^2]; // 砍掉最后一颗 die 的 2 字节
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(truncated));
    }

    [Fact]
    public void Parse_WithMultipleRecords_ShouldAssignSequentialRows()
    {
        // TelV0 行号 = 记录序号，两条记录天然落在不同行，结构上不产生重复坐标。
        var buf = new List<byte>(TelV0TestSupport.Header());
        TelV0TestSupport.AppendBins(buf, 1, 1, 1);   // 第 1 行 X=0,1
        TelV0TestSupport.AppendBins(buf, 2, 1);      // 第 2 行 X=1

        var map = new TelV0MapReader().Parse(buf.ToArray());

        Assert.Equal(3, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(1, 0)?.Class);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(1, 1)?.Class);
        Assert.Empty(map.Issues);
    }

    [Fact]
    public void Parse_WithNoRecords_ShouldThrowTelV0ParseException()
    {
        // 头之后只有 4 字节（不足完整记录头）→ 尾部残留被记 issue，但无记录 → 抛异常。
        var buf = new List<byte>(TelV0TestSupport.Header()) { 0x00, 0x00, 0x00, 0x00 };
        Assert.Throws<TelV0ParseException>(() => new TelV0MapReader().Parse(buf.ToArray()));
    }

    [Fact]
    public void Read_WithMissingFile_ShouldThrowFileNotFound()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new TelV0MapReader().Read(Path.Combine(_dir, "missing.dat")));
    }
}
