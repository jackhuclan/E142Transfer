using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// TelV1（RMP）读取器测试：结构识别、样本同构映射、Parity 解码、dieData 属性、
/// 网格推断、元数据保留，以及各类结构性错误与告警。
/// </summary>
public sealed class TelV1MapReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-TelV1Reader-" + Guid.NewGuid().ToString("N"));

    public TelV1MapReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteSample(byte[]? bytes = null, string name = "sample.rmp")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes ?? TelV1TestSupport.Sample());
        return path;
    }

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_ShouldRecognizeTelV1_ByStructure()
    {
        var bytes = TelV1TestSupport.Sample();
        var probe = new FormatProbe(".rmp", bytes.AsMemory());

        var (reader, score) = WaferMapFormatDetector.CreateDefault().DetectWithScore(probe);

        Assert.IsType<TelV1MapReader>(reader);
        Assert.True(score >= 0.99, $"置信度应接近 1，实际 {score:F2}");
    }

    [Fact]
    public void Detect_ShouldRecognizeSampleThroughImporter()
    {
        var outcome = new WaferMapImporter().Import(WriteSample());

        Assert.Equal(WaferMapFormat.TelV1, outcome.Format);
        Assert.IsType<TelV1MapReader>(outcome.Reader);
    }

    [Fact]
    public void Detect_ShouldRejectRandomBytes()
    {
        var bytes = new byte[542];
        Random.Shared.NextBytes(bytes);
        Assert.Equal(0, new TelV1MapReader().DetectConfidence(
            new FormatProbe(".rmp", bytes.AsMemory())));
    }

    [Fact]
    public void Detect_ShouldWeightRmpExtensionButNotRequireIt()
    {
        var bytes = TelV1TestSupport.Sample();
        var withRmp = new TelV1MapReader().DetectConfidence(new FormatProbe(".rmp", bytes.AsMemory()));
        var noExt = new TelV1MapReader().DetectConfidence(new FormatProbe("", bytes.AsMemory()));
        Assert.True(withRmp > noExt);
        Assert.True(noExt >= 0.5);
    }

    [Fact]
    public void Detect_ShouldNotConfuseWithTelV0OrTskDat()
    {
        var reader = new TelV1MapReader();
        Assert.Equal(0, reader.DetectConfidence(
            new FormatProbe(".dat", "TEL-P8-V0-DEMO"u8.ToArray().AsMemory())));
        Assert.Equal(0, reader.DetectConfidence(
            new FormatProbe(".dat", "OP"u8.ToArray().AsMemory())));
    }

    [Fact]
    public void Detect_ShouldReturnZeroForTooShortHead()
    {
        Assert.Equal(0, new TelV1MapReader().DetectConfidence(
            new FormatProbe(".rmp", new byte[2].AsMemory())));
    }

    [Fact]
    public void Import_WithNonTelV1Binary_ShouldThrowUnsupported()
    {
        var path = Path.Combine(_dir, "plain.rmp");
        File.WriteAllBytes(path, "this is not a TelV1 map"u8.ToArray());
        Assert.Throws<UnsupportedWaferMapFormatException>(() => new WaferMapImporter().Import(path));
    }

    // ---------- 正常解析 ----------

    [Fact]
    public void Read_Sample_ShouldParse96DiesWithInferredGrid()
    {
        var map = new TelV1MapReader().Read(WriteSample());

        Assert.Equal(WaferMapFormat.TelV1, map.Format);
        Assert.Equal(12, map.Layout.Columns);
        Assert.Equal(10, map.Layout.Rows);
        Assert.Equal(96, map.Dies.Count);
        Assert.Equal(87, map.GoodDies.Count());
        Assert.Equal(9, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(2, map.BinDefinitions.Count);
        Assert.Empty(map.Issues);
    }

    [Fact]
    public void Read_Sample_ShouldMapOneBasedStartColumnToZeroBasedX()
    {
        var map = new TelV1MapReader().Read(WriteSample());

        // 第 1 行起始列 4 → X=3..8，全良品；第 2 行起始列 3，第 3 颗缺陷 → X=4,Y=1。
        Assert.Null(map.GetDie(0, 0));
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal("1", map.GetDie(3, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(8, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
        Assert.Equal("2", map.GetDie(4, 1)?.BinCode);
    }

    [Fact]
    public void Read_Sample_ShouldPreserveParityAndDieDataAttributes()
    {
        var map = new TelV1MapReader().Read(WriteSample());

        Assert.Equal([TelV1MapReader.BinDataAttribute, TelV1MapReader.DieDataAttribute],
            map.DieAttributeColumns.ToArray());

        Assert.True(map.TryGetDieAttributes(3, 0, out var good));
        Assert.Equal("2", good![0]);
        Assert.Equal("0", good[1]);

        Assert.True(map.TryGetDieAttributes(4, 1, out var fail));
        Assert.Equal("4", fail![0]);
        Assert.Equal("1", fail[1]);
    }

    [Fact]
    public void Read_Sample_ShouldKeepInferenceMetadata()
    {
        var map = new TelV1MapReader().Read(WriteSample());

        Assert.Equal("10", map.Metadata["TelV1RowCount"]);
        Assert.Equal("1", map.Metadata["TelV1MinFirstX"]);
        Assert.Equal("true", map.Metadata["TelV1GridInferred"]);
    }

    [Fact]
    public void DecodeBin_ShouldFollowParityModeBin()
    {
        Assert.Equal(0, TelV1MapReader.DecodeBin(1));        // data1 = 1<<0
        Assert.Equal(1, TelV1MapReader.DecodeBin(2));        // data1 = 1<<1
        Assert.Equal(2, TelV1MapReader.DecodeBin(4));        // data1 = 1<<2
        Assert.Equal(7, TelV1MapReader.DecodeBin(128));      // data1 = 1<<7
        Assert.Equal(9, TelV1MapReader.DecodeBin(2u << 8));  // data2 = 2 → bin 9
        Assert.Equal(18, TelV1MapReader.DecodeBin(4u << 16));// data3 = 4 → bin 18
        Assert.Equal(31, TelV1MapReader.DecodeBin(128u << 24));// data4 = 128 → bin 31
        Assert.Equal(0, TelV1MapReader.DecodeBin(0xFFFFFFFF));// 无 2 的幂 → 0（同参考实现）
    }

    [Fact]
    public void EncodeBinData_ShouldGenerateOneShiftBin()
    {
        Assert.Equal(1u, TelV1MapReader.EncodeBinData(0));
        Assert.Equal(2u, TelV1MapReader.EncodeBinData(1));
        Assert.Equal(4u, TelV1MapReader.EncodeBinData(2));
        Assert.Equal(0x80000000u, TelV1MapReader.EncodeBinData(31));
        Assert.Equal(0u, TelV1MapReader.EncodeBinData(32));
        Assert.Equal(0u, TelV1MapReader.EncodeBinData(-1));
    }

    [Fact]
    public void Read_WithCustomBinMapping_ShouldReclassify()
    {
        var map = new TelV1MapReader(passBin: 2, failBin: 1).Read(WriteSample());

        Assert.Equal(9, map.GoodDies.Count());
        Assert.Equal(87, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
    }

    // ---------- 异常与告警 ----------

    [Fact]
    public void Parse_WithEmptyData_ShouldThrow()
    {
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void Parse_WithZeroRowCount_ShouldThrow()
    {
        var bytes = new byte[8];
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithTruncatedRowHeader_ShouldThrow()
    {
        var bytes = TelV1TestSupport.Sample()[..5]; // 2 头 + 3 字节（不足 6 字节行头）
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_WithTruncatedDieRecord_ShouldThrow()
    {
        var bytes = TelV1TestSupport.Minimal(1, (1, 0), (1, 0));
        var truncated = bytes[..^2];
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(truncated));
    }

    [Fact]
    public void Parse_WithZeroDieCountEveryRow_ShouldThrow()
    {
        var empty = new List<byte>();
        TelV1TestSupport.AppendU16Le(empty, 1);
        TelV1TestSupport.AppendU32Le(empty, 1);
        TelV1TestSupport.AppendU16Le(empty, 0);
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(empty.ToArray()));
    }

    [Fact]
    public void Parse_WithTrailingBytes_ShouldAddIssue()
    {
        var bytes = TelV1TestSupport.Minimal(1, (1, 0)).Concat(new byte[] { 0xAA, 0xBB }).ToArray();
        var map = new TelV1MapReader().Parse(bytes);

        Assert.Contains(map.Issues, i => i.Code == "TELV1_TRAILING_BYTES");
    }

    [Fact]
    public void Parse_WithNonPowerOfTwoParity_ShouldAddIssueAndBinZero()
    {
        var bytes = TelV1TestSupport.Minimal(1, (1, 0));
        TelV1TestSupport.WriteRawU32Le(bytes, TelV1MapReader.HeaderSize + TelV1MapReader.RowHeaderSize, 3);

        var map = new TelV1MapReader().Parse(bytes);

        Assert.Equal("0", map.GetDie(0, 0)?.BinCode);
        Assert.Contains(map.Issues, i => i.Code == "TELV1_UNKNOWN_PARITY");
    }

    [Fact]
    public void Parse_WithUnknownBin_ShouldAddIssue()
    {
        var map = new TelV1MapReader().Parse(TelV1TestSupport.Minimal(1, (3, 0)));

        Assert.Equal("3", map.GetDie(0, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(0, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "TELV1_UNKNOWN_BIN");
    }

    [Fact]
    public void Parse_WithForbiddenDieData_ShouldAddIssueAndKeepAttribute()
    {
        var map = new TelV1MapReader().Parse(TelV1TestSupport.Minimal(1, (1, 209)));

        Assert.Contains(map.Issues, i => i.Code == "TELV1_FORBIDDEN_DIE");
        Assert.True(map.TryGetDieAttributes(0, 0, out var values));
        Assert.Equal("209", values![1]);
    }

    [Fact]
    public void Parse_WithFlagClassMismatch_ShouldAddIssue()
    {
        var map = new TelV1MapReader().Parse(TelV1TestSupport.Minimal(1, (1, 1)));

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "TELV1_FLAG_CLASS_MISMATCH");
    }

    [Fact]
    public void Parse_WithStartColumnBeyondGrid_ShouldThrow()
    {
        // 单行 3 颗 die、起始列 65534 → 结束列 65536 越界。
        var bytes = TelV1TestSupport.Minimal(65534, (1, 0), (1, 0), (1, 0));
        Assert.Throws<TelV1ParseException>(() => new TelV1MapReader().Parse(bytes));
    }

    [Fact]
    public void Parse_Read_ShouldThrowFileNotFound()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new TelV1MapReader().Read(Path.Combine(_dir, "missing.rmp")));
    }
}
