namespace WaferMap.Mega;

/// <summary>
/// 轻量二维整数坐标，等价替代参考项目 <c>Die.Coordinate</c> 使用的
/// <c>System.Drawing.Point</c>（避免在跨平台库中引入 System.Drawing 依赖）。
/// <para>语义与参考项目保持一致：<c>X</c> 表示行、<c>Y</c> 表示列，1 基。</para>
/// </summary>
public readonly record struct MegaPoint(int X, int Y);

/// <summary>
/// Die 位置基类。字段与参考项目 <c>Mega.Blade.Core.Models.Die</c> 对齐，
/// 转换时只需填充 <see cref="DieCode"/>、<see cref="DieLevel"/>、<see cref="DieType"/>、
/// <see cref="Coordinate"/>；其余字段保留默认值（本模块不涉及平台坐标 / 视场等设备信息）。
/// </summary>
public class Die
{
    /// <summary>DieCode。</summary>
    public string DieCode { get; set; } = string.Empty;

    /// <summary>Die 层级。</summary>
    public int DieLevel { get; set; }

    /// <summary>Die 类型。</summary>
    public DieType DieType { get; set; } = DieType.GoodDie;

    /// <summary>
    /// 行列坐标。
    /// <para>X → 行（1 基）</para>
    /// <para>Y → 列（1 基）</para>
    /// </summary>
    public MegaPoint Coordinate { get; set; }

    public override string ToString() => $"{Coordinate.X}-{Coordinate.Y}";
}
