using System.Globalization;
using System.Text;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using WaferMap.Models;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// Wafer Information TXT 图谱读取器（WafInfoTxtReader）的单元测试。
///
/// 覆盖：格式识别、题头元数据、空位边框剥离与尺寸校验、计数对账推断
/// Bin 类别（Pass/Fail/Unknown）、'.' 空位 → Null、
/// 以及边界（缺键、行列不符、Bin 计数对不上、计数多义、空文件）。
/// </summary>
public sealed class WafInfoTxtReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-WafInfoTxt-" + Guid.NewGuid().ToString("N"));

    public WafInfoTxtReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteFile(string name, string content, Encoding? encoding = null)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// 与真实文件同构的最小样本：题头 + BinN 计数 + 带空位边框的网格。
    /// 内圈 3 行 × 5 列：'1' ×8、'2' ×4、'.' ×3，外围整环空位（5 行 × 7 列）。
    /// 计数对账：Bin1(8) == PASS DIE → Pass；Bin2(4) == FAIL DIE → Fail。
    /// </summary>
    private static string Sample(bool withBorder = true)
    {
        var grid = withBorder
            ? new[]
            {
                ".......",
                ".11111.",
                ".1..21.",
                ".12.22.",
                ".......",
            }
            : new[]
            {
                "11111",
                "1..21",
                "12.22",
            };

        return string.Join("\r",
            "============ Wafer Information() ===========",
            "DEVICE:PRRBD000011DHCFEAEBSB2",
            "LOT NO:P5120064",
            "WAFER NO:P5120064-15",
            "Flat Dir:Bottom",
            "ROWCT:3",
            "COLCT:5",
            "Step pitch X:",
            "Step pitch Y:",
            "ARRAY X:",
            "ARRAY Y:",
            "XDIES:695",
            "YDIES:1880",
            "GDPW:12",
            "PASS DIE:8",
            "FAIL DIE:4",
            "YIELD:66.67 %",
            "Wafer Size:6",
            "Bin1:8",
            "Bin2:4",
            "",
            "",
            string.Join("\r", grid));
    }

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_ShouldRecognizeWafInfoTxt_AndWinOverDgTxtFallback()
    {
        var path = WriteFile("sample.txt", Sample());
        var detector = WaferMapFormatDetector.CreateDefault();
        var (reader, score) = detector.DetectWithScore(
            new FormatProbe(".txt", Encoding.UTF8.GetBytes(Sample())));

        Assert.IsType<WafInfoTxtReader>(reader);
        Assert.True(score >= 0.9, $"Wafer Information 识别置信度应 ≥ 0.9，实际 {score:F2}");
    }

    [Fact]
    public void Detect_ShouldRejectFileWithoutMarkerOrKeys()
    {
        var probe = new FormatProbe(".txt", "some random text without features"u8.ToArray());
        Assert.Throws<UnsupportedWaferMapFormatException>(
            () => WaferMapFormatDetector.CreateDefault().Detect(in probe));
    }

    // ---------- 正常解析 ----------

    [Fact]
    public void Read_ShouldParseHeaderMetadataGridAndCounts()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("sample.txt", Sample()));

        Assert.Equal(WaferMapFormat.WafInfoTxt, map.Format);
        Assert.Equal("PRRBD000011DHCFEAEBSB2", map.DeviceId);
        Assert.Equal("P5120064", map.LotId);
        Assert.Equal("P5120064-15", map.SubstrateId);
        Assert.Equal(3, map.Layout.Rows);
        Assert.Equal(5, map.Layout.Columns);
        Assert.Equal(695, map.DieSizeX);
        Assert.Equal(1880, map.DieSizeY);
        Assert.Equal(695, map.Layout.StepSizeX);
        Assert.Equal(1880, map.Layout.StepSizeY);
        Assert.Equal(OriginLocation.UpperLeft, map.Layout.OriginLocation);
        Assert.Equal("6", map.Metadata["Wafer Size"]);
    }

    [Fact]
    public void Read_ShouldTrimNullBorder_AndWarn()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("sample.txt", Sample()));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.BorderTrimmed && i.IsWarning);
        // 剥边后内圈 3×5：Pass 8、Fail 4、内部空位 3。
        Assert.Equal(8, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Pass));
        Assert.Equal(4, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(3, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Null));
    }

    [Fact]
    public void Read_ShouldInferBinClassesByCountMatching()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("sample.txt", Sample()));

        Assert.Equal(NeutralBinClass.Pass, map.BinDefinitions["1"].Class);
        Assert.Equal(NeutralBinClass.Fail, map.BinDefinitions["2"].Class);
        // 网格任意一颗 bin1 die 都是 Pass，bin2 都是 Fail。
        Assert.All(
            map.Dies.Values.Where(d => d.BinCode == "1"),
            d => Assert.Equal(NeutralBinClass.Pass, d.Class));
        Assert.All(
            map.Dies.Values.Where(d => d.BinCode == "2"),
            d => Assert.Equal(NeutralBinClass.Fail, d.Class));
    }

    [Fact]
    public void Read_WithoutBorder_ShouldParseDirectly_WithoutBorderIssue()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("plain.txt", Sample(withBorder: false)));

        Assert.Equal(3, map.Layout.Rows);
        Assert.Equal(5, map.Layout.Columns);
        Assert.DoesNotContain(map.Issues,
            i => i.Code == WafInfoTxtReader.IssueCodes.BorderTrimmed);
        Assert.Equal(8, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Pass));
    }

    // ---------- 校验与异常 ----------

    [Fact]
    public void Read_MissingRowColKeys_ShouldReportMissingKey()
    {
        var content = Sample().Replace("ROWCT:3\r", string.Empty, StringComparison.Ordinal)
            .Replace("COLCT:5\r", string.Empty, StringComparison.Ordinal);
        var map = new WafInfoTxtReader().Read(WriteFile("nokeys.txt", content));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.MissingKey);
        // 缺声明键属可恢复告警：按实际网格继续解析，不中断导入。
        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.MissingKey && i.IsWarning);
    }

    [Fact]
    public void Read_DimensionMismatch_ShouldReportError_AndKeepActualGrid()
    {
        var content = Sample().Replace("ROWCT:3", "ROWCT:9", StringComparison.Ordinal);
        var map = new WafInfoTxtReader().Read(WriteFile("baddim.txt", content));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.DimMismatch && !i.IsWarning);
        Assert.Equal(3, map.Layout.Rows);
    }

    [Fact]
    public void Read_BinCountMismatch_ShouldReportWarning()
    {
        var content = Sample().Replace("Bin1:8", "Bin1:99", StringComparison.Ordinal);
        var map = new WafInfoTxtReader().Read(WriteFile("badcount.txt", content));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.BinCountMismatch);
        // Bin1 声明 99 对不上 PASS DIE 8 → 无法判 Pass，全部 Unknown。
        Assert.Equal(NeutralBinClass.Unknown, map.BinDefinitions["1"].Class);
    }

    [Fact]
    public void Read_AmbiguousCounts_ShouldKeepAllBinsUnknown_AndWarn()
    {
        var content = Sample()
            .Replace("PASS DIE:8", "PASS DIE:4", StringComparison.Ordinal)
            .Replace("FAIL DIE:4", "FAIL DIE:4", StringComparison.Ordinal);
        var map = new WafInfoTxtReader().Read(WriteFile("ambiguous.txt", content));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.BinClassAmbiguous);
        Assert.Equal(NeutralBinClass.Unknown, map.BinDefinitions["1"].Class);
        Assert.Equal(NeutralBinClass.Unknown, map.BinDefinitions["2"].Class);
        Assert.Empty(map.GoodDies);
    }

    [Fact]
    public void Read_FileWithoutGrid_ShouldReportFatalIssue()
    {
        var content = string.Join("\r",
            "============ Wafer Information() ===========",
            "DEVICE:X",
            "LOT NO:L",
            "WAFER NO:W1",
            "ROWCT:2",
            "COLCT:2");
        var map = new WafInfoTxtReader().Read(WriteFile("nogrid.txt", content));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.NoGrid && !i.IsWarning);
        Assert.Empty(map.Dies);
    }

    [Fact]
    public void Read_MissingFile_ShouldRecordReadFail()
    {
        var map = new WafInfoTxtReader().Read(Path.Combine(_dir, "not-exist.txt"));

        Assert.Contains(map.Issues, i =>
            i.Code == WafInfoTxtReader.IssueCodes.ReadFail && !i.IsWarning);
    }

    // ---------- 真实样本回归 ----------

    /// <summary>仓库根 assets/sample-maps 下的真实产线样本。</summary>
    private static string RealSamplePath => Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "assets", "sample-maps", "P5120064-15.txt");

    [Fact]
    public void Read_RealSample_ShouldReconcileAllDeclaredCounts()
    {
        if (!File.Exists(RealSamplePath))
        {
            Assert.Fail($"真实样本缺失：{RealSamplePath}");
        }

        var map = new WafInfoTxtReader().Read(RealSamplePath);

        Assert.Equal(WaferMapFormat.WafInfoTxt, map.Format);
        Assert.Equal("P5120064-15", map.SubstrateId);
        Assert.Equal("P5120064", map.LotId);
        Assert.Equal("PRRBD000011DHCFEAEBSB2", map.DeviceId);
        Assert.Equal(73, map.Layout.Rows);
        Assert.Equal(207, map.Layout.Columns);
        Assert.Equal(9758, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Pass));
        Assert.Equal(1166, map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Equal(9758, map.GoodDies.Count());
        Assert.Equal(NeutralBinClass.Pass, map.BinDefinitions["1"].Class);
        Assert.Equal(NeutralBinClass.Fail, map.BinDefinitions["2"].Class);

        var yield = map.GoodDies.Count() * 100.0
            / map.Dies.Values.Count(d => d.Class is NeutralBinClass.Pass or NeutralBinClass.Fail);
        Assert.Equal(89.33, yield, 2);
    }

    [Fact]
    public void Detector_OnRealSample_ShouldPickWafInfoTxtReader()
    {
        if (!File.Exists(RealSamplePath))
        {
            Assert.Fail($"真实样本缺失：{RealSamplePath}");
        }

        var reader = WaferMapFormatDetector.CreateDefault().Detect(RealSamplePath);
        Assert.IsType<WafInfoTxtReader>(reader);
    }
}
