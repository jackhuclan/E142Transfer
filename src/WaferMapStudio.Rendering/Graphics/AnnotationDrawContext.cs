using System.Windows;
using System.Windows.Media;

namespace WaferMapStudio.Rendering.Graphics;

/// <summary>
/// 标注自绘上下文：对齐参考项目 GraphicsView.Rendering.GraphicsDrawContext。
///
/// 参考实现提供「世界↔设备」矩阵换算，因宿主已把缩放交给 WPF RenderTransform，
/// 这里简化为 <see cref="ForScale"/> 语义：绘制坐标即内容（世界）坐标，
/// 仅用 <see cref="Length"/> 把屏幕像素换算成世界长度，
/// 使线宽与手柄在放大后仍保持屏幕尺寸恒定。
/// </summary>
public sealed class AnnotationDrawContext
{
    /// <summary>缩放下限，避免除零。</summary>
    private const double MinScale = 0.000001;

    private AnnotationDrawContext(double scale) => Scale = scale > MinScale ? scale : MinScale;

    /// <summary>当前视图缩放比（设备像素 / 内容单位）。</summary>
    public double Scale { get; }

    /// <summary>把屏幕像素长度换算成内容单位长度。</summary>
    public double Length(double devicePixels) => devicePixels / Scale;

    /// <summary>构造「仅缩放」上下文（宿主已用 RenderTransform 承担平移）。</summary>
    public static AnnotationDrawContext ForScale(double scale) => new(scale);

    /// <summary>冻结画笔，冻结后可安全共享、不参与命中/布局开销。</summary>
    public static Brush FreezeBrush(Brush brush)
    {
        if (brush.IsFrozen)
        {
            return brush;
        }

        if (!brush.CanFreeze)
        {
            return brush;
        }

        var clone = brush.Clone();
        clone.Freeze();
        return clone;
    }

    /// <summary>按屏幕像素线宽构造已冻结的画笔（虚线可选）。</summary>
    public static Pen CreatePen(Brush brush, AnnotationDrawContext ctx,
        double deviceThickness = 2, bool dashed = false)
    {
        var pen = new Pen(FreezeBrush(brush), ctx.Length(deviceThickness));
        if (dashed)
        {
            pen.DashStyle = new DashStyle([4, 2], 0);
        }

        pen.Freeze();
        return pen;
    }
}
