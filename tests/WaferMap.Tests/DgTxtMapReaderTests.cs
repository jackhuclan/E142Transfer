using System.Text;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Detection;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// 大圭 DGtxt 纯文本图谱读取器（DgTxtMapReader）的单元测试。
///
/// 覆盖：正常解析（题头/等长网格/题尾切分、行标/行尾/分隔符/多位 bin 识别）、
/// OK 码行（Good Bin 十六进制）、配方映射 → Pass/Fail、空位（空格）→ Null、
/// 未映射 bin → Unknown，以及边界（空文件、无等长网格、行宽不齐、无法识别）。
/// </summary>
public sealed class DgTxtMapReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-DgTxt-" + Guid.NewGuid().ToString("N"));

    public DgTxtMapReaderTests() => Directory.CreateDirectory(_dir);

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
    /// 与真实 DGtxt 同构的最小样本：题头（含第 7 行 Good Bin 十六进制 OK 码）+ 等长网格 + 题尾。
    /// 数据行带 "001|" 行标、单字符 bin、行尾无固定列（本样本无行尾，验证行尾识别不误切）。
    /// </summary>
    private const string SampleDgTxt = """
        DEVICE: DG-DEMO
        LOT: LOT-DG
        WAFER: W07
        ROWCT: 3
        COLCT: 5
        FLAT: DOWN
        Good Bin: 1;A
        001|1 1 1 A .
        002|1 A . A 1
        003|1 1 1 1 .
        BIN SUMMARY
        1:4
        A:3
        """;

    // ---------- 正常场景 ----------

    [Fact]
    public void Detect_ShouldRecognizeDgTxt_ByOkLineAndGrid()
    {
        var path = WriteFile("sample.txt", SampleDgTxt);

        var detector = WaferMapFormatDetector.CreateDefault();
        var probe = new FormatProbe(".txt", Encoding.UTF8.GetBytes(SampleDgTxt));
        var (reader, score) = detector.DetectWithScore(probe);

        Assert.IsType<DgTxtMapReader>(reader);
        Assert.True(score >= 0.8, $"DGtxt 识别置信度应 ≥ 0.8，实际 {score:F2}");
    }

    [Fact]
    public void Read_ShouldSplitHeaderGridFooter_AndDecodeDies()
    {
        var path = WriteFile("sample.txt", SampleDgTxt);
        var map = new DgTxtMapReader().Read(path);

        // 网格 3 行 × 5 列，行标 "001|" 4 字符被剥离
        Assert.Equal(WaferMapFormat.DgTxt, map.Format);
        Assert.Equal(3, map.Layout.Rows);
        Assert.Equal(5, map.Layout.Columns);
        Assert.Equal(15, map.Dies.Count);

        // 题头第 7 行 OK 码声明被识别：bin "1" 与 "A" 是 OK bin
        Assert.Contains(map.BinDefinitions, b => b.Key == "1" && b.Value.Description.Contains("OK bin"));
        Assert.Contains(map.BinDefinitions, b => b.Key == "A" && b.Value.Description.Contains("OK bin"));

        // 空格 → Null（空位），不携带 bin 码
        Assert.Equal(NeutralBinClass.Null, map.GetDie(4, 0)?.Class);
        Assert.Equal(string.Empty, map.GetDie(4, 0)?.BinCode);

        // 未提供配方映射 → 其余 bin 判 Unknown，并产生告警
        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(0, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "DGTXT_NO_BIN_CLASS");
    }

    [Fact]
    public void Read_WithBinClassMap_ShouldClassifyPassFail()
    {
        var path = WriteFile("sample.txt", SampleDgTxt);
        var map = new DgTxtMapReader(new Dictionary<string, NeutralBinClass>
        {
            ["1"] = NeutralBinClass.Pass,
            ["A"] = NeutralBinClass.Fail,
        }).Read(path);

        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(3, 0)?.Class);
        Assert.Equal(9, map.GoodDies.Count());
        Assert.DoesNotContain(map.Issues, i => i.Code == "DGTXT_NO_BIN_CLASS");
    }

    [Fact]
    public void Read_ShouldPreserveHeaderAndFooterInMetadata()
    {
        var path = WriteFile("sample.txt", SampleDgTxt);
        var map = new DgTxtMapReader().Read(path);

        Assert.True(map.Metadata.TryGetValue("Header.0", out var h0) && h0 == "DEVICE: DG-DEMO");
        Assert.True(map.Metadata.TryGetValue("Footer.0", out var f0) && f0 == "BIN SUMMARY");
    }

    // ---------- 多位 bin 码场景 ----------

    [Fact]
    public void Read_ShouldSupportTwoDigitBinCodes()
    {
        // 2 位 bin 码（无行标/行尾/分隔符），列数 = 宽 / 2
        const string content = """
            Good Bin: 01;0A
            01010A0101
            0A01010101
            """;
        var path = WriteFile("twodigit.txt", content);
        var map = new DgTxtMapReader(new Dictionary<string, NeutralBinClass>
        {
            ["01"] = NeutralBinClass.Pass,
            ["0A"] = NeutralBinClass.Fail,
        }, digitCount: 2).Read(path);

        Assert.Equal(2, map.Layout.Rows);
        Assert.Equal(5, map.Layout.Columns);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(2, 0)?.Class);
        Assert.Equal("01", map.GetDie(0, 0)?.BinCode);
        Assert.Equal("0A", map.GetDie(2, 0)?.BinCode);
    }

    // ---------- 边界场景 ----------

    [Fact]
    public void Read_EmptyFile_ShouldIssueNoGrid()
    {
        var path = WriteFile("empty.txt", "");
        var map = new DgTxtMapReader().Read(path);

        Assert.Equal(0, map.Dies.Count);
        Assert.Contains(map.Issues, i => i.Code == "DGTXT_NO_GRID" && !i.IsWarning);
    }

    [Fact]
    public void Read_NoEqualLengthGrid_ShouldIssueNoGrid()
    {
        var path = WriteFile("junk.txt", "not a grid\nat all\nhere");
        var map = new DgTxtMapReader().Read(path);

        Assert.Equal(0, map.Dies.Count);
        Assert.Contains(map.Issues, i => i.Code == "DGTXT_NO_GRID" && !i.IsWarning);
    }

    [Fact]
    public void Detect_NonDgTxtContent_ShouldNotBeRecognized()
    {
        var path = WriteFile("plain.txt", "this is not a wafer map at all");

        Assert.Throws<UnsupportedWaferMapFormatException>(() =>
            new WaferMapImporter().Import(path));
    }

    [Fact]
    public void Read_UnknownBin_ShouldBeClassifiedUnknown()
    {
        const string content = """
            Good Bin: 1
            11X1
            1111
            """;
        var path = WriteFile("unknown-bin.txt", content);
        var map = new DgTxtMapReader(new Dictionary<string, NeutralBinClass>
        {
            ["1"] = NeutralBinClass.Pass,
        }).Read(path);

        Assert.Equal(NeutralBinClass.Unknown, map.GetDie(2, 0)?.Class);
        Assert.Contains(map.Issues, i => i.Code == "DGTXT_UNKNOWN_BIN");
    }
}
