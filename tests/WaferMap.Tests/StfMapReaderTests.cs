using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using WaferMap.Stf;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// STDF V4 读取器测试：格式识别、样本同构文件的字段映射（FAR/MIR/WIR/PIR/PRR）、
/// 双布局判读、两种坐标约定、非致命告警，以及结构性错误。
/// </summary>
public sealed class StfMapReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-StfReader-" + Guid.NewGuid().ToString("N"));

    public StfMapReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteSample(byte[]? bytes = null, string name = "sample.stdf")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes ?? StfTestSupport.Sample());
        return path;
    }

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_ShouldRecognizeStf_ByFarMirPrr()
    {
        var bytes = StfTestSupport.Sample();
        var probe = new FormatProbe(".stdf", bytes.AsMemory(0, Math.Min(2048, bytes.Length)));

        var (reader, score) = WaferMapFormatDetector.CreateDefault().DetectWithScore(probe);

        Assert.IsType<StfMapReader>(reader);
        Assert.True(score >= 0.95, $"STDF 置信度应 ≥ 0.95，实际 {score:F2}");
    }

    [Fact]
    public void Detect_ShouldRejectMissingFar()
    {
        var probe = new FormatProbe(".stdf", new byte[] { 0x10, 0x00, 0x05, 0x0A, 0x01, 0x01 });
        Assert.Equal(0, new StfMapReader().DetectConfidence(probe));
    }

    [Fact]
    public void Import_WithNonStfText_ShouldThrowUnsupported()
    {
        var path = Path.Combine(_dir, "plain.stdf");
        File.WriteAllText(path, "this is not a test data file");

        Assert.Throws<UnsupportedWaferMapFormatException>(() => new WaferMapImporter().Import(path));
    }

    // ---------- 正常解析：字段映射 ----------

    [Fact]
    public void Read_SampleLayout_ShouldParse96DiesWithMappedGrid()
    {
        var map = new StfMapReader().Read(WriteSample());

        Assert.Equal(WaferMapFormat.Stf, map.Format);
        Assert.Equal(12, map.Layout.Columns);
        Assert.Equal(10, map.Layout.Rows);
        Assert.Equal(96, map.Dies.Count);

        // X_COORD = 行、Y_COORD = 列，两者均 1 基 → 中性模型 0 基。
        // 样本第 1 行从第 4 列开始，连续 6 颗良品。
        Assert.Null(map.GetDie(0, 0));
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal("1", map.GetDie(3, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(8, 0)?.Class);

        // 第 2 行第 5 列（1 基）为缺陷：PART_FLG bit3 → Fail，HARD_BIN=2。
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
        Assert.Equal("2", map.GetDie(4, 1)?.BinCode);

        Assert.Equal(87, map.GoodDies.Count());
        Assert.Equal(9, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(2, map.BinDefinitions.Count);
    }

    [Fact]
    public void Read_ShouldMapMirWirFarMetadata()
    {
        var map = new StfMapReader().Read(WriteSample());

        // 既有 STDF 入口不读 MIR；本读取器把 LOT_ID / PART_TYPE / WAFER_ID 提升到中性模型。
        Assert.Equal("LOT-STDF-0001", map.LotId);
        Assert.Equal("DEMO-STDF-01", map.DeviceId);
        Assert.Equal("WAFER-STDF-01", map.SubstrateId);

        Assert.Equal("4", map.Metadata["FarVersion"]);
        Assert.Equal("2", map.Metadata["FarMff"]);
        Assert.Equal("AOI-NODE", map.Metadata["Mir.JobId"]);
        Assert.Equal("96", map.Metadata["PrrCount"]);
        Assert.Equal("Legacy", map.Metadata["PrrLayout"]);
    }

    [Fact]
    public void Read_WithColumnFirstConvention_ShouldTransposeGrid()
    {
        var map = new StfMapReader(StfCoordinateConvention.ColumnFirst).Read(WriteSample());

        Assert.Equal(10, map.Layout.Columns);
        Assert.Equal(12, map.Layout.Rows);
        Assert.Equal(96, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 3)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 4)?.Class);
    }

    [Fact]
    public void Read_StandardV4PrrLayout_ShouldAlsoParse()
    {
        var bytes = StfTestSupport.MinimalWithPrr(
            StfTestSupport.StandardPrr(1, 1, 3, fail: true),
            StfTestSupport.StandardPrr(2, 2, 1, fail: false));

        var map = new StfMapReader().Parse(bytes);

        Assert.Equal(2, map.Dies.Count);
        Assert.Equal("StandardV4", map.Metadata["PrrLayout"]);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(0, 0)?.Class);
        Assert.Equal("3", map.GetDie(0, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(1, 1)?.Class);
    }

    // ---------- 告警与边界 ----------

    [Fact]
    public void Read_ShouldStatePitchOriginAndEmptyDieLimitations()
    {
        var map = new StfMapReader().Read(WriteSample());

        Assert.Contains(map.Issues, i => i.Code == "STDF_NO_PITCH");
        Assert.Contains(map.Issues, i => i.Code == "STDF_ORIGIN_ASSUMED");
        Assert.Contains(map.Issues, i => i.Code == "STDF_NO_EMPTY_DIES");
        Assert.Equal(0, map.Layout.StepSizeX);
        Assert.Equal(0, map.Layout.StepSizeY);
    }

    [Fact]
    public void Read_UnknownHardBin_ShouldStayUnknownAndWarn()
    {
        var map = new StfMapReader().Parse(
            StfTestSupport.MinimalWithPrr(StfTestSupport.LegacyPrr(1, 1, 7, fail: false)));

        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(0, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "STDF_UNKNOWN_HARD_BIN" && i.Message.Contains("7"));
    }

    [Fact]
    public void Read_CustomPassBins_ShouldPromoteHardBinToPass()
    {
        var map = new StfMapReader(passBins: [7]).Parse(
            StfTestSupport.MinimalWithPrr(StfTestSupport.LegacyPrr(1, 1, 7, fail: false)));

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.DoesNotContain(map.Issues, i => i.Code == "STDF_UNKNOWN_HARD_BIN");
    }

    [Fact]
    public void Read_DuplicateCoordinates_ShouldKeepFirstAndWarn()
    {
        var map = new StfMapReader().Parse(StfTestSupport.MinimalWithPrr(
            StfTestSupport.LegacyPrr(1, 1, 1, fail: false),
            StfTestSupport.LegacyPrr(1, 1, 2, fail: true)));

        Assert.Single(map.Dies);
        Assert.Equal("1", map.GetDie(0, 0)?.BinCode);
        Assert.Contains(map.Issues, i => i.Code == "STDF_DUPLICATE_COORD");
    }

    [Fact]
    public void Read_TruncatedFile_ShouldKeepParsedDiesAndWarn()
    {
        var bytes = StfTestSupport.Sample();
        var truncated = bytes[..^12]; // 切断最后一条 PRR 与 MRR

        var map = new StfMapReader().Parse(truncated);

        Assert.True(map.Dies.Count is > 0 and < 96);
        Assert.Contains(map.Issues, i => i.Code == "STDF_TRUNCATED");
    }

    [Fact]
    public void Read_MalformedFar_ShouldThrowWithClearMessage()
    {
        var ex = Assert.Throws<StfParseException>(() =>
            new StfMapReader().Parse(new byte[] { 0x02, 0x00, 0x01, 0x0A, 0x00, 0x04 }));

        Assert.Contains("FAR", ex.Message);
    }

    [Fact]
    public void Read_NoPrr_ShouldReportNonFatalIssue()
    {
        var bytes = StfTestSupport.Sample();
        // 只保留 FAR + MIR + WIR + PIR，构造没有 PRR 的测试流。
        var cut = 0;
        var prrOffset = -1;
        while (cut + 4 <= bytes.Length)
        {
            var len = bytes[cut] | (bytes[cut + 1] << 8);
            if (bytes[cut + 2] == 5 && bytes[cut + 3] == 20) { prrOffset = cut; break; }
            cut += 4 + len;
        }
        Assert.True(prrOffset > 0);

        var map = new StfMapReader().Parse(bytes.AsMemory(0, prrOffset));

        Assert.Empty(map.Dies);
        Assert.Contains(map.Issues, i => i.Code == "STDF_NO_PRR" && !i.IsWarning);
    }
}
