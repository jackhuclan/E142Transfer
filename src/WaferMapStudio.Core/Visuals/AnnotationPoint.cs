namespace WaferMapStudio.Core.Visuals;

/// <summary>
/// 标注几何用的轻量坐标点（无 WPF 依赖，Core 可单测）。
/// 语义与 System.Windows.Point 一致，单独定义是为了让几何算法留在 Core 而不引用 UI 类型。
/// </summary>
public readonly record struct AnnotationPoint(double X, double Y);
