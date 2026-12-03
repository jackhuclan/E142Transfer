using System.Text;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// Wm2MapReader 对逆向生成图谱变体（TTTXT / TXTMax / TXTPro）的单元测试。
///
/// 覆盖：无 [BinList] 段的 NNN= 网格、带 [BinList] 的 NNN&gt; 网格、冒号声明
/// （Total Pass/Total Fail/Yield）、尾部 Bin-N-M:count 汇总、die 节点与 bin 类别
/// 提取、格式识别、以及格式校验/错误/边界情况。
/// </summary>
public sealed class Wm2TextVariantReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-Wm2Variants-" + Guid.NewGuid().ToString("N"));

    public Wm2TextVariantReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    /// <summary>TTTXT 变体：无 [BinList] 段标题、NNN= 网格、冒号声明、尾部 Bin 汇总。</summary>
    private const string TttxtSample = """
        [FileInfo]
        Name=CA26BB
        Machine=BumpBonder
        Model=SBB-5200
        DataClass=wm2
        DataForm=TEXT
        DataVer=1.0
        Memo=
        Creator=Administrator
        LastEditor=Administrator
        [Process]
        ProcessName=Bump Bond
        MachineName=306312
        MachineSerialNo=306312
        FinalDieX=21
        FinalDieY=20
        [Condition]
        DeviceName=
        ColumnCount=6
        RowCount=3
        OrientationFlat=180
        PositionDieX=21
        PositionDieY=20
        NonDieMark=.
        CategoryCount=2
        Category1Name=Cat1
        Category1Mark=A
        Category1Count=4
        Category2Name=Cat2
        Category2Mark=C
        Category2Count=7
        Total Pass:4
        Total Fail:7
        Yield:36.4
        000=----+-----
        001=..AAAA
        002=.CCCCC
        003=..CC..
        Bin-0-0:4
        Bin-12-C:7
        Bin-76-.:7
        """;

    /// <summary>TXTMax / TXTPro 变体：有 [BinList] 段标题、NNN&gt; 网格。</summary>
    private const string TxtMaxSample = """
        [FileInfo]
        Name=CA26BB
        Machine=BumpBonder
        Model=SBB-5200
        DataClass=wm2
        DataForm=TEXT
        DataVer=1.0

        [Process]
        ProcessName=Bump Bond
        MachineName=306312

        [Condition]
        DeviceName=
        ColumnCount=6
        RowCount=3
        OrientationFlat=180
        NonDieMark=.
        CategoryCount=2
        Category1Name=Cat1
        Category1Mark=A
        Category1Count=4
        Category2Name=Cat2
        Category2Mark=C
        Category2Count=7

        [BinList]
        000>----+-----
        001>..AAAA
        002>.CCCCC
        003>..CC..
        """;

    // ---------- 格式识别 ----------

    [Fact]
    public void Detect_TttxtVariant_ShouldRecognizeAsWm2_NotDgTxt()
    {
        var probe = new FormatProbe(".txt", Encoding.UTF8.GetBytes(TttxtSample));
        var detector = WaferMapFormatDetector.CreateDefault();
        var (reader, score) = detector.DetectWithScore(probe);

        Assert.IsType<Wm2MapReader>(reader);
        Assert.True(score >= 0.9, $"TTTXT 变体识别置信度应 ≥ 0.9，实际 {score:F2}");
    }

    [Fact]
    public void Detect_TxtMaxVariant_ShouldRecognizeAsWm2()
    {
        var probe = new FormatProbe(".txt", Encoding.UTF8.GetBytes(TxtMaxSample));
        var detector = WaferMapFormatDetector.CreateDefault();
        var (reader, score) = detector.DetectWithScore(probe);

        Assert.IsType<Wm2MapReader>(reader);
        Assert.True(score >= 0.9, $"TXTMax 变体识别置信度应 ≥ 0.9，实际 {score:F2}");
    }

    [Fact]
    public void Detect_NonWm2Text_ShouldReturnZeroConfidence()
    {
        var reader = new Wm2MapReader();
        var probe = new FormatProbe(".txt", Encoding.UTF8.GetBytes("just some random text\n001|1 2 3\n"));
        Assert.Equal(0, reader.DetectConfidence(in probe));
    }

    // ---------- TTTXT 变体解析 ----------

    [Fact]
    public void Read_TttxtVariant_ShouldExtractDiesCategoriesAndMetadata()
    {
        var path = WriteFile("tttxt.txt", TttxtSample);
        var map = new WaferMapImporter().ImportMap(path);

        Assert.Equal(WaferMapFormat.Wm2, map.Format);
        Assert.Equal(3, map.Layout.Rows);
        Assert.Equal(6, map.Layout.Columns);
        Assert.Equal(18, map.Dies.Count);

        // die 节点：A/C 为已声明类别，'.' 为空位。
        Assert.Equal("A", map.GetDie(2, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Marked, map.GetDie(2, 0)?.Class);
        Assert.Equal("C", map.GetDie(1, 1)?.BinCode);
        Assert.Equal(NeutralBinClass.Null, map.GetDie(0, 0)?.Class);
        Assert.Equal(string.Empty, map.GetDie(0, 0)?.BinCode);

        // 类别表按 Category1..N 顺序原样保留。
        Assert.Equal(2, map.BinCategories.Count);
        Assert.Equal(new NeutralBinCategory(1, "Cat1", "A"), map.BinCategories[0]);
        Assert.Equal(new NeutralBinCategory(2, "Cat2", "C"), map.BinCategories[1]);
        Assert.Equal("Cat1", map.BinDefinitions["A"].Description);

        // 冒号声明进入 Metadata。
        Assert.Equal("4", map.Metadata["Condition.Total Pass"]);
        Assert.Equal("7", map.Metadata["Condition.Total Fail"]);
        Assert.Equal("36.4", map.Metadata["Condition.Yield"]);

        // 尾部 Bin-N-M:count 汇总进入 Metadata（含 '-' 作为标记的边界）。
        Assert.Equal("4", map.Metadata["BinSummary.0-0"]);
        Assert.Equal("7", map.Metadata["BinSummary.12-C"]);
        Assert.Equal("7", map.Metadata["BinSummary.76-."]);

        // 列标尺原样保留。
        Assert.Equal("----+-----", map.Metadata["BinList.000"]);

        // 无 [BinList] 段标题 → 提示性 Issue（非错误）。
        var noBinList = map.Issues.SingleOrDefault(i => i.Code == Wm2MapReader.IssueCodes.NoBinList);
        Assert.NotNull(noBinList);
        Assert.False(noBinList.IsWarning);

        // 声明计数与网格一致，不应有计数不符告警。
        Assert.DoesNotContain(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.CategoryCountMismatch);
        Assert.DoesNotContain(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.RowMismatch);
        Assert.DoesNotContain(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.ColumnMismatch);
    }

    [Fact]
    public void Read_TttxtVariant_WithCategoryClassMap_ShouldSetPassFail()
    {
        var path = WriteFile("tttxt.txt", TttxtSample);
        var classes = new Dictionary<string, NeutralBinClass>(StringComparer.Ordinal)
        {
            ["A"] = NeutralBinClass.Pass,
            ["C"] = NeutralBinClass.Fail,
        };
        var map = new Wm2MapReader(classes).Read(path);

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(2, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 1)?.Class);
        Assert.Contains(map.GoodDies, d => d.X == 2 && d.Y == 0);
    }

    // ---------- TXTMax / TXTPro 变体解析 ----------

    [Fact]
    public void Read_TxtMaxVariant_ShouldParseGtSeparatedGrid()
    {
        var path = WriteFile("txtmax.txt", TxtMaxSample);
        var map = new WaferMapImporter().ImportMap(path);

        Assert.Equal(WaferMapFormat.Wm2, map.Format);
        Assert.Equal(18, map.Dies.Count);
        Assert.Equal("----+-----", map.Metadata["BinList.000"]);
        Assert.Equal("A", map.GetDie(2, 0)?.BinCode);
        Assert.Equal("C", map.GetDie(1, 1)?.BinCode);

        // 显式 [BinList] 段不应产生"缺段"提示。
        Assert.DoesNotContain(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.NoBinList);
    }

    [Fact]
    public void Read_TxtProVariant_WithIdenticalStructure_ShouldParse()
    {
        // TXTPro 与 TXTMax 结构相同，仅文件名不同；验证同一 Reader 可复用。
        var path = WriteFile("txtpro.txt", TxtMaxSample.Replace("Name=CA26BB", "Name=CA26BB-PRO", StringComparison.Ordinal));
        var map = new Wm2MapReader().Read(path);

        Assert.Equal("CA26BB-PRO", map.Metadata["FileInfo.Name"]);
        Assert.Equal(18, map.Dies.Count);
    }

    // ---------- 校验 / 错误 / 边界情况 ----------

    [Fact]
    public void Read_EmptyFile_ShouldThrowFormatException()
    {
        var path = WriteFile("empty.txt", string.Empty);
        Assert.Throws<FormatException>(() => new Wm2MapReader().Read(path));
    }

    [Fact]
    public void Read_MissingDimensions_ShouldThrowFormatException()
    {
        const string sample = """
            [FileInfo]
            DataClass=wm2
            [Condition]
            NonDieMark=.
            [BinList]
            000=...
            001=...
            """;
        var path = WriteFile("nodims.txt", sample);
        Assert.Throws<FormatException>(() => new Wm2MapReader().Read(path));
    }

    [Fact]
    public void Read_WidthMismatchAndUnknownMark_ShouldRecordIssues()
    {
        const string sample = """
            [FileInfo]
            DataClass=wm2
            [Condition]
            ColumnCount=4
            RowCount=3
            NonDieMark=.
            CategoryCount=1
            Category1Name=Cat1
            Category1Mark=A
            Category1Count=4
            [BinList]
            000=----
            001=AABB
            002=AA
            """;
        var path = WriteFile("mismatch.txt", sample);
        var map = new Wm2MapReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.ColumnMismatch);
        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.UnknownMark);
        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.RowMismatch);
        // 第二行仅 2 字符，已写入的 die 仍保留，越界列不存在。
        Assert.Equal('A', map.GetDie(0, 1)?.BinCode[0]);
        Assert.Equal('A', map.GetDie(1, 1)?.BinCode[0]);
        Assert.Null(map.GetDie(2, 1));
    }

    [Fact]
    public void Read_DuplicateAndNonContiguousRows_ShouldRecordIssues()
    {
        const string sample = """
            [FileInfo]
            DataClass=wm2
            [Condition]
            ColumnCount=2
            RowCount=3
            NonDieMark=.
            CategoryCount=1
            Category1Name=Cat1
            Category1Mark=A
            Category1Count=5
            [BinList]
            000=--
            001=AA
            001=..
            003=AA
            """;
        var path = WriteFile("dup.txt", sample);
        var map = new Wm2MapReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.DuplicateRow);
        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.NonContiguousRow);
        // 后者覆盖前者：第 001 行成为空位。
        Assert.Equal(NeutralBinClass.Null, map.GetDie(0, 0)?.Class);
    }

    [Fact]
    public void Read_MalformedBinSummary_ShouldSkipAndWarn()
    {
        var sample = TttxtSample + "\nBin-13-D:not-a-number\nBin-garbage\n";
        var path = WriteFile("bads.txt", sample);
        var map = new Wm2MapReader().Read(path);

        var issue = map.Issues.SingleOrDefault(i => i.Code == Wm2MapReader.IssueCodes.BinSummaryMalformed);
        Assert.NotNull(issue);
        Assert.Contains("2", issue.Message);
        Assert.False(map.Metadata.ContainsKey("BinSummary.13-D"));
    }

    [Fact]
    public void Read_MultiCharNonDieMark_ShouldUseFirstCharAndWarn()
    {
        var sample = TttxtSample.Replace("NonDieMark=.", "NonDieMark=..", StringComparison.Ordinal);
        var path = WriteFile("mark.txt", sample);
        var map = new Wm2MapReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.NonDieMark);
        Assert.Equal(NeutralBinClass.Null, map.GetDie(0, 0)?.Class);
    }

    [Fact]
    public void Read_MissingCategoryMark_ShouldSkipCategoryAndWarn()
    {
        // 关键：先归一化换行再删行。源码被检出为 CRLF（Windows runner / autocrlf）时
        // raw string 字面量含 \r\n，直接按 "\n" 匹配删不掉目标行，导致断言环境相关失败。
        var sample = TttxtSample
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("Category2Mark=C\n", "", StringComparison.Ordinal);
        var path = WriteFile("cat.txt", sample);
        var map = new Wm2MapReader().Read(path);

        Assert.Contains(map.Issues, i => i.Code == Wm2MapReader.IssueCodes.CategoryIncomplete);
        Assert.Single(map.BinCategories);
    }

    [Fact]
    public void Read_NullPath_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() => new Wm2MapReader().Read(null!));
    }
}

