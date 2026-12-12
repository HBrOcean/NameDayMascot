using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace NameDayMascot.Services;

/// <summary>统一从输出目录的 Assets/icons 读取窗口/托盘图标。</summary>
public static class AppIcons
{
    public static string IconDir => Path.Combine(AppContext.BaseDirectory, "Assets", "icons");

    /// <summary>加载指定图标文件（png/ico），失败返回 null 而不是抛异常。</summary>
    public static WindowIcon? Load(string fileName)
    {
        try
        {
            var path = Path.Combine(IconDir, fileName);
            if (File.Exists(path)) return new WindowIcon(path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Icon] {fileName} 加载失败: {ex.Message}");
        }
        return null;
    }

    /// <summary>加载界面里直接显示的位图（如设置面板左上角的应用图标）。</summary>
    public static Bitmap? LoadBitmap(string fileName)
    {
        try
        {
            var path = Path.Combine(IconDir, fileName);
            if (File.Exists(path))
            {
                using var fs = File.OpenRead(path);
                return new Bitmap(fs);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Icon] {fileName} 位图加载失败: {ex.Message}");
        }
        return null;
    }
}
