using System.Globalization;
using System.Text;
using E142Transfer.Import.Model;

namespace E142Transfer.Import.Export;

/// <summary>
/// 天通 Bump Bonder .wm2 真实写出器。
///
/// 产出可被 <see cref="Readers.Wm2MapReader"/> 读回的 INI 四段文本：
/// [FileInfo]/[Process]/[Condition]/[BinList]。每个当前 bin 分配一个单字符
/// Category 标记，CategoryNCount 与 [BinList] 网格均取自当前图实时统计，
/// 与头部声明天然一致（Reader 的交叉校验不会再报数量不符）。
/// </summary>
public sealed class Wm2MapExportWriter : IWaferMapExportWriter
{
    private const char NonDieMark = '.';

    public string Key => "Wm2";

    public string DisplayName => "WM2 图谱（Bump Bonder .wm2）";

    public string FileExtension => ".wm2";

    public string FilterText => "WM2 文件 (*.wm2)|*.wm2|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (cols, rows) = ExportGridSupport.EffectiveSize(data);
        var bins = ExportGridSupport.OrderedBins(data);

        // bin → 单字符类别标记；避开空位标记。
        var markOf = new Dictionary<(string Code, NeutralBinClass Class), char>();
        foreach (var bin in bins)
        {
            var candidate = ExportGridSupport.SingleCharMark(markOf.Count);
            while (candidate == NonDieMark)
                candidate = ExportGridSupport.SingleCharMark(markOf.Count + 1);
            markOf[(bin.BinCode, bin.Class)] = candidate;
        }

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("[FileInfo]");
        writer.WriteLine($"Name={Sanitize(data.DeviceId)}");
        writer.WriteLine("Machine=WaferMapStudio");
        writer.WriteLine("Model=Export");
        writer.WriteLine("DataClass=wm2");
        writer.WriteLine("DataForm=TEXT");
        writer.WriteLine("DataVer=1.0");
        writer.WriteLine("Memo=由当前图谱导出");
        writer.WriteLine("Creator=WaferMapStudio");
        writer.WriteLine("LastEditor=WaferMapStudio");
        writer.WriteLine();

        writer.WriteLine("[Process]");
        writer.WriteLine("ProcessName=Export");
        writer.WriteLine("MachineName=");
        writer.WriteLine("MachineSerialNo=");
        writer.WriteLine($"FinalDieX={cols.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"FinalDieY={rows.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine();

        writer.WriteLine("[Condition]");
        writer.WriteLine($"DeviceName={Sanitize(data.DeviceId)}");
        writer.WriteLine($"ColumnCount={cols.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"RowCount={rows.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine("OrientationFlat=180");
        writer.WriteLine("PositionDieX=0");
        writer.WriteLine("PositionDieY=0");
        writer.WriteLine($"NonDieMark={NonDieMark}");
        writer.WriteLine($"CategoryCount={bins.Count.ToString(CultureInfo.InvariantCulture)}");
        for (var i = 0; i < bins.Count; i++)
        {
            var bin = bins[i];
            var token = markOf[(bin.BinCode, bin.Class)];
            writer.WriteLine($"Category{i + 1}Name={Sanitize(bin.BinCode)}");
            writer.WriteLine($"Category{i + 1}Mark={token}");
            writer.WriteLine($"Category{i + 1}Count={bin.Count.ToString(CultureInfo.InvariantCulture)}");
        }
        writer.WriteLine();

        writer.WriteLine("[BinList]");
        // 键 000 是列标尺（Reader 跳过 rowNo<=0），给出易读刻度。
        writer.WriteLine($"000={new string('-', cols)}");
        for (var r = 0; r < rows; r++)
        {
            var cells = new char[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null
                    ? NonDieMark
                    : markOf.TryGetValue((die.BinCode, die.Class), out var token) ? token : NonDieMark;
            }
            writer.WriteLine($"{(r + 1):D3}={new string(cells)}");
        }
    }

    private static string Sanitize(string value) => value.Replace('\r', ' ').Replace('\n', ' ');
}
