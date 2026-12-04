using System.Buffers.Binary;
using WaferMap.Export;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// TelV1（RMP）写出器测试：注册表元数据、样本逐字节 round-trip、
/// bin/dieData 降级、空行、异常校验与再导入闭环。
/// </summary>
public sealed class TelV1MapExportWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-TelV1Writer-" + Guid.NewGuid().ToString("N"));

    public TelV1MapExportWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static WaferMapExportData SampleData(int columns = 12, int rows = 10,
        List<ExportDie>? dies = null)
    {
        dies ??= new List<ExportDie>
        {
            new(3, 0, "1", NeutralBinClass.Pass, "Pass"),
            new(4, 0, "1", NeutralBinClass.Pass, "Pass"),
            new(4, 1, "2", NeutralBinClass.Fail, "Fail"),
        };
        var counts = dies.GroupBy(d => (d.BinCode, d.Class))
            .Select(g => new ExportBinCount(g.Key.BinCode, g.Key.Class, g.Count(), g.First().Description))
            .ToArray();
        return new WaferMapExportData
        {
            SourcePath = "",
            SubstrateId = "W",
            DeviceId = "D",
            Columns = columns,
            Rows = rows,
            Dies = dies,
            BinCounts = counts,
        };
    }

    // ---------- 注册表元数据 ----------

    [Fact]
    public void Metadata_ShouldBeTelV1()
    {
        var writer = WaferMapExportFormats.ByKey("TelV1");

        Assert.NotNull(writer);
        Assert.Equal("TEL V1 图谱（RMP 二进制）", writer.DisplayName);
        Assert.Equal(".rmp", writer.FileExtension);
        Assert.Contains("*.rmp", writer.FilterText);
        Assert.Same(writer, WaferMapExportFormats.ByWaferMapFormat(WaferMapFormat.TelV1));
    }

    // ---------- 真实样本 round-trip ----------

    [Fact]
    public void WriteNeutral_ShouldBeByteIdenticalToSample()
    {
        var source = TelV1TestSupport.Sample();
        var map = new TelV1MapReader().Parse(source);
        var outPath = PathOf("roundtrip.rmp");

        TelV1MapExportWriter.WriteNeutral(map, outPath);

        Assert.Equal(source, File.ReadAllBytes(outPath));
    }

    [Fact]
    public void RoundTrip_ThroughImporter_ShouldKeepDiesAndClasses()
    {
        var source = TelV1TestSupport.Sample();
        var map = new TelV1MapReader().Parse(source);
        var outPath = PathOf("again.rmp");
        TelV1MapExportWriter.WriteNeutral(map, outPath);

        var outcome = new WaferMapImporter().Import(outPath);

        Assert.Equal(WaferMapFormat.TelV1, outcome.Format);
        Assert.Equal(96, outcome.Map.Dies.Count);
        Assert.Equal(87, outcome.Map.GoodDies.Count());
        Assert.Equal(9, outcome.Map.Dies.Values.Count(d => d.Class == NeutralBinClass.Fail));
        Assert.Empty(outcome.Map.Issues);
    }

    // ---------- 从 UI 快照导出 ----------

    [Fact]
    public void Write_ShouldProduceReadableFile()
    {
        // TelV1 的 X 基准由「最宽行」的起始列反推，故快照测试让最宽行从第 1 列开始。
        var data = SampleData(columns: 12, rows: 10,
        [
            new ExportDie(0, 0, "1", NeutralBinClass.Pass, "Pass"),
            new ExportDie(1, 0, "1", NeutralBinClass.Pass, "Pass"),
            new ExportDie(1, 1, "2", NeutralBinClass.Fail, "Fail"),
        ]);
        var outPath = PathOf("snapshot.rmp");

        new TelV1MapExportWriter().Write(data, outPath);

        var map = new TelV1MapReader().Read(outPath);
        Assert.Equal(3, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 1)?.Class);
    }

    [Fact]
    public void Write_ShouldRecordFallbackIssues()
    {
        var issues = new List<string>();

        new TelV1MapExportWriter().Write(SampleData(), PathOf("fallback.rmp"), issues);

        Assert.Equal(6, issues.Count); // 每颗 die 的 bin 与 dieData 各一条
        Assert.Contains(issues, s => s.Contains("Parity 属性"));
        Assert.Contains(issues, s => s.Contains("dieData 属性"));
    }

    [Fact]
    public void Write_ShouldUseDerivedBinWhenCodeIsNonNumeric()
    {
        var data = SampleData(columns: 1, rows: 1,
            [new ExportDie(0, 0, "(空 bin)", NeutralBinClass.Pass, "")]);
        var outPath = PathOf("derived.rmp");

        new TelV1MapExportWriter().Write(data, outPath);

        var map = new TelV1MapReader().Read(outPath);
        Assert.Equal("1", map.GetDie(0, 0)?.BinCode);
    }

    [Fact]
    public void Write_ShouldRespectMinFirstX()
    {
        var data = SampleData(columns: 1, rows: 1,
            [new ExportDie(0, 0, "1", NeutralBinClass.Pass, "")]);
        var outPath = PathOf("shift.rmp");

        new TelV1MapExportWriter(minFirstX: 4).Write(data, outPath);

        var bytes = File.ReadAllBytes(outPath);
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(2, 4)));
    }

    [Fact]
    public void Write_ShouldEmitEmptyRows()
    {
        var data = SampleData(columns: 2, rows: 3,
            [new ExportDie(0, 0, "1", NeutralBinClass.Pass, "")]);
        var outPath = PathOf("emptyrows.rmp");

        new TelV1MapExportWriter().Write(data, outPath);

        var bytes = File.ReadAllBytes(outPath);
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0, 2)));
        // 行1 有 1 颗 die、行2/3 空：总长 = 2 + 3×6 + 1×5。
        Assert.Equal(2 + 3 * 6 + 1 * 5, bytes.Length);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2 + 6 + 5 + 4, 2)));
    }

    // ---------- 写前校验 ----------

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(65536, 1)]
    public void Write_WithInvalidGrid_ShouldThrow(int columns, int rows)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TelV1MapExportWriter().Write(SampleData(columns, rows), PathOf("badgrid.rmp")));
    }

    [Fact]
    public void Write_WithOutOfRangeCoordinate_ShouldThrow()
    {
        var data = SampleData(columns: 2, rows: 1);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TelV1MapExportWriter().Write(data, PathOf("badcoord.rmp")));
    }

    [Fact]
    public void Write_WithDuplicateCoordinate_ShouldThrow()
    {
        var data = SampleData(columns: 2, rows: 1,
            [new ExportDie(0, 0, "1", NeutralBinClass.Pass, ""),
             new ExportDie(0, 0, "2", NeutralBinClass.Fail, "")]);
        Assert.Throws<ArgumentException>(() =>
            new TelV1MapExportWriter().Write(data, PathOf("dup.rmp")));
    }

    [Fact]
    public void Constructor_WithInvalidMinFirstX_ShouldThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelV1MapExportWriter(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelV1MapExportWriter(65536));
    }

    [Fact]
    public void WriteNeutral_WithNullMap_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() =>
            TelV1MapExportWriter.WriteNeutral(null!, PathOf("null.rmp")));
    }

    [Fact]
    public void Write_WithNullData_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new TelV1MapExportWriter().Write(null!, PathOf("null.rmp")));
    }
}
