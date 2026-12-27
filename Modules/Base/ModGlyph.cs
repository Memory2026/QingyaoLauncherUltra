using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// PCL 素材包（lucide 图标）里的线条图标，直接照 SVG 的 path 数据用，
/// 坐标是 24×24 的 viewBox，靠 Viewbox 缩放到实际尺寸，保证和参考图一致。
/// </summary>
public static class ModGlyph
{
    /// <summary>下载（圆按钮里那个箭头落到托盘上）。</summary>
    public const string Download =
        "M12 15V3 M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5";

    /// <summary>圆圈勾（成功通知）。</summary>
    public const string CheckCircle =
        "M2 12A10 10 0 0 1 22 12A10 10 0 0 1 2 12 M9 12l2 2 4-4";

    /// <summary>三角感叹号（失败/警告通知）。</summary>
    public const string AlertTriangle =
        "M21.73 18L13.73 4a2 2 0 0 0-3.48 0L2.27 18A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3 M12 9v4 M12 17h.01";

    /// <summary>圆圈 i（普通通知）。</summary>
    public const string InfoCircle =
        "M2 12A10 10 0 0 1 22 12A10 10 0 0 1 2 12 M12 16v-4 M12 8h.01";

    /// <summary>关闭 ×。</summary>
    public const string Close = "M18 6L6 18 M6 6l12 12";

    /// <summary>加载中的转圈。</summary>
    public const string Loader =
        "M12 2v4 M16.2 7.8l2.9-2.9 M18 12h4 M16.2 16.2l2.9 2.9 M12 18v4 M4.9 19.1l2.9-2.9 M2 12h4 M4.9 4.9l2.9 2.9";

    /// <summary>把一个 24×24 的线条图标画到指定尺寸。</summary>
    public static Control Icon(string data, double size, IBrush stroke, double thickness = 2)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
            Width = 24,
            Height = 24,
        };
        // 图标本身是 24 的坐标，先放进同尺寸画布，再整体缩放，线宽不会跟着变形
        var canvas = new Canvas { Width = 24, Height = 24, Children = { path } };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
