using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 界面用的一套细线图标（24×24 视框、描边不填充），风格跟启动器现有的黑白线条一致。
/// 设置 / 工具左侧二级导航、卡片标题都用这里，避免为每个图标塞一张位图。
/// </summary>
public static class QaIcon
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        // 启动：播放三角 + 外框
        ["play"] = "M7 4.8 L19 12 L7 19.2 Z",
        // Java：咖啡杯
        ["java"] = "M5 9 H17 V14 A6 6 0 0 1 5 14 Z M17 10 H19 A2 2 0 0 1 19 14 H17 M4 20 H18",
        // 管理：三根滑杆
        ["sliders"] = "M4 7 H20 M4 12 H20 M4 17 H20 M9 7 V4.5 M9 7 V9.5 M15 12 V9.5 M15 12 V14.5 M8 17 V14.5 M8 17 V19.5",
        // 联机：两个头像
        ["users"] = "M9 11 A3.2 3.2 0 1 0 9 4.6 A3.2 3.2 0 0 0 9 11 Z M3 20 C3 16.4 5.7 14.4 9 14.4 C12.3 14.4 15 16.4 15 20 M16.4 5.2 A3 3 0 0 1 16.4 10.8 M17.4 14.6 C19.6 15.4 21 17.4 21 20",
        // 个性化：调色板
        ["palette"] = "M12 3.4 A8.6 8.6 0 1 0 12 20.6 C13.6 20.6 14.2 19.4 13.4 18.3 C12.5 17.1 13.2 15.6 14.7 15.6 H16.6 A4 4 0 0 0 20.6 11.6 C20.6 6.8 16.7 3.4 12 3.4 Z M8 9.4 A1 1 0 1 0 8 9.3 M12 7.4 A1 1 0 1 0 12 7.3 M16 9.4 A1 1 0 1 0 16 9.3",
        // 语言：地球
        ["globe"] = "M12 3.4 A8.6 8.6 0 1 0 12 20.6 A8.6 8.6 0 1 0 12 3.4 Z M3.6 12 H20.4 M12 3.4 C15 6.4 15 17.6 12 20.6 M12 3.4 C9 6.4 9 17.6 12 20.6",
        // 杂项：省略号
        ["dots"] = "M6 12 A1.2 1.2 0 1 0 6 11.9 M12 12 A1.2 1.2 0 1 0 12 11.9 M18 12 A1.2 1.2 0 1 0 18 11.9",
        // 软件信息：圆 + i
        ["info"] = "M12 3.6 A8.4 8.4 0 1 0 12 20.4 A8.4 8.4 0 1 0 12 3.6 Z M12 11 V16.4 M12 7.6 V8",
        // 软件更新：环形箭头
        ["refresh"] = "M20 12 A8 8 0 1 1 12 4 M20 4.6 V9 H15.6",
        // 反馈：对话气泡
        ["message"] = "M4 6.4 A2 2 0 0 1 6 4.4 H18 A2 2 0 0 1 20 6.4 V15 A2 2 0 0 1 18 17 H10.6 L6 20.4 V17 H6 A2 2 0 0 1 4 15 Z",
        // 查看日志：文档 + 横线
        ["logs"] = "M6.5 3.6 H14 L18 7.6 V19 A1.6 1.6 0 0 1 16.4 20.6 H6.5 A1.6 1.6 0 0 1 4.9 19 V5.2 A1.6 1.6 0 0 1 6.5 3.6 Z M14 3.6 V7.6 H18 M8 12 H15 M8 15.4 H15",
        // 大厅：房子
        ["home"] = "M4 11 L12 4 L20 11 M6.4 9.4 V19.4 H17.6 V9.4 M10.4 19.4 V14.6 H13.6 V19.4",
        // 百宝箱：盒子
        ["box"] = "M4 8 L12 4 L20 8 V16 L12 20 L4 16 Z M4 8 L12 12 L20 8 M12 12 V20",
        // 资源页：放大镜
        ["search"] = "M10.4 3.8 A6.6 6.6 0 1 0 10.4 17 A6.6 6.6 0 1 0 10.4 3.8 Z M15.2 15.2 L20.6 20.6",
        // 排序：上下箭头
        ["sort"] = "M8 4.6 V19.4 M8 19.4 L5 16.4 M16 19.4 V4.6 M16 4.6 L19 7.6",
        // 资源包：包裹
        ["package"] = "M12 3.4 L20 7.6 V16.4 L12 20.6 L4 16.4 V7.6 Z M4 7.6 L12 11.8 L20 7.6 M12 11.8 V20.6 M8 5.5 L16 9.7",
        // 光影包：太阳
        ["sun"] = "M12 7.6 A4.4 4.4 0 1 0 12 16.4 A4.4 4.4 0 1 0 12 7.6 Z M12 2.6 V4.6 M12 19.4 V21.4 M2.6 12 H4.6 M19.4 12 H21.4 M5.4 5.4 L6.8 6.8 M17.2 17.2 L18.6 18.6 M18.6 5.4 L17.2 6.8 M6.8 17.2 L5.4 18.6",
        // 投影原图：文件夹
        ["folder"] = "M3.6 7.6 A1.8 1.8 0 0 1 5.4 5.8 H9.2 L11.2 8.2 H18.6 A1.8 1.8 0 0 1 20.4 10 V17.4 A1.8 1.8 0 0 1 18.6 19.2 H5.4 A1.8 1.8 0 0 1 3.6 17.4 Z",
        // 服务器：两台机箱
        ["server"] = "M4.6 4.8 H19.4 V10.4 H4.6 Z M4.6 13.6 H19.4 V19.2 H4.6 Z M7.2 7.6 V7.7 M7.2 16.4 V16.5",
        // 电源：开关（启用/禁用）
        ["power"] = "M12 3.8 V11.2 M7.6 6.6 A6.8 6.8 0 1 0 16.4 6.6",
        // 删除
        ["trash"] = "M5.6 7.2 H18.4 M9.6 7.2 V4.8 H14.4 V7.2 M7.4 7.2 L8.2 19.4 A1.4 1.4 0 0 0 9.6 20.6 H14.4 A1.4 1.4 0 0 0 15.8 19.4 L16.6 7.2",
        // 下载
        ["download"] = "M12 4 V14.8 M12 14.8 L8 10.8 M12 14.8 L16 10.8 M5 18.8 H19",
        // 折叠箭头：V 形，收起时转 0°、展开转 180°
        ["chevron"] = "M7 9.6 L12 14.6 L17 9.6",
        // 附加：齿轮
        ["gear"] = "M12 15 A3 3 0 1 0 12 9 A3 3 0 0 0 12 15 Z M19.4 13.6 L21 14.4 L20 17 L18.2 16.8 M17 19 L17.8 20.6 L15.2 21.4 L14.4 19.6 M9.6 19.6 L8.8 21.4 L6.2 20.6 L7 19 M5.8 16.8 L4 17 L3 14.4 L4.6 13.6 M4.6 10.4 L3 9.6 L4 7 L5.8 7.2 M7 5 L6.2 3.4 L8.8 2.6 L9.6 4.4 M14.4 4.4 L15.2 2.6 L17.8 3.4 L17 5 M18.2 7.2 L20 7 L21 9.6 L19.4 10.4",
    };

    public static Geometry Geometry(string key)
    {
        var data = Paths.TryGetValue(key, out var d) ? d : Paths["dots"];
        return Avalonia.Media.Geometry.Parse(data);
    }

    /// <summary>造一个 24 视框、按 size 缩放的线条图标。</summary>
    public static Viewbox Make(string key, double size, IBrush stroke, double thickness = 1.6)
    {
        var path = new Path
        {
            Data = Geometry(key),
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Fill = null,
            Stretch = Stretch.None,
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } },
        };
    }
}
