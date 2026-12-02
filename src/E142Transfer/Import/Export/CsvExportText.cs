namespace E142Transfer.Import.Export;

/// <summary>CSV 字段转义：bin 码/说明含逗号、引号、换行时不破坏列结构。</summary>
internal static class CsvExportText
{
    public static string Field(string? value)
    {
        var text = value ?? string.Empty;
        return text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}
