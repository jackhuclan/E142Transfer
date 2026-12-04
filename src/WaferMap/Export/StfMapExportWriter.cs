using System.Globalization;
using System.Text;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Stf;

namespace WaferMap.Export;

/// <summary>
/// SEMI STDF V4 图谱写出器，与 <see cref="WaferMap.Import.Readers.StfMapReader"/> 对称。
///
/// 写出的记录链：FAR → MIR → WIR → PIR → 每颗 die 一条 PRR → MRR。
/// 全部数值小端；C*n 为 1 字节长度 + ASCII；记录和字段顺序与仓库 STDF 样本一致，
/// 因此既有 Analysis_STDFDATFile 入口也能直接消费。
///
/// 表达力边界：STDF PART_FLG 只有 PASS/FAIL 两态，Marked / Edge / Skip / Reference
/// 等非良非明确不良类别只能靠 HARD_BIN 保留（bin 码必须是数值），读回后按 PassBins 判定。
/// 空位（Null）不写 PRR——STDF 只列已测 die，与既有 STDF 入口口径一致。
/// </summary>
public sealed class StfMapExportWriter : IWaferMapExportWriter
{
    private const byte FarTyp = 0, FarSub = 10;
    private const byte MirTyp = 1, MirSub = 10;
    private const byte WirTyp = 2, WirSub = 10;
    private const byte PirTyp = 5, PirSub = 10;
    private const byte PrrTyp = 5, PrrSub = 20;
    private const byte MrrTyp = 1, MrrSub = 20;

    private const byte PartFlagFail = 0x08;
    private const byte MirFieldCount = 8;
    private const int MaxCnLength = byte.MaxValue;

    private readonly StfCoordinateConvention _convention;

    public StfMapExportWriter(StfCoordinateConvention convention = StfCoordinateConvention.RowFirst)
    {
        _convention = convention;
    }

    public string Key => "Stf";

    public string DisplayName => "STDF V4 图谱（PRR 逐 die）";

    public string FileExtension => ".stdf";

    public string FilterText => "STDF 文件 (*.stdf;*.stf)|*.stdf;*.stf|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (data.Columns <= 0 || data.Rows <= 0)
            throw new ArgumentOutOfRangeException(nameof(data),
                $"STDF 网格非法：Columns={data.Columns}, Rows={data.Rows}（必须为正）");

        // 先全量校验再落盘：避免写了一半才因某个 bin 码不可转换而留下损坏文件。
        var dies = ValidateAndSort(data);
        var buffer = new List<byte>(64 + dies.Count * 40);

        AppendRecord(buffer, FarTyp, FarSub, [0x00, 0x04]); // MFF=0, VERS=4
        AppendRecord(buffer, MirTyp, MirSub, BuildMir(data));
        AppendRecord(buffer, WirTyp, WirSub, BuildWir(data));
        AppendRecord(buffer, PirTyp, PirSub, [0x01, 0x01]); // HEADER_NUM=1, SITE_NUM=1

        foreach (var (die, hardBin) in dies)
            AppendRecord(buffer, PrrTyp, PrrSub, BuildPrr(die, hardBin));

        AppendRecord(buffer, MrrTyp, MrrSub, [0x00, 0x00, 0x00, 0x00, 0x20]);

