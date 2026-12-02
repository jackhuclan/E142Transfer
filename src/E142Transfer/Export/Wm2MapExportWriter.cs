using System.Globalization;
using System.Text;
using E142Transfer.Import.Model;

namespace E142Transfer.Export;

/// <summary>
/// 天通 Bump Bonder .wm2 真实写出器。
///
/// 产出可被 <see cref="E142Transfer.Import.Readers.Wm2MapReader"/> 读回的 INI 四段文本：
/// [FileInfo]/[Process]/[Condition]/[BinList]。
///
/// 分类保真约定：导入文件若声明了 Category1..CategoryN，则其名称、标记与顺序
/// 是客户文件事实，必须原样写回；只有 CategoryNCount 与 [BinList] 网格依据当前图
/// 重新统计。禁止重新生成标记、重命名分类或按字母/语义重排。
/// 当前图出现文件未声明的新 bin 时，才在末尾追加并分配不冲突的标记。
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

        // 数量只从当前图的 die 逐颗累加，绝不读取任何导入声明值。
        var countOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var die in data.Dies)
        {
            if (die.BinCode.Length == 0) continue;
            countOf.TryGetValue(die.BinCode, out var seen);
            countOf[die.BinCode] = seen + 1;
        }

        // 文件声明过的分类原样入表：Name / Mark / 顺序均不改写。
        // SourceCode 是网格字符在 die.BinCode 上的取值，wm2 中即 CategoryNMark。
        var entries = new List<(string Name, string Mark, string SourceCode)>();
        var usedMarks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in data.BinCategories)
        {
            if (category.Mark.Length == 0) continue;
            entries.Add((Sanitize(category.Name), Sanitize(category.Mark), category.Mark));
            usedMarks.Add(category.Mark);
        }

        // 当前图里出现文件未声明的新 bin：追加到末尾并分配未占用的标记。
        // 这是唯一允许新增分类的情形，已有分类绝不因此改序或改名。
        var nextMark = 0;
        foreach (var bin in data.BinCounts)
        {
            if (usedMarks.Contains(bin.BinCode)) continue;
            var mark = AllocateMark(usedMarks, ref nextMark);
            var name = string.IsNullOrWhiteSpace(bin.Description) ? bin.BinCode : bin.Description;
            entries.Add((Sanitize(name), mark.ToString(), bin.BinCode));
        }

        // die.BinCode → 写出网格字符；声明过的分类直接沿用文件中的 Mark。
        var markOf = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Mark.Length > 0 && !markOf.ContainsKey(entry.SourceCode))
                markOf[entry.SourceCode] = entry.Mark[0];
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
        writer.WriteLine($"CategoryCount={entries.Count.ToString(CultureInfo.InvariantCulture)}");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            writer.WriteLine($"Category{i + 1}Name={entry.Name}");
            writer.WriteLine($"Category{i + 1}Mark={entry.Mark}");
            writer.WriteLine($"Category{i + 1}Count={countOf.GetValueOrDefault(entry.SourceCode).ToString(CultureInfo.InvariantCulture)}");
        }
        writer.WriteLine();

        writer.WriteLine("[BinList]");
        // 键 000 是列标尺（Reader 跳过 rowNo<=0）：优先还原导入文件的原始刻度，
        // 源文件缺失或列数变化时按 wm2 惯例生成（每 5 列 '+'、每 10 列 '|'）。
        var ruler = data.ColumnRuler is { Length: > 0 } original && original.Length == cols
            ? original
            : BuildRuler(cols);
        writer.WriteLine($"000={ruler}");
        for (var r = 0; r < rows; r++)
        {
            var cells = new char[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null
                    ? NonDieMark
                    : markOf.TryGetValue(die.BinCode, out var token) ? token : NonDieMark;
            }
            writer.WriteLine($"{(r + 1):D3}={new string(cells)}");
        }
    }

    /// <summary>按 wm2 惯例生成列标尺：每 5 列 '+'、每 10 列 '|'，其余 '-'。</summary>
    private static string BuildRuler(int columns)
    {
        var chars = new char[columns];
        for (var i = 0; i < columns; i++)
        {
            var position = i + 1;
            chars[i] = position % 10 == 0 ? '|' : position % 5 == 0 ? '+' : '-';
        }
        return new string(chars);
    }

    /// <summary>分配一个既不是空位标记、也未占用的单字符标记。</summary>
    private static char AllocateMark(HashSet<string> usedMarks, ref int next)
    {
        for (var attempt = 0; attempt < 4096; attempt++)
        {
            var candidate = ExportGridSupport.SingleCharMark(next++);
            if (candidate == NonDieMark) continue;
            if (usedMarks.Add(candidate.ToString())) return candidate;
        }
        throw new InvalidOperationException("可用类别标记已耗尽，无法导出新增 bin");
    }

    private static string Sanitize(string value) => value.Replace('\r', ' ').Replace('\n', ' ');
}
