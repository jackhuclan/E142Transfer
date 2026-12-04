using System.Buffers.Binary;
using System.Globalization;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;

namespace WaferMap.Export;

/// <summary>
/// 东京电子 TEL P8 V1（RMP）私有二进制图谱写出器，与 <see cref="TelV1MapReader"/> 对称。
///
/// <para>写出布局：<c>[u16 LE 行数] + 每行 [u32 LE 起始列][u16 LE die 数]
/// + N × [4 字节 Parity 位域][u8 dieData]</c>。空行写 6 字节头 + die 数 0。</para>
///
/// <para>Parity 位域优先从 die 属性 <see cref="TelV1MapReader.BinDataAttribute"/> 原样回读，
/// 否则按 <c>bin = 1 &lt;&lt; bin码</c> 生成（bin 码 0..31，非法则 Pass→1、其余→2）；
/// dieData 同理优先取 <see cref="TelV1MapReader.DieDataAttribute"/>，否则按
/// <c>Pass ? 0 : 1</c> 推导。降级明细回填 <c>issues</c>。</para>
/// </summary>
public sealed class TelV1MapExportWriter : IWaferMapExportWriter
{
    private const int MaxGridDimension = 65535;
    private const byte PassBin = 1;
    private const byte FallbackBin = 2;
    private const byte DefaultPassDieData = 0;
    private const byte DefaultFailDieData = 1;

    private readonly int _minFirstX;

    /// <param name="minFirstX">导入时保留的起始列基准；默认 1，与样本口径一致。</param>
    public TelV1MapExportWriter(int minFirstX = 1)
    {
        if (minFirstX is < 1 or > MaxGridDimension)
            throw new ArgumentOutOfRangeException(nameof(minFirstX), minFirstX,
                $"起始列基准必须在 1..{MaxGridDimension}");
        _minFirstX = minFirstX;
    }

    public string Key => "TelV1";

    public string DisplayName => "TEL V1 图谱（RMP 二进制）";

    public string FileExtension => ".rmp";

    public string FilterText => "TEL V1 图谱 (*.rmp)|*.rmp|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path) => Write(data, path, issues: null);

    /// <summary>按所选格式生成文件，并把 bin/dieData 降级事项回填到 <paramref name="issues"/>。</summary>
    public void Write(WaferMapExportData data, string path, ICollection<string>? issues)
    {
        ValidateGrid(data);
        var dies = ResolveDies(data, map: null, issues);
        WriteCore(data, path, dies);
    }

    /// <summary>
    /// 从导入侧中性模型直接导出，供非 UI 调用方（脚本、批处理）使用；
    /// 保留起始列基准、Parity 位域与 dieData，使 round-trip 逐字节一致。
    /// </summary>
    public static void WriteNeutral(NeutralWaferMap map, string path)
    {
        ArgumentNullException.ThrowIfNull(map);

        var dies = map.Dies.Values
            .Select(d => new ExportDie(d.X, d.Y, d.BinCode, d.Class,
                map.BinDefinitions.TryGetValue(d.BinCode, out var def) ? def.Description : string.Empty))
            .ToArray();
        var counts = dies
            .GroupBy(d => (d.BinCode, d.Class))
            .Select(g => new ExportBinCount(g.Key.BinCode, g.Key.Class, g.Count(), g.First().Description))
            .ToArray();

        var data = new WaferMapExportData
        {
            SourcePath = map.SourcePath,
            SubstrateId = map.SubstrateId,
            DeviceId = map.DeviceId,
            LotId = map.LotId,
            Columns = map.Layout.Columns,
            Rows = map.Layout.Rows,
            Dies = dies,
            BinCounts = counts,
        };

        var minFirstX = int.TryParse(map.Metadata.GetValueOrDefault("TelV1MinFirstX"),
            NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 1
            ? parsed : 1;
        var writer = new TelV1MapExportWriter(minFirstX);
        writer.WriteWithAttributes(data, path, map);
    }

    /// <summary>带中性模型的写出：优先从 die 属性回读位域与 dieData，保证 round-trip 一致。</summary>
    private void WriteWithAttributes(WaferMapExportData data, string path, NeutralWaferMap map)
    {
        ValidateGrid(data);
        var dies = ResolveDies(data, map, issues: null);
        WriteCore(data, path, dies);
    }

    private void WriteCore(WaferMapExportData data, string path,
        List<(ExportDie Die, uint BinData, byte DieData)> dies)
    {
        var buffer = new List<byte>(TelV1MapReader.HeaderSize + TelV1MapReader.RowHeaderSize * data.Rows
            + dies.Count * TelV1MapReader.DieRecordSize);

        Span<byte> rowCount = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(rowCount, (ushort)data.Rows);
        buffer.Add(rowCount[0]);
        buffer.Add(rowCount[1]);

        for (var y = 0; y < data.Rows; y++)
        {
            var run = dies.Where(d => d.Die.Y == y).OrderBy(d => d.Die.X).ToList();
            var startColumn = run.Count == 0 ? 1 : run[0].Die.X + _minFirstX;
            if (startColumn is < 1 or > MaxGridDimension || (long)startColumn + run.Count - 1 > MaxGridDimension)
                throw new ArgumentOutOfRangeException(nameof(data),
                    $"第 {y + 1} 行列范围 {startColumn}..{startColumn + run.Count - 1} 超过 1..{MaxGridDimension}");

            AppendU32Le(buffer, (uint)startColumn);
            AppendU16Le(buffer, run.Count);
            foreach (var entry in run)
            {
                AppendU32Le(buffer, entry.BinData);
                buffer.Add(entry.DieData);
            }
        }

        File.WriteAllBytes(path, buffer.ToArray());
    }

    private static void ValidateGrid(WaferMapExportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Columns <= 0 || data.Rows <= 0 ||
            data.Columns > MaxGridDimension || data.Rows > MaxGridDimension)
            throw new ArgumentOutOfRangeException(nameof(data),
                $"TelV1 网格非法：Columns={data.Columns}, Rows={data.Rows}（有效范围 1..{MaxGridDimension}）");
    }

