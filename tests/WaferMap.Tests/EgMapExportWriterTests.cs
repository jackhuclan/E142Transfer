using System.Buffers.Binary;
using System.Text;
using WaferMap.Export;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// EG 写出器测试：接口元数据、头部字节序、bin 降级策略、坐标校验，
/// 以及与读取器的逐字节 round-trip 闭环。
/// </summary>
public sealed class EgMapExportWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-EgWriter-" + Guid.NewGuid().ToString("N"));

    public EgMapExportWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static WaferMapExportData SampleData() => new()
    {
        SourcePath = "sample.eg",
        SubstrateId = "WAFER-EG-01",
        DeviceId = "DEMO",
        Columns = 12,
        Rows = 10,
        Dies =
        [
            new ExportDie(3, 0, "1", NeutralBinClass.Pass, "PASS"),
            new ExportDie(4, 1, "2", NeutralBinClass.Fail, "FAIL"),
        ],
        BinCounts =
        [
            new ExportBinCount("1", NeutralBinClass.Pass, 1, "PASS"),
            new ExportBinCount("2", NeutralBinClass.Fail, 1, "FAIL"),
        ],
    };

    // ---------- 接口元数据 ----------

    [Fact]
    public void Writer_ShouldExposeEgMetadata()
    {
        var writer = new EgMapExportWriter();
        Assert.Equal("Eg", writer.Key);
        Assert.Equal(".eg", writer.FileExtension);
        Assert.Contains("*.eg", writer.FilterText);
        Assert.Equal("Amkor EG 图谱（二进制）", writer.DisplayName);
    }

    [Fact]
    public void Registry_ShouldIncludeEgWriter()
    {
        Assert.NotNull(WaferMapExportFormats.ByKey("Eg"));
        Assert.NotNull(WaferMapExportFormats.ByWaferMapFormat(WaferMapFormat.Eg));
        Assert.Contains("Amkor EG 图谱（二进制）", WaferMapExportFormats.DisplayNames);
    }

    // ---------- 写出字节 ----------

    [Fact]
    public void Write_ShouldProduceEgHeaderWithLittleEndianGrid()
    {
        var path = PathOf("out.eg");
        new EgMapExportWriter().Write(SampleData(), path);
        var bytes = File.ReadAllBytes(path);

        Assert.Equal((byte)'E', bytes[0]);
        Assert.Equal((byte)'G', bytes[1]);
        Assert.Equal("WAFER-EG-01", Encoding.ASCII.GetString(bytes, 0x06, 11));
        Assert.Equal(10, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x4E, 2)));
        Assert.Equal(12, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x52, 2)));
    }

    [Fact]
    public void Write_ShouldEncodeRowsAsBigEndianRecords()
    {
        var path = PathOf("records.eg");
        new EgMapExportWriter().Write(SampleData(), path);
        var bytes = File.ReadAllBytes(path);

        var off = EgMapReader.HeaderSize;
        Assert.Equal(4, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off, 2)));   // 起始列
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off + 2, 2))); // 行号
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off + 4, 2))); // die 数
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off + 6, 2))); // 标志
        Assert.Equal(1, bytes[off + 8]);                                               // bin
    }

    [Fact]
    public void Write_ShouldSplitNonContinuousRowIntoTwoRecords()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D", Columns = 8, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(4, 0, "2", NeutralBinClass.Fail, "FAIL"),
            ],
            BinCounts = [],
        };
        var path = PathOf("split.eg");
        new EgMapExportWriter().Write(data, path);
        var bytes = File.ReadAllBytes(path);

        var off = EgMapReader.HeaderSize;
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off, 2)));     // 起始列 1
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(off + 4, 2))); // 1 die
        var second = off + 8 + 1 + 4; // 头 8 + 1 bin + 4 尾标记
        Assert.Equal(5, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(second, 2)));  // 起始列 5
        // 末条记录省略尾标记
        Assert.Equal(bytes.Length, second + 8 + 1);
    }

    // ---------- bin 降级 ----------

    [Fact]
    public void Write_ShouldPreferNumericBinCode()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D", Columns = 3, Rows = 1,
            Dies = [new ExportDie(0, 0, "7", NeutralBinClass.Fail, "CUSTOM")],
            BinCounts = [],
        };
        var path = PathOf("bin7.eg");
        new EgMapExportWriter().Write(data, path);
        Assert.Equal(7, File.ReadAllBytes(path)[EgMapReader.HeaderSize + 8]);
    }

    [Fact]
    public void Write_ShouldDowngradeNonNumericBinsAndReport()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D", Columns = 4, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "(空 bin)", NeutralBinClass.Unknown, ""),
                new ExportDie(1, 0, "P", NeutralBinClass.Pass, "PASS"),
                new ExportDie(2, 0, "M", NeutralBinClass.Marked, "MARK"),
                new ExportDie(3, 0, "256", NeutralBinClass.Fail, "OUT OF RANGE"),
            ],
            BinCounts = [],
        };
        var issues = new List<string>();
        var path = PathOf("downgrade.eg");
        new EgMapExportWriter().Write(data, path, issues);
        var bytes = File.ReadAllBytes(path);
        var off = EgMapReader.HeaderSize;

        Assert.Equal(2, bytes[off + 8]);      // Unknown → 2
        Assert.Equal(1, bytes[off + 9]);      // Pass 非数值 → 1
        Assert.Equal(2, bytes[off + 10]);     // Marked → 2
        Assert.Equal(2, bytes[off + 11]);     // 256 超出 u8 → 2
        Assert.Equal(4, issues.Count);
    }

    // ---------- 校验 ----------

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 5)]
    public void Write_WithInvalidGrid_ShouldThrow(int columns, int rows)
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D",
            Columns = columns, Rows = rows, Dies = [], BinCounts = [],
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EgMapExportWriter().Write(data, PathOf("bad.eg")));
    }

    [Fact]
    public void Write_WithOutOfRangeCoordinate_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D", Columns = 2, Rows = 1,
            Dies = [new ExportDie(5, 0, "1", NeutralBinClass.Pass, "PASS")],
            BinCounts = [],
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EgMapExportWriter().Write(data, PathOf("oor.eg")));
    }

    [Fact]
    public void Write_WithDuplicateCoordinate_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.eg", SubstrateId = "W", DeviceId = "D", Columns = 2, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(0, 0, "2", NeutralBinClass.Fail, "FAIL"),
            ],
            BinCounts = [],
        };
        Assert.Throws<ArgumentException>(() =>
            new EgMapExportWriter().Write(data, PathOf("dup.eg")));
    }

    // ---------- round-trip ----------

    [Fact]
    public void WriteNeutral_ShouldRoundTripSampleByteForByte()
    {
        var source = EgTestSupport.Sample();
        var path = PathOf("source.eg");
        File.WriteAllBytes(path, source);

        var map = new EgMapReader().Read(path);
        var outPath = PathOf("roundtrip.eg");
        EgMapExportWriter.WriteNeutral(map, outPath);

        Assert.Equal(source, File.ReadAllBytes(outPath));
    }

    [Fact]
    public void WriteThenRead_ShouldPreserveDiesAndClasses()
    {
        var data = SampleData();
        var path = PathOf("reimport.eg");
        new EgMapExportWriter().Write(data, path);

        var map = new EgMapReader().Read(path);

        Assert.Equal(2, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
    }
}
