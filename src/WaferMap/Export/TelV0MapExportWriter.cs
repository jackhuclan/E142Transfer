using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;

namespace WaferMap.Export;

/// <summary>
/// 东京电子 TEL P8 V0 私有二进制图谱写出器，与 <see cref="TelV0MapReader"/> 对称。
///
/// <para>写出布局：定长头（若 <c>Metadata["TelV0RawHeader"]</c> 存在则整体回写，
/// 否则构造干净头）+ 逐行记录 <c>[u32 LE 起始列][u8 die 数][N×(bin,flag)]</c>。
/// 行号由记录顺序决定，因此一行一段连续 die，行内空缺不写（与样本口径一致）。</para>
///
/// <para>flag 字节：若 die 携带 <see cref="TelV0MapReader.FlagAttribute"/> 属性则原样回写
/// （导入→导出 round-trip 逐字节一致）；否则按 <c>bin==1 ? 0 : 1</c> 推导（样本口径），
/// 并把降级明细回填到 <c>issues</c>。</para>
///
/// <para>bin 映射（数字码优先，否则降级）：1..255 十进制数原样写入；否则 Pass→1、
/// 其余→2。Null 空位不写——TelV0 只列已测 die。</para>
/// </summary>
public sealed class TelV0MapExportWriter : IWaferMapExportWriter
{
    private const byte PassBin = 1;
    private const byte FallbackBin = 2;
    private const byte DefaultPassFlag = 0;
    private const byte DefaultFailFlag = 1;
    private const int MaxGridDimension = 65535;

    private readonly string? _rawHeaderHex;

    /// <param name="rawHeaderHex">导入时保留的 TelV0 原始头部十六进制串；为 null 时构造干净头部。</param>
    public TelV0MapExportWriter(string? rawHeaderHex = null) => _rawHeaderHex = rawHeaderHex;

    public string Key => "TelV0";

    public string DisplayName => "TEL V0 图谱（二进制）";

    public string FileExtension => ".dat";

    public string FilterText => "TEL V0 图谱 (*.dat)|*.dat|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path) => Write(data, path, issues: null);

    /// <summary>按所选格式生成文件，并把 bin/flag 降级等非致命事项回填到 <paramref name="issues"/>。</summary>
    public void Write(WaferMapExportData data, string path, ICollection<string>? issues)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (data.Columns <= 0 || data.Rows <= 0 ||
            data.Columns > MaxGridDimension || data.Rows > MaxGridDimension)
            throw new ArgumentOutOfRangeException(nameof(data),
                $"TelV0 网格非法：Columns={data.Columns}, Rows={data.Rows}（有效范围 1..{MaxGridDimension}）");

        // 先全量校验再落盘：避免写了一半才因坐标问题留下损坏文件。
        var dies = ValidateAndSort(data);
        var header = BuildHeader(_rawHeaderHex);
        var buffer = new List<byte>(header.Length + dies.Count * 3);
        buffer.AddRange(header);

        // 按行分组 → 每行一段连续 die，行号 = 记录顺序（1 基）。
        var rowNumber = 0;
        foreach (var group in dies.GroupBy(d => d.Die.Y).OrderBy(g => g.Key))
        {
            rowNumber++;
            var run = group.OrderBy(d => d.Die.X).ToList();
            AppendU32Le(buffer, run[0].Die.X + 1);   // 起始列（1 基）
            buffer.Add((byte)run.Count);              // 本行 die 数（u8）

            foreach (var entry in run)
            {
                buffer.Add(entry.Bin);
                buffer.Add(ResolveFlag(entry.Die, entry.Bin, issues));
            }
        }