        File.WriteAllBytes(path, buffer.ToArray());
    }

    /// <summary>
    /// 从导入侧的中性模型直接导出，供非 UI 调用方（脚本、批处理）使用。
    /// 与 UI 路径不同：这里不经过"当前图"快照，导出的是文件中读到的 die。
    /// </summary>
    public static void WriteNeutral(
        NeutralWaferMap map, string path,
        StfCoordinateConvention convention = StfCoordinateConvention.RowFirst)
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
            StepSizeX = map.DieSizeX,
            StepSizeY = map.DieSizeY,
            ReferenceDie = map.ReferenceDie,
            Dies = dies,
            BinCounts = counts,
        };
        new StfMapExportWriter(convention).Write(data, path);
    }

    private static string DescriptionOf(NeutralWaferMap map, string binCode) =>
        map.BinDefinitions.TryGetValue(binCode, out var def) ? def.Description : string.Empty;

    /// <summary>按 行→列 排序并校验坐标/bin 码；返回可写的 (die, HARD_BIN) 序列。</summary>
    private static List<(ExportDie Die, int HardBin)> ValidateAndSort(WaferMapExportData data)
    {
        var result = new List<(ExportDie Die, int HardBin)>(data.Dies.Count);
        var seen = new HashSet<(int X, int Y)>();
        var badBins = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < data.Dies.Count; i++)
        {
            var die = data.Dies[i];
            if (die.X < 0 || die.X >= data.Columns || die.Y < 0 || die.Y >= data.Rows)
                throw new ArgumentOutOfRangeException(nameof(data),
                    $"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 超出网格 0..{data.Columns - 1} × 0..{data.Rows - 1}");
            if (!seen.Add((die.X, die.Y)))
                throw new ArgumentException($"第 {i + 1} 颗 die 坐标 ({die.X},{die.Y}) 重复", nameof(data));

            if (!int.TryParse(die.BinCode, NumberStyles.None, CultureInfo.InvariantCulture, out var hardBin)
                || hardBin is < 1 or > ushort.MaxValue)
            {
                badBins.Add(die.BinCode);
                continue;
            }
            result.Add((die, hardBin));
        }

        if (badBins.Count > 0)
            throw new NotSupportedException(
                $"STDF HARD_BIN 必须是 1..{ushort.MaxValue} 的十进制数，以下 bin 码无法转换：" +
                string.Join(", ", badBins.OrderBy(x => x, StringComparer.Ordinal).Select(x => $"[{x}]")) +
                "；请先在图中把非数值 bin 映射为数值 bin 再导出");

        result.Sort(static (a, b) =>
        {
            var byRow = a.Die.Y.CompareTo(b.Die.Y);
            return byRow != 0 ? byRow : a.Die.X.CompareTo(b.Die.X);
        });
        return result;
    }

    // ---------- MIR / WIR / PRR 记录体 ----------

    private static byte[] BuildMir(WaferMapExportData data)
    {
        var body = new List<byte>(64);
        AppendU32(body, 0);             // SETUP_T
        AppendU32(body, 0);             // START_T
        body.Add(1);                    // STAT_NUM
        body.Add((byte)'P');            // MODE_COD
        body.Add((byte)' ');            // RTST_COD
        body.Add((byte)' ');            // PROT_COD
        AppendU16(body, 0);             // BURN_TIM
        body.Add((byte)' ');            // CMOD_COD

        // STDF V4 MIR 固定 8 个 C*n 字段；本模型只持有前 3 个，其余留空。
        string[] fields =
        [
            data.LotId, data.DeviceId, string.Empty, string.Empty,
            string.Empty, string.Empty, string.Empty, string.Empty,
        ];
        foreach (var field in fields.Take(MirFieldCount)) AppendCn(body, field);
        return body.ToArray();
    }

    private static byte[] BuildWir(WaferMapExportData data)
    {
        var body = new List<byte>(32);
        body.Add(0x01);                 // HEADER_NUM（与样本一致）
        body.Add(0xFF);                 // SITE_NUM（样本占位 255）
        AppendU32(body, 0);             // START_T
        AppendCn(body, data.SubstrateId); // WAFER_ID
        return body.ToArray();
    }

    private byte[] BuildPrr(ExportDie die, int hardBin)
    {
        var body = new List<byte>(40);
        AppendCn(body, "\u0001");       // PART_ID：样本用 1 字节占位，PART_TXT 才是可读位号
        body.Add((byte)(die.Class == NeutralBinClass.Fail ? PartFlagFail : 0x00));
        AppendU16(body, 0);             // NUM_TEST
        AppendU16(body, hardBin);       // HARD_BIN（样本布局为 U2）
        AppendU16(body, hardBin);       // SOFT_BIN（无独立软 bin 定义，与 HARD_BIN 同值）
        AppendU16(body, RowCoordinate(die));  // X_COORD
        AppendU16(body, ColCoordinate(die));  // Y_COORD
        AppendU32(body, 0);             // TEST_T
        AppendCn(body, $"{die.Y + 1}-{die.X + 1}"); // PART_TXT：行-列，便于人工核对
        body.Add(0x00);                 // PART_FIX / FAIL_BIN 占位
        return body.ToArray();
    }

    private int RowCoordinate(ExportDie die) => _convention == StfCoordinateConvention.RowFirst
        ? die.Y + 1 : die.X + 1;

    private int ColCoordinate(ExportDie die) => _convention == StfCoordinateConvention.RowFirst
        ? die.X + 1 : die.Y + 1;

    // ---------- 低层字节写入 ----------

    private static void AppendRecord(List<byte> buffer, byte typ, byte sub, byte[] body)
    {
        if (body.Length > ushort.MaxValue)
            throw new NotSupportedException($"STDF 记录 (TYP={typ},SUB={sub}) 长度 {body.Length} 超出 U16 上限");
        buffer.Add((byte)body.Length);
        buffer.Add((byte)(body.Length >> 8));
        buffer.Add(typ);
        buffer.Add(sub);
        buffer.AddRange(body);
    }

    private static void AppendU16(List<byte> body, int value)
    {
        body.Add((byte)value);
        body.Add((byte)(value >> 8));
    }

    private static void AppendU32(List<byte> body, uint value)
    {
        body.Add((byte)value);
        body.Add((byte)(value >> 8));
        body.Add((byte)(value >> 16));
        body.Add((byte)(value >> 24));
    }

    private static void AppendCn(List<byte> body, string text)
    {
        // Encoding.ASCII 把非 ASCII 替换为 '?'，保证字节与长度一致；C*n 长度上限 255。
        var bytes = Encoding.ASCII.GetBytes(text ?? string.Empty);
        if (bytes.Length > MaxCnLength) Array.Resize(ref bytes, MaxCnLength);
        body.Add((byte)bytes.Length);
        body.AddRange(bytes);
    }
}
