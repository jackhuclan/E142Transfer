using System.Globalization;
using System.Text;
using WaferMap.Import.Model;

namespace WaferMap.Export;

/// <summary>
/// Wafer Information TXT 真实写出器。
///
/// 产出可被 <see cref="WaferMap.Import.Readers.WafInfoTxtReader"/> 读回的
/// "============ Wafer Information() ===========" 题头 + 等长字符网格文本，
/// 与该格式的源文件同构（CR-only 换行、'.' 空位、BinN 计数声明）。
///
/// 保真约定：设备/批次/晶圆号原样写回；网格尺寸取当前图有效网格；
/// PASS DIE / FAIL DIE / 各 BinN 计数一律从当前图 die 重新累计，
/// 绝不读取导入时的声明值。网格字符优先沿用 bin 码原字符（单字符时），
/// 多字符或与 '.' 冲突的 bin 码分配不冲突的单字符标记。
/// </summary>
public sealed class WafInfoTxtExportWriter : IWaferMapExportWriter
{
    private const char NonDieMark = '.';

    public string Key => "WafInfoTxt";

    public string DisplayName => "Wafer Information TXT（图谱信息文本 .txt）";

    public string FileExtension => ".txt";

    public string FilterText => "Wafer Information TXT (*.txt)|*.txt|全部文件 (*.*)|*.*";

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

        // bin 码 → 网格字符：单字符且非 '.' 的 bin 码直接沿用，其余分配不冲突标记。
        var marks = new Dictionary<string, char>(StringComparer.Ordinal);
        var used = new HashSet<char> { NonDieMark };
        foreach (var bin in ExportGridSupport.OrderedBins(data))
        {
            if (bin.BinCode.Length == 1 && bin.BinCode[0] != NonDieMark)
            {
                marks[bin.BinCode] = bin.BinCode[0];
                used.Add(bin.BinCode[0]);
            }
        }

        var next = 0;
        foreach (var bin in ExportGridSupport.OrderedBins(data))
        {
            if (marks.ContainsKey(bin.BinCode)) continue;
            marks[bin.BinCode] = AllocateMark(used, ref next);
        }

        var passCount = data.GoodDies;
        var failCount = data.ClassCounts().GetValueOrDefault(NeutralBinClass.Fail);

        // CR-only 换行：与该格式的源文件保持同构，读回端两种换行都兼容。
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false))
        {
            NewLine = "\r",
        };

        writer.WriteLine("============ Wafer Information() ===========");
        writer.WriteLine($"DEVICE:{data.DeviceId}");
        writer.WriteLine($"LOT NO:{data.LotId}");
        writer.WriteLine($"WAFER NO:{data.SubstrateId}");
        writer.WriteLine("Flat Dir:Bottom");
        writer.WriteLine($"ROWCT:{rows.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"COLCT:{cols.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine("Step pitch X:");
        writer.WriteLine("Step pitch Y:");
        writer.WriteLine("ARRAY X:");
        writer.WriteLine("ARRAY Y:");
        if (data.StepSizeX > 0)
            writer.WriteLine($"XDIES:{FormatMicron(data.StepSizeX)}");
        if (data.StepSizeY > 0)
            writer.WriteLine($"YDIES:{FormatMicron(data.StepSizeY)}");
        writer.WriteLine($"GDPW:{data.TotalDies.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"PASS DIE:{passCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"FAIL DIE:{failCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine(data.Yield is { } yield
            ? $"YIELD:{yield.ToString("0.##", CultureInfo.InvariantCulture)} %"
            : "YIELD:");
        writer.WriteLine($"Wafer Size:");

        // BinN 计数：按 Pass → Fail → 其余类别 → 码值排序逐个声明，与读回端的推断规则兼容。
        var binIndex = 1;
        foreach (var bin in ExportGridSupport.OrderedBins(data))
        {
            if (bin.BinCode.Length == 0 || bin.BinCode == WaferMapExportData.EmptyBinCode) continue;
            writer.WriteLine(
                $"Bin{binIndex}:{countOf.GetValueOrDefault(bin.BinCode).ToString(CultureInfo.InvariantCulture)}");
            binIndex++;
        }

        // 网格：逐行等宽，空位 '.'、die 用其 bin 对应的单字符标记。
        for (var r = 0; r < rows; r++)
        {
            var cells = new char[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null || die.BinCode.Length == 0
                    ? NonDieMark
                    : marks.TryGetValue(die.BinCode, out var mark) ? mark : NonDieMark;
            }
            writer.WriteLine(new string(cells));
        }
    }

    /// <summary>分配一个未占用且不与空位标记冲突的单字符标记。</summary>
    private static char AllocateMark(HashSet<char> used, ref int next)
    {
        for (var attempt = 0; attempt < 4096; attempt++)
        {
            var candidate = ExportGridSupport.SingleCharMark(next++);
            if (candidate == NonDieMark) continue;
            if (used.Add(candidate)) return candidate;
        }
        throw new InvalidOperationException("可用网格标记已耗尽，无法导出全部 bin");
    }

    /// <summary>die 尺寸按 µm 输出，去除多余小数（与源文件的整数写法兼容）。</summary>
    private static string FormatMicron(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