        File.WriteAllBytes(path, buffer.ToArray());
    }

    /// <summary>
    /// 从导入侧的中性模型直接导出，供非 UI 调用方（脚本、批处理）使用；
    /// 保留原始头部与每颗 die 的 flag，使 round-trip 逐字节一致。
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

        var writer = new TelV0MapExportWriter(map.Metadata.GetValueOrDefault("TelV0RawHeader"));
        writer.WriteWithFlags(data, path, map);
    }

    /// <summary>
    /// 带中性模型的写出：优先从 die 属性回读 flag，保证 round-trip 一致。
    /// </summary>
    private void WriteWithFlags(WaferMapExportData data, string path, NeutralWaferMap map)
    {
        var dies = ValidateAndSort(data);
        var header = BuildHeader(_rawHeaderHex);
        var buffer = new List<byte>(header.Length + dies.Count * 3);
        buffer.AddRange(header);

        var rowNumber = 0;
        foreach (var group in dies.GroupBy(d => d.Die.Y).OrderBy(g => g.Key))
        {
            rowNumber++;
            var run = group.OrderBy(d => d.Die.X).ToList();
            AppendU32Le(buffer, run[0].Die.X + 1);
            buffer.Add((byte)run.Count);

            foreach (var entry in run)
            {
                buffer.Add(entry.Bin);
                buffer.Add(ResolveFlagFromMap(map, entry.Die, entry.Bin));
            }
        }

        File.WriteAllBytes(path, buffer.ToArray());
    }

    private static string DescriptionOf(NeutralWaferMap map, string binCode) =>
        map.BinDefinitions.TryGetValue(binCode, out var def) ? def.Description : string.Empty;

    /// <summary>校验坐标/bin 并按 行→列 排序；返回 (die, TelV0 bin 字节) 序列。</summary>
    private static List<(ExportDie Die, byte Bin)> ValidateAndSort(WaferMapExportData data)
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

            var bin = EncodeBin(die);
            result.Add((die, bin));
        }

        result.Sort(static (a, b) =>
        {
            var byRow = a.Item1.Y.CompareTo(b.Item1.Y);
            return byRow != 0 ? byRow : a.Item1.X.CompareTo(b.Item1.X);
        });
        return result;
    }

    /// <summary>数字码优先；非数值 Pass→1、其余→2。</summary>
    private static byte EncodeBin(ExportDie die)
    {
        if (int.TryParse(die.BinCode, NumberStyles.None, CultureInfo.InvariantCulture, out var code)
            && code is >= 0 and <= byte.MaxValue)
            return (byte)code;
        return die.Class == NeutralBinClass.Pass ? PassBin : FallbackBin;
    }

    /// <summary>从 die 属性回读 flag；缺失/非法时按 bin 推导并记 issue。</summary>
    private static byte ResolveFlagFromMap(NeutralWaferMap map, ExportDie die, byte bin)
    {
        if (map.TryGetDieAttributes(die.X, die.Y, out var values) &&
            values is { Length: > 0 } &&
            byte.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var flag))
            return flag;
        return bin == PassBin ? DefaultPassFlag : DefaultFailFlag;
    }

    /// <summary>无中性模型时按 bin 推导 flag，并把每颗推导 die 记入 issues。</summary>
    private static byte ResolveFlag(ExportDie die, byte bin, ICollection<string>? issues)
    {
        var flag = bin == PassBin ? DefaultPassFlag : DefaultFailFlag;
        issues?.Add($"die ({die.X},{die.Y}) 无 TelV0 flag 属性，按 bin {bin} 推导为 {flag}");
        return flag;
    }

    private static byte[] BuildHeader(string? rawHeaderHex)
    {
        if (rawHeaderHex is { Length: TelV0MapReader.HeaderSize * 2 } &&
            TryHexToBytes(rawHeaderHex, out var decoded) && decoded.Length == TelV0MapReader.HeaderSize)
            return decoded;

        // 干净头：14 字节 magic + 空格填充 + 0x3D 换行 + 尾随空格，
        // 与真实样本头部布局逐字节同构（样本除 magic/换行外全为空格）。
        var header = new byte[TelV0MapReader.HeaderSize];
        Array.Fill(header, (byte)' ');
        Encoding.ASCII.GetBytes(TelV0MapReader.Magic).CopyTo(header, 0);
        header[0x3D] = 0x0A;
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

    private static void AppendU32Le(List<byte> buffer, int value)
    {
        buffer.Add((byte)value);
        buffer.Add((byte)(value >> 8));
        buffer.Add((byte)(value >> 16));
        buffer.Add((byte)(value >> 24));
    }
}
