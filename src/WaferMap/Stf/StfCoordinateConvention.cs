namespace WaferMap.Stf;

/// <summary>
/// STDF PRR 的 X_COORD / Y_COORD 到中性模型 (X=列, Y=行) 的轴约定。
///
/// STDF V4 规范把这两个字段定义为"以 die 为单位的晶圆坐标"，但不同探针台/测试程序的
/// 落盘口径并不统一：本仓库样本（以及既有 Analysis_STDFDATFile）把 X_COORD 写行号、
/// Y_COORD 写列号，调用方直接 <c>Point(X_COORD, Y_COORD)</c>；另一类程序按字面把
/// X_COORD 当列、Y_COORD 当行。两种口径必须显式选择，不能静默猜测。
/// </summary>
public enum StfCoordinateConvention
{
    /// <summary>
    /// X_COORD = 行、Y_COORD = 列（1 基）。本仓库样本与既有 STDF 解析入口的默认口径。
    /// 中性模型落点：X = Y_COORD - 最小值，Y = X_COORD - 最小值。
    /// </summary>
    RowFirst = 0,

    /// <summary>
    /// X_COORD = 列、Y_COORD = 行（1 基）。按 STDF 字段名直译的口径。
    /// 中性模型落点：X = X_COORD - 最小值，Y = Y_COORD - 最小值。
    /// </summary>
    ColumnFirst = 1,
}
