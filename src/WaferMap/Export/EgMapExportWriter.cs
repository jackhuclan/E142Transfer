using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;

namespace WaferMap.Export;

/// <summary>
/// Amkor 自定义二进制 EG 图谱写出器，与 <see cref="EgMapReader"/> 对称。
///
/// <para>写出的字节序遵循样本：头部标量为小端 u16，逐行记录字段为大端 u16，
/// bin 为单字节，记录尾为大端 u32 零标记（最后一条省略）。</para>
///
/// <para>头部未确证字段的处理：若构造时传入 <c>Metadata["EgRawHeader"]</c>（由导入时保留），
/// 则整体回写该 118 字节头并只覆盖 Rows/Columns；否则构造干净头部，未确证字段填 0。
/// 这样导入→导出的 round-trip 可做到头部逐字节一致，而从其他格式转入的图
/// 也不会凭空塞入无依据的厂内数值。</para>
///
/// <para>bin 映射（数字码优先，否则降级）：bin 码可解析为 1..255 的十进制数时原样写入；
/// 否则 Pass→1、其余→2，降级明细记入 <see cref="Write(WaferMapExportData,string,ICollection{string}?)"/>
/// 的 issues 集合。Null 空位不写——EG 只列已测 die，与样本口径一致。</para>
/// </summary>
public sealed class EgMapExportWriter : IWaferMapExportWriter
{
    private const int VersionOffset = 0x06;
    private const int RowsOffset = 0x4E;
    private const int ColumnsOffset = 0x52;
    private const byte PassBin = 1;
    private const byte FallbackBin = 2;

    private readonly string? _rawHeaderHex;

    /// <param name="rawHeaderHex">导入时保留的 EG 原始头部十六进制串；为 null 时构造干净头部。</param>
    public EgMapExportWriter(string? rawHeaderHex = null) => _rawHeaderHex = rawHeaderHex;

    public string Key => "Eg";

    public string DisplayName => "Amkor EG 图谱（二进制）";

    public string FileExtension => ".eg";

    public string FilterText => "EG 图谱 (*.eg)|*.eg|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path) => Write(data, path, issues: null);

    /// <summary>按所选格式生成文件，并把 bin 降级等非致命事项回填到 <paramref name="issues"/>。</summary>
    public void Write(WaferMapExportData data, string path, ICollection<string>? issues)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (data.Columns <= 0 || data.Rows <= 0 ||
            data.Columns > ushort.MaxValue || data.Rows > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(data),
                $"EG 网格非法：Columns={data.Columns}, Rows={data.Rows}（有效范围 1..{ushort.MaxValue}）");

        // 先全量校验再落盘：避免写了一半才因坐标问题留下损坏文件。
        var dies = ValidateAndSort(data, issues);
        var header = BuildHeader(data, _rawHeaderHex);
        var buffer = new List<byte>(header.Length + dies.Count * 3);
        buffer.AddRange(header);

        var records = new List<List<(ExportDie Die, byte Bin)>>();
        foreach (var group in dies.GroupBy(d => d.Die.Y).OrderBy(g => g.Key))
            records.AddRange(SplitRuns(group.OrderBy(d => d.Die.X).ToList()));

        for (var i = 0; i < records.Count; i++)
        {
            var run = records[i];
            AppendU16Be(buffer, run[0].Die.X + 1);   // 起始列（1 基）
            AppendU16Be(buffer, run[0].Die.Y + 1);   // 行号（1 基）
            AppendU16Be(buffer, run.Count);          // 本段 die 数
            AppendU16Be(buffer, 0);                  // 标志
            foreach (var (_, bin) in run) buffer.Add(bin);

            // 末条记录省略尾标记，与真实样本一致；其余写大端 u32 零。
            if (i < records.Count - 1) AppendU32Be(buffer, 0);
        }

