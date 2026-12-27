using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Qingyao;

/// <summary>
/// 版本与加载器图标：资源在 Resources/Icons/*.png（AvaloniaResource），
/// 这些图是从参考图中的 3D 方块/加载器标志上直接抠出来的，渲染时只做等比缩放。
/// </summary>
public static class ModIcons
{
    private static readonly Dictionary<string, Bitmap?> Cache = new();

    public static Bitmap? Load(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        Bitmap? bitmap = null;
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://Qingyao/Resources/Icons/{name}.png"));
            bitmap = new Bitmap(stream);
        }
        catch
        {
            bitmap = null;
        }
        Cache[name] = bitmap;
        return bitmap;
    }

    /// <summary>
    /// 版本类型 → 方块图标（全部取自 PCL 素材）：正式版草方块，测试/预览版命令方块，
    /// 远古版原石，愚人节版金块。
    /// </summary>
    public static string BlockFor(string type) => type switch
    {
        "release" => "block_grass",
        "snapshot" => "block_command",
        "old_beta" or "old_alpha" => "block_cobble",
        _ => "block_gold",
    };

    /// <summary>版本列表行的小图：正式版直接用 PCL 素材里的草方块按 32px 出图，避免大图缩小时糊成一团。</summary>
    public static string BlockSmallFor(string type) => type == "release" ? "block_grass_px32" : BlockFor(type);

    /// <summary>详情页顶部大图：正式版用 4 倍最近邻草方块，放大后仍是硬边像素。</summary>
    public static string BlockHeroFor(string type) => type == "release" ? "block_grass_hero" : BlockFor(type);

    /// <summary>加载器种类 → 图标（原版草方块 / Forge 铁砧 / NeoForge 狐狸 / Fabric 针线 / OptiFine 砖块）。</summary>
    public static string LoaderFor(string kind) => kind switch
    {
        "forge" => "loader_forge_px32",
        "neoforge" => "loader_neo_px32",
        "fabric" => "loader_fabric_px32",
        "optifine" => "loader_optifine_px32",
        _ => "loader_none_px32",
    };

    /// <summary>展开列表里用的小图标（20px 定版尺寸，避免大图缩到一行高时糊成一团）。</summary>
    public static string LoaderSmallFor(string kind) => kind switch
    {
        "forge" => "loader_forge_px16",
        "neoforge" => "loader_neo_px16",
        "fabric" => "loader_fabric_px16",
        "optifine" => "loader_optifine_px16",
        _ => "loader_none_px16",
    };

    /// <summary>大图版加载器图标（128px 原图，详情页/实例设置头部用）。</summary>
    public static string LoaderHeroFor(string kind) => kind switch
    {
        "forge" => "loader_forge",
        "neoforge" => "loader_neo",
        "fabric" => "loader_fabric",
        "optifine" => "loader_optifine",
        _ => "loader_none",
    };

    /// <summary>
    /// 实例/版本行图标：装了加载器就用加载器标志（Fabric 针线 / Forge 铁砧 / NeoForge 狐狸 / OptiFine），
    /// 纯原版才用版本类型方块。实例选择、下载页、实例设置全部走这里，同一个实例在各处图标才一致。
    /// </summary>
    public static string InstanceFor(string? loader, string type) =>
        string.IsNullOrWhiteSpace(loader) || loader == "none"
            ? BlockSmallFor(type)
            : LoaderFor(loader!);

    /// <summary>大图版实例图标（详情页头部 / 实例设置头部），跟行内图标同一套映射。</summary>
    public static string InstanceHeroFor(string? loader, string type) =>
        string.IsNullOrWhiteSpace(loader) || loader == "none"
            ? BlockHeroFor(type)
            : LoaderHeroFor(loader!);

    /// <summary>
    /// 资源版本行首图标：直接取 PCL 素材 ReleaseTypes 目录的正式版 R / 测试版 B / 早期版 A 标记，
    /// 按 Modrinth 的 version_type 映射。
    /// </summary>
    public static string ReleaseTypeFor(string type) => type switch
    {
        "beta" => "release_type_beta",
        "alpha" => "release_type_alpha",
        _ => "release_type_release",
    };

    /// <summary>生成一枚按高度等比缩放的图标控件；图缺失时退化成空占位，不影响布局。</summary>
    public static Avalonia.Controls.Control Make(string name, double size, bool crisp = false)
    {
        var image = Load(name);
        var view = new Avalonia.Controls.Image
        {
            Width = size,
            Height = size,
            Stretch = Avalonia.Media.Stretch.Uniform,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Source = image,
        };
        // 小图标按目标尺寸出图，用最近邻放大保持像素边缘清晰，不再被插值糊掉
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(
            view,
            crisp ? Avalonia.Media.Imaging.BitmapInterpolationMode.None
                  : Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        return new Avalonia.Controls.Border
        {
            Width = size,
            Height = size,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = view,
        };
    }
}