    private static List<(ExportDie Die, uint BinData, byte DieData)> ResolveDies(
        WaferMapExportData data, NeutralWaferMap? map, ICollection<string>? issues)
    {
        var result = new List<(ExportDie, uint, byte)>(data.Dies.Count);
        var seen = new HashSet<(int X, int Y)>();

        for (var i = 0; i < data.Dies.Count; i++)
        {
            var die = data.Dies[i];
            if (die.X < 0 || die.X >= data.Columns || die.Y < 0 || die.Y >= data.Rows)
                throw new ArgumentOutOfRangeException(nameof(data),
                    $"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 超出网格 0..{data.Columns - 1} × 0..{data.Rows - 1}");
            if (!seen.Add((die.X, die.Y)))
                throw new ArgumentException($"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 重复", nameof(data));

            uint binData = 0;
            var fromMap = map is not null
                && map.TryGetDieAttributes(die.X, die.Y, out var values)
                && values is { Length: > 0 }
                && uint.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out binData);
            var bin = fromMap ? binData : TelV1MapReader.EncodeBinData(EncodeBin(die.BinCode, die.Class));
            if (!fromMap)
                issues?.Add($"die ({die.X},{die.Y}) 无 TelV1 Parity 属性，按 bin {EncodeBin(die.BinCode, die.Class)} 生成");

            byte dieData = 0;
            var dieDataFromMap = map is not null
                && map.TryGetDieAttributes(die.X, die.Y, out var v2)
                && v2 is { Length: > 1 }
                && byte.TryParse(v2[1], NumberStyles.None, CultureInfo.InvariantCulture, out dieData);
            var flag = dieDataFromMap ? dieData
                : die.Class == NeutralBinClass.Pass ? DefaultPassDieData : DefaultFailDieData;
            if (!dieDataFromMap)
                issues?.Add($"die ({die.X},{die.Y}) 无 TelV1 dieData 属性，按类别推导为 {flag}");

            result.Add((die, bin, flag));
        }

        result.Sort(static (a, b) =>
        {
            var byRow = a.Item1.Y.CompareTo(b.Item1.Y);
            return byRow != 0 ? byRow : a.Item1.X.CompareTo(b.Item1.X);
        });
        return result;
    }

    /// <summary>数字码 0..31 原样编码为 1&lt;&lt;bin；非法时 Pass→1、其余→2。</summary>
    private static int EncodeBin(string binCode, NeutralBinClass binClass)
    {
        if (int.TryParse(binCode, NumberStyles.None, CultureInfo.InvariantCulture, out var code)
            && code is >= 0 and <= 31)
            return code;
        return binClass == NeutralBinClass.Pass ? PassBin : FallbackBin;
    }

    private static void AppendU16Le(List<byte> buffer, int value)
    {
        buffer.Add((byte)value);
        buffer.Add((byte)(value >> 8));
    }

    private static void AppendU32Le(List<byte> buffer, uint value)
    {
        buffer.Add((byte)value);
        buffer.Add((byte)(value >> 8));
        buffer.Add((byte)(value >> 16));
        buffer.Add((byte)(value >> 24));
    }
}