        File.WriteAllBytes(path, buffer.ToArray());
    }

    /// <summary>
    /// 从导入侧的中性模型直接导出，供非 UI 调用方（脚本、批处理）使用；
    /// 保留原始头部，使 round-trip 逐字节一致。
    /// </summary>
    public static void WriteNeutral(NeutralWaferMap map, string path)
    {
        ArgumentNullException.ThrowIfNull(map);

        var dies = map.Dies.Values
            .Select(d => new ExportDie(d.X, d.Y, d.BinCode, d.Class, DescriptionOf(map, d.BinCode)))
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

        new EgMapExportWriter(map.Metadata.GetValueOrDefault("EgRawHeader")).Write(data, path);
    }

    private static string DescriptionOf(NeutralWaferMap map, string binCode) =>
        map.BinDefinitions.TryGetValue(binCode, out var def) ? def.Description : string.Empty;

    /// <summary>校验坐标/bin 并按 行→列 排序；返回 (die, EG bin 字节) 序列。</summary>
    private static List<(ExportDie Die, byte Bin)> ValidateAndSort(
        WaferMapExportData data, ICollection<string>? issues)
    {
        var result = new List<(ExportDie, byte)>(data.Dies.Count);
        var seen = new HashSet<(int X, int Y)>();

        for (var i = 0; i < data.Dies.Count; i++)
        {
            var die = data.Dies[i];
            if (die.X < 0 || die.X >= data.Columns || die.Y < 0 || die.Y >= data.Rows)
                throw new ArgumentOutOfRangeException(nameof(data),
                    $"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 超出网格 0..{data.Columns - 1} × 0..{data.Rows - 1}");
            if (!seen.Add((die.X, die.Y)))
                throw new ArgumentException($"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 重复", nameof(data));

            var (bin, downgraded) = EncodeBin(die);
            if (downgraded)
                issues?.Add($"die ({die.X},{die.Y}) 的 bin [{die.BinCode}] 非 1..255 数值，已降级为 {bin}");
            result.Add((die, bin));
        }

        result.Sort(static (a, b) =>
        {
            var byRow = a.Item1.Y.CompareTo(b.Item1.Y);
            return byRow != 0 ? byRow : a.Item1.X.CompareTo(b.Item1.X);
        });
        return result;
    }

    /// <summary>数字码优先；非数值 Pass→1、其余→2。返回 (bin 字节, 是否降级)。</summary>
    private static (byte Bin, bool Downgraded) EncodeBin(ExportDie die)
    {
        if (int.TryParse(die.BinCode, NumberStyles.None, CultureInfo.InvariantCulture, out var code)
            && code is >= 1 and <= byte.MaxValue)
            return ((byte)code, false);
        return die.Class == NeutralBinClass.Pass ? (PassBin, true) : (FallbackBin, true);
    }

    /// <summary>按行内列序拆成连续段；非连续位置分开写记录，不合成空 die。</summary>
    private static List<List<(ExportDie Die, byte Bin)>> SplitRuns(
        List<(ExportDie Die, byte Bin)> sorted)
    {
        var runs = new List<List<(ExportDie Die, byte Bin)>>();
        foreach (var pair in sorted)
        {
            if (runs.Count == 0 || !IsNextInRun(runs[^1][^1], pair)) runs.Add([]);
            runs[^1].Add(pair);
        }
        return runs;
    }

    private static bool IsNextInRun((ExportDie Die, byte Bin) a, (ExportDie Die, byte Bin) b) =>
        a.Die.Y == b.Die.Y && a.Die.X + 1 == b.Die.X;

    private static byte[] BuildHeader(WaferMapExportData data, string? rawHeaderHex)
    {
        byte[] header;
        if (rawHeaderHex is { Length: EgMapReader.HeaderSize * 2 } &&
            TryHexToBytes(rawHeaderHex, out var decoded) && decoded.Length == EgMapReader.HeaderSize)
        {
            header = decoded;
        }
        else
        {
            header = new byte[EgMapReader.HeaderSize];
            header[0] = (byte)'E';
            header[1] = (byte)'G';
            Encoding.ASCII.GetBytes(EgMapReader.ExpectedVersion).CopyTo(header, VersionOffset);
        }

        // 网格可能与导入时不同，始终以当前图为准。
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(RowsOffset, 2), (ushort)data.Rows);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(ColumnsOffset, 2), (ushort)data.Columns);
        return header;
    }

    private static bool TryHexToBytes(string hex, out byte[] bytes)
    {
        bytes = [];
        if (hex.Length % 2 != 0) return false;
        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void AppendU16Be(List<byte> buffer, int value)
    {
        buffer.Add((byte)(value >> 8));
        buffer.Add((byte)value);
    }

    private static void AppendU32Be(List<byte> buffer, uint value)
    {
        buffer.Add((byte)(value >> 24));
        buffer.Add((byte)(value >> 16));
        buffer.Add((byte)(value >> 8));
        buffer.Add((byte)value);
    }
}
