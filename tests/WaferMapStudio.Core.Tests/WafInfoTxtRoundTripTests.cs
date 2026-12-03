using System.Text;
using WaferMap.Export;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using WaferMapStudio.Core.Visuals;
using Xunit;

namespace WaferMapStudio.Core.Tests;

/// <summary>
/// Wafer Information TXT 导出闭环：导入 → 视觉模型 → 导出 → 再导入，
/// 网格、bin 计数与元数据必须全程保真；所有统计一律从当前图 die 重算。
/// </summary>
public sealed class WafInfoTxtRoundTripTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"wafinfo-roundtrip-{Guid.NewGuid():N}");

    public WafInfoTxtRoundTripTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    /// <summary>内圈 2×4：bin '1' ×4（Pass）、bin '2' ×2（Fail）、'.' ×2，外围整环空位（4 行 × 6 列）。</summary>
    private const string Sample = """
        ============ Wafer Information() ===========
        DEVICE:PRRBD000011DHCFEAEBSB2
        LOT NO:P5120064
        WAFER NO:P5120064-15
        Flat Dir:Bottom
        ROWCT:2
        COLCT:4
        XDIES:695
        YDIES:1880
        GDPW:6
        PASS DIE:4
        FAIL DIE:2
        YIELD:66.67 %
        Bin1:4
        Bin2:2


        ......
        .1111.
        .2..2.
        ......
        """;

    [Fact]
    public void ExportThenReimport_PreservesGridCountsAndMetadata()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("source.txt", Sample));
        var visual = WaferMapVisualMapper.Map(map);
        var data = WaferMapExportDataFactory.FromVisual(visual);

        var exportPath = Path.Combine(_tempDir, "exported.txt");
        new WafInfoTxtExportWriter().Write(data, exportPath);

        var reimported = new WafInfoTxtReader().Read(exportPath);

        Assert.Equal(WaferMapFormat.WafInfoTxt, reimported.Format);
        Assert.Equal(map.DeviceId, reimported.DeviceId);
        Assert.Equal(map.LotId, reimported.LotId);
        Assert.Equal(map.SubstrateId, reimported.SubstrateId);
        Assert.Equal(map.Layout.Rows, reimported.Layout.Rows);
        Assert.Equal(map.Layout.Columns, reimported.Layout.Columns);

        // 计数从当前图重算，与源图逐类一致。
        foreach (var cls in new[] { NeutralBinClass.Pass, NeutralBinClass.Fail, NeutralBinClass.Null })
        {
            Assert.Equal(
                map.Dies.Values.Count(d => d.Class == cls),
                reimported.Dies.Values.Count(d => d.Class == cls));
        }

        // bin 类别在闭环后保持一致（计数对账推断两次结果相同）。
        Assert.Equal(
            map.BinDefinitions["1"].Class,
            reimported.BinDefinitions["1"].Class);
        Assert.Equal(
            map.BinDefinitions["2"].Class,
            reimported.BinDefinitions["2"].Class);
    }

    [Fact]
    public void Export_RecomputesAllCounts_FromCurrentDies()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("source.txt", Sample));
        var data = WaferMapExportDataFactory.FromVisual(WaferMapVisualMapper.Map(map));

        var exportPath = Path.Combine(_tempDir, "exported.txt");
        new WafInfoTxtExportWriter().Write(data, exportPath);

        var text = File.ReadAllText(exportPath);
        Assert.Contains("PASS DIE:4", text, StringComparison.Ordinal);
        Assert.Contains("FAIL DIE:2", text, StringComparison.Ordinal);
        Assert.Contains("GDPW:6", text, StringComparison.Ordinal);
        Assert.Contains("Bin1:4", text, StringComparison.Ordinal);
        Assert.Contains("Bin2:2", text, StringComparison.Ordinal);
        Assert.Contains("YIELD:66.67 %", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_ShouldProduceEqualWidthGrid_WithDotForEmptyCells()
    {
        var map = new WafInfoTxtReader().Read(WriteFile("source.txt", Sample));
        var data = WaferMapExportDataFactory.FromVisual(WaferMapVisualMapper.Map(map));

        var exportPath = Path.Combine(_tempDir, "exported.txt");
        new WafInfoTxtExportWriter().Write(data, exportPath);

        var lines = File.ReadAllText(exportPath)
            .Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r')
            .Split('\r', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.All(c => c is '.' or >= '0' and <= '9'))
            .ToArray();

        Assert.Equal(2, lines.Length); // 导出按有效网格 2×4 写出（不含源文件的装饰性空位边框）
        Assert.All(lines, l => Assert.Equal(4, l.Length));
    }
}
