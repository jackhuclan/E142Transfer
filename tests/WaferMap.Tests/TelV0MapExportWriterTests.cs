using System.Buffers.Binary;
using System.Text;
using WaferMap.Export;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// TelV0 写出器测试：接口元数据、头部字节序、逐行记录布局、bin/flag 降级策略、
/// 坐标校验，以及与读取器的逐字节 round-trip 闭环。
/// </summary>
public sealed class TelV0MapExportWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-TelV0Writer-" + Guid.NewGuid().ToString("N"));

    public TelV0MapExportWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static WaferMapExportData SampleData() => new()
    {
        SourcePath = "sample.dat",
        SubstrateId = "TEL-P8-V0-DEMO",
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
    public void Writer_ShouldExposeTelV0Metadata()
    {
        var writer = new TelV0MapExportWriter();
        Assert.Equal("TelV0", writer.Key);
        Assert.Equal(".dat", writer.FileExtension);
        Assert.Contains("*.dat", writer.FilterText);
        Assert.Equal("TEL V0 图谱（二进制）", writer.DisplayName);
    }

    [Fact]
    public void Registry_ShouldIncludeTelV0Writer()
    {
        Assert.NotNull(WaferMapExportFormats.ByKey("TelV0"));
        Assert.NotNull(WaferMapExportFormats.ByWaferMapFormat(WaferMapFormat.TelV0));
        Assert.Contains("TEL V0 图谱（二进制）", WaferMapExportFormats.DisplayNames);
    }

    // ---------- 写出字节 ----------

    [Fact]
    public void Write_ShouldProduceTelV0Header()
    {
        var path = PathOf("out.dat");
        new TelV0MapExportWriter().Write(SampleData(), path);
        var bytes = File.ReadAllBytes(path);

        Assert.Equal(TelV0MapReader.HeaderSize + 5 + 2 + 5 + 2, bytes.Length);
        Assert.Equal("TEL-P8-V0-DEMO", Encoding.ASCII.GetString(bytes, 0, 14));
        Assert.Equal(0x0A, bytes[0x3D]);
    }

    [Fact]
    public void Write_ShouldEncodeRowsAsU32LeStartColumnAndU8Count()
    {
        var path = PathOf("records.dat");
        new TelV0MapExportWriter().Write(SampleData(), path);
        var bytes = File.ReadAllBytes(path);

        var off = TelV0MapReader.HeaderSize;
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(off, 4))); // 起始列 4（X=3+1）
        Assert.Equal(1, bytes[off + 4]);        // die 数
        Assert.Equal(1, bytes[off + 5]);        // bin
        Assert.Equal(0, bytes[off + 6]);        // flag（bin 1 → 0）

        var second = off + 5 + 2;
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(second, 4))); // 起始列 5
        Assert.Equal(1, bytes[second + 4]);     // die 数
        Assert.Equal(2, bytes[second + 5]);     // bin
        Assert.Equal(1, bytes[second + 6]);     // flag（bin 2 → 1）
    }

    [Fact]
    public void Write_ShouldGroupDiesByRow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 8, Rows = 3,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(1, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(3, 2, "2", NeutralBinClass.Fail, "FAIL"),
            ],
            BinCounts = [],
        };
        var path = PathOf("grouped.dat");
        new TelV0MapExportWriter().Write(data, path);
        var bytes = File.ReadAllBytes(path);

        var off = TelV0MapReader.HeaderSize;
        // 第 1 行：起始列 1，2 颗 die。
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(off, 4)));
        Assert.Equal(2, bytes[off + 4]);
        // 第 2 行（Y=2）：起始列 4，1 颗 die。
        var second = off + 5 + 2 * 2;
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(second, 4)));
        Assert.Equal(1, bytes[second + 4]);
    }

    // ---------- bin / flag 降级 ----------

    [Fact]
    public void Write_ShouldPreferNumericBinCode()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 3, Rows = 1,
            Dies = [new ExportDie(0, 0, "7", NeutralBinClass.Fail, "CUSTOM")],
            BinCounts = [],
        };
        var path = PathOf("bin7.dat");
        new TelV0MapExportWriter().Write(data, path);
        Assert.Equal(7, File.ReadAllBytes(path)[TelV0MapReader.HeaderSize + 5]);
    }

    [Fact]
    public void Write_ShouldDowngradeNonNumericBins()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 4, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "(空 bin)", NeutralBinClass.Unknown, ""),
                new ExportDie(1, 0, "P", NeutralBinClass.Pass, "PASS"),
                new ExportDie(2, 0, "M", NeutralBinClass.Marked, "MARK"),
                new ExportDie(3, 0, "256", NeutralBinClass.Fail, "OUT OF RANGE"),
            ],
            BinCounts = [],
        };
        var path = PathOf("downgrade.dat");
        new TelV0MapExportWriter().Write(data, path);
        var bytes = File.ReadAllBytes(path);
        var off = TelV0MapReader.HeaderSize + 5;

        Assert.Equal(2, bytes[off]);       // Unknown → 2
        Assert.Equal(1, bytes[off + 2]);   // Pass 非数值 → 1
        Assert.Equal(2, bytes[off + 4]);   // Marked → 2
        Assert.Equal(2, bytes[off + 6]);   // 256 超出 u8 → 2
    }

    [Fact]
    public void Write_ShouldDeriveFlagsAndReportIssues()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 2, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(1, 0, "2", NeutralBinClass.Fail, "FAIL"),
            ],
            BinCounts = [],
        };
        var issues = new List<string>();
        var path = PathOf("flags.dat");
        new TelV0MapExportWriter().Write(data, path, issues);
        var bytes = File.ReadAllBytes(path);
        var off = TelV0MapReader.HeaderSize + 5;

        Assert.Equal(0, bytes[off + 1]);   // bin 1 → flag 0
        Assert.Equal(1, bytes[off + 3]);   // bin 2 → flag 1
        Assert.Equal(2, issues.Count);     // 两颗 die 都记了 flag 推导告警
        Assert.All(issues, i => Assert.Contains("推导", i));
    }

    // ---------- 校验 ----------

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 5)]
    [InlineData(65536, 5)]
    public void Write_WithInvalidGrid_ShouldThrow(int columns, int rows)
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D",
            Columns = columns, Rows = rows, Dies = [], BinCounts = [],
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TelV0MapExportWriter().Write(data, PathOf("bad.dat")));
    }

    [Fact]
    public void Write_WithOutOfRangeCoordinate_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 2, Rows = 1,
            Dies = [new ExportDie(5, 0, "1", NeutralBinClass.Pass, "PASS")],
            BinCounts = [],
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TelV0MapExportWriter().Write(data, PathOf("oor.dat")));
    }

    [Fact]
    public void Write_WithDuplicateCoordinate_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x.dat", SubstrateId = "W", DeviceId = "D", Columns = 2, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, "PASS"),
                new ExportDie(0, 0, "2", NeutralBinClass.Fail, "FAIL"),
            ],
            BinCounts = [],
        };
        Assert.Throws<ArgumentException>(() =>
            new TelV0MapExportWriter().Write(data, PathOf("dup.dat")));
    }

    // ---------- round-trip ----------

    [Fact]
    public void WriteNeutral_ShouldRoundTripSampleByteForByte()
    {
        var source = TelV0TestSupport.Sample();
        var path = PathOf("source.dat");
        File.WriteAllBytes(path, source);

        var map = new TelV0MapReader().Read(path);
        var outPath = PathOf("roundtrip.dat");
        TelV0MapExportWriter.WriteNeutral(map, outPath);

        Assert.Equal(source, File.ReadAllBytes(outPath));
    }

    [Fact]
    public void WriteThenRead_ShouldPreserveDiesAndClasses()
    {
        var data = SampleData();
        var path = PathOf("reimport.dat");
        new TelV0MapExportWriter().Write(data, path);

        var map = new TelV0MapReader().Read(path);

        Assert.Equal(2, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(3, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(4, 1)?.Class);
    }
}
