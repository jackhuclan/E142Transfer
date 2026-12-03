using System.Text;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// 湖北三安 CSV 图谱读取器（SanAnCsvReader）的单元测试。
///
/// 覆盖：正常解析（节点/属性/坐标平移/元数据/bin 定义）、表头映射别名、
/// 分隔符与编码兼容、量测列开关、bin 类别注入，
/// 以及异常场景（缺列、无表头、坏坐标、重复 TEST/坐标、空数据），
/// 并回归验证自动识别不会被 XyBinCsvReader 误抢。
/// </summary>
public sealed class SanAnCsvReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-SanAnCsv-" + Guid.NewGuid().ToString("N"));

    public SanAnCsvReaderTests() => Directory.CreateDirectory(_dir);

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

    /// <summary>与真实样本同构的最小三安 CSV：2 组 A/B/C 量测列、负坐标、两个 bin。</summary>
    private const string SampleCsv = """
        FileID,
        TestTime,2026-11-24 20:40,
        FileName,26A09C401-07,
        DeviceNumber,DEV-01,
        TransferTime,2026-11-25 15:53,

        TEST,BIN,BIN CODE,A,B,C,A,B,C,PosX,PosY,POLAR
        1,202,,0,0,0,1,1,1,-211,274,6
        2,32,,0,0,0,2,2,2,-211,273,5
        3,202,,0,0,0,3,3,3,-210,274,4
        4,32,,0,0,0,4,4,4,-210,273,3
        """;

    // ---------- 正常场景 ----------

    [Fact]
    public void Detect_ShouldRecognizeHeader_AndBeatXyBinReader()
    {
        var path = WriteFile("sample.csv", SampleCsv);

        var detector = WaferMapFormatDetector.CreateDefault();
        var (reader, score) = detector.DetectWithScore(detector.DetectFileProbe(path));

        Assert.IsType<SanAnCsvReader>(reader);
        Assert.True(score >= 0.97, $"置信度应 ≥0.97，实际 {score:F2}");
    }

    [Fact]
    public void Read_ShouldParseNodesAttributesAndMetadata()
    {
        var path = WriteFile("sample.csv", SampleCsv);
        var map = new SanAnCsvReader().Read(path);

        // 节点：4 个 die，负坐标平移到 0 基准（min=(-211,273)）
        Assert.Equal(4, map.Dies.Count);
        Assert.NotNull(map.GetDie(0, 0)); // (-210,273) → (1,0)
        Assert.NotNull(map.GetDie(0, 1)); // (-211,274) → (0,1)
        Assert.Equal("202", map.GetDie(0, 1)!.Value.BinCode);

        // 属性：TEST / BIN CODE / A1..C2 / POLAR 共 8 列
        Assert.Equal(["TEST", "BIN CODE", "A1", "B1", "C1", "A2", "B2", "C2", "POLAR"],
            map.DieAttributeColumns);
        Assert.True(map.TryGetDieAttributes(0, 1, out var attrs));
        Assert.Equal(["1", "", "0", "0", "0", "1", "1", "1", "6"], attrs);

        // 元数据区
        Assert.Equal("2026-11-24 20:40", map.Metadata["TestTime"]);
        Assert.Equal("26A09C401-07", map.SubstrateId);
        Assert.Equal("DEV-01", map.DeviceId);

        // 网格与 bin 定义
        Assert.Equal(2, map.Layout!.Columns);
        Assert.Equal(2, map.Layout.Rows);
        Assert.Equal(2, map.BinDefinitions.Count);
        Assert.Contains("202", map.BinDefinitions);
        Assert.Contains("32", map.BinDefinitions);

        // 约定告警：无边数据、无 bin 类别声明、负坐标平移
        Assert.Contains(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.NoEdges);
        Assert.Contains(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.NoBinClass);
        Assert.Contains(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.CoordShift);
    }

    [Fact]
    public void Read_EmptyBin_ShouldBecomeNullDie()
    {
        var path = WriteFile("nullbin.csv", """
            TEST,BIN,BIN CODE,PosX,PosY,POLAR
            1,,,-1,0,2
            2,39,,0,0,2
            """);
        var map = new SanAnCsvReader().Read(path);

        Assert.Equal(NeutralBinClass.Null, map.GetDie(0, 0)!.Value.Class);
        Assert.Equal(string.Empty, map.GetDie(0, 0)!.Value.BinCode);
        Assert.False(map.GetDie(0, 0)!.Value.IsDie);
        Assert.Single(map.BinDefinitions); // 空 bin 不进定义表
    }

    [Fact]
    public void Read_HeaderAliasXY_ShouldMapToPosXPosY()
    {
        var path = WriteFile("alias.csv", """
            TEST,BIN,X,Y,POLAR
            1,202,-1,0,6
            2,32,0,0,5
            """);
        var map = new SanAnCsvReader().Read(path);

        Assert.Equal(2, map.Dies.Count);
        Assert.NotNull(map.GetDie(0, 0));
        Assert.NotNull(map.GetDie(1, 0));
    }

    [Fact]
    public void Read_SemicolonAndTabDelimited_ShouldParse()
    {
        var semicolon = WriteFile("semi.csv", """
            TEST;BIN;BIN CODE;PosX;PosY;POLAR
            1;202;;-1;0;6
            2;32;;0;0;5
            """);
        var map = new SanAnCsvReader().Read(semicolon);
        Assert.Equal(2, map.Dies.Count);
        Assert.Equal("202", map.GetDie(0, 0)!.Value.BinCode); // (-1,0) 平移后为 (0,0)

        var tab = WriteFile("tab.csv", "TEST\tBIN\tPosX\tPosY\tPOLAR\n1\t202\t-1\t0\t6\n");
        var map2 = new SanAnCsvReader().Read(tab);
        Assert.Single(map2.Dies);
    }

    [Fact]
    public void Read_Utf8BomAndTxtExtension_ShouldParse()
    {
        var path = WriteFile("bom.txt", "\uFEFF" + SampleCsv, new UTF8Encoding(false));
        var map = new SanAnCsvReader().Read(path);
        Assert.Equal(4, map.Dies.Count);
    }

    [Fact]
    public void Read_WithoutMeasurements_ShouldKeepCoreAttributesOnly()
    {
        var path = WriteFile("sample.csv", SampleCsv);
        var map = new SanAnCsvReader(captureMeasurements: false).Read(path);

        Assert.Equal(["TEST", "BIN CODE", "POLAR"], map.DieAttributeColumns);
        Assert.True(map.TryGetDieAttributes(0, 1, out var attrs));
        Assert.Equal(["1", "", "6"], attrs);
        Assert.Equal(4, map.Dies.Count); // die 解析不受开关影响
    }

    [Fact]
    public void Read_WithBinClassMap_ShouldClassifyAndSuppressWarning()
    {
        var path = WriteFile("sample.csv", SampleCsv);
        var map = new SanAnCsvReader(binClassMap: new Dictionary<string, NeutralBinClass>
        {
            ["202"] = NeutralBinClass.Pass,
            ["32"] = NeutralBinClass.Fail,
        }).Read(path);

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 1)!.Value.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(0, 0)!.Value.Class);
        Assert.Equal(2, map.GoodDies.Count());
        Assert.DoesNotContain(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.NoBinClass);
    }

    // ---------- 异常场景 ----------

    [Fact]
    public void Read_MissingRequiredColumn_ShouldReportError()
    {
        var path = WriteFile("nocol.csv", """
            TEST,BIN,BIN CODE,POLAR
            1,202,,6
            """);
        var map = new SanAnCsvReader().Read(path);

        var issue = Assert.Single(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.MissingColumn);
        Assert.False(issue.IsWarning);
        Assert.Contains("PosX", issue.Message);
        Assert.Contains("PosY", issue.Message);
        Assert.Empty(map.Dies);
    }

    [Fact]
    public void Read_NoHeader_ShouldReportError()
    {
        var path = WriteFile("noheader.csv", "FileID,\nTestTime,x\n");
        var map = new SanAnCsvReader().Read(path);

        Assert.Contains(map.Issues, i =>
            i.Code == SanAnCsvReader.IssueCodes.NoHeader && !i.IsWarning);
        Assert.Empty(map.Dies);
    }

    [Fact]
    public void Read_BadCoordinateRows_ShouldWarnAndSkip()
    {
        var path = WriteFile("badcoord.csv", """
            TEST,BIN,PosX,PosY,POLAR
            1,202,abc,0,6
            2,32,-1,,5
            3,39,-1,0,4
            """);
        var map = new SanAnCsvReader().Read(path);

        Assert.Equal(2, map.Issues.Count(i => i.Code == SanAnCsvReader.IssueCodes.BadCoord));
        Assert.Equal(1, map.Dies.Count); // 仅第 3 行有效
        Assert.Equal("39", map.GetDie(0, 0)!.Value.BinCode);
    }

    [Fact]
    public void Read_DuplicateTestNumber_ShouldWarn()
    {
        var path = WriteFile("duptest.csv", """
            TEST,BIN,PosX,PosY,POLAR
            1,202,-1,0,6
            1,32,0,0,5
            """);
        var map = new SanAnCsvReader().Read(path);

        var issue = Assert.Single(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.DuplicateTest);
        Assert.Contains("TEST", issue.Message);
        Assert.Equal(2, map.Dies.Count); // 节点本身仍保留
    }

    [Fact]
    public void Read_DuplicatePosition_ShouldWarnAndLastWins()
    {
        var path = WriteFile("duppos.csv", """
            TEST,BIN,PosX,PosY,POLAR
            1,202,-1,0,6
            2,32,-1,0,5
            """);
        var map = new SanAnCsvReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.DuplicatePos);
        Assert.Equal(1, map.Dies.Count);
        Assert.Equal("32", map.GetDie(0, 0)!.Value.BinCode); // 后行覆盖前行
    }

    [Fact]
    public void Read_HeaderOnly_ShouldReportEmptyError()
    {
        var path = WriteFile("empty.csv", "TEST,BIN,PosX,PosY,POLAR\n");
        var map = new SanAnCsvReader().Read(path);

        Assert.Contains(map.Issues, i =>
            i.Code == SanAnCsvReader.IssueCodes.Empty && !i.IsWarning);
        Assert.Empty(map.Dies);
    }

    [Fact]
    public void Read_TruncatedRows_ShouldWarnAndSkip()
    {
        var path = WriteFile("trunc.csv", """
            TEST,BIN,PosX,PosY,POLAR
            1,202,-1
            2,32,-1,0,5
            """);
        var map = new SanAnCsvReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == SanAnCsvReader.IssueCodes.RowTruncated);
        Assert.Equal(1, map.Dies.Count);
    }
}

/// <summary>DetectWithScore 需要内存 probe：给 FormatDetector 补一个文件头读取辅助。</summary>
internal static class SanAnTestProbeExtensions
{
    public static FormatProbe DetectFileProbe(this WaferMapFormatDetector detector, string path)
    {
        var head = new byte[WaferMapFormatDetector.ProbeSize];
        int read;
        using (var fs = File.OpenRead(path))
            read = fs.Read(head, 0, head.Length);
        return new FormatProbe(Path.GetExtension(path), head.AsMemory(0, read));
    }
}
