using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GsvTrainer.Services;

/// <summary>把主界面离屏渲染成 PNG，用于在不打扰用户桌面的前提下检查配色与排版。</summary>
/// <remarks>用 <c>GSVTrainer.exe --screenshot 输出.png</c> 运行。</remarks>
public static class UiSnapshot
{
    /// <summary>把窗口内容区渲染到图片。</summary>
    /// <param name="window">已经完成布局的窗口。</param>
    /// <param name="outputPath">PNG 输出路径。</param>
    /// <returns>成功写出时为 <see langword="true"/>。</returns>
    public static bool Capture(Window window, string outputPath)
    {
        if (window.Content is not FrameworkElement root)
        {
            Report(outputPath, $"Content 不是 FrameworkElement：{window.Content?.GetType().Name ?? "null"}");
            return false;
        }

        return CaptureElement(root, outputPath, window);
    }

    /// <summary>渲染任意已排布的元素；用于窗口之外的 Popup 内容。</summary>
    /// <param name="element">要渲染的元素。</param>
    /// <param name="outputPath">PNG 输出路径。</param>
    /// <param name="context">诊断信息里附带的窗口，可为空。</param>
    /// <returns>成功写出时为 <see langword="true"/>。</returns>
    public static bool CaptureElement(FrameworkElement element, string outputPath, Window? context = null)
    {
        element.UpdateLayout();

        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        if (width <= 0 || height <= 0)
        {
            var windowInfo = context is null
                ? string.Empty
                : $" window={context.ActualWidth}x{context.ActualHeight} IsVisible={context.IsVisible}";
            Report(outputPath, $"内容尺寸为 0：{element.GetType().Name}={element.ActualWidth}x{element.ActualHeight}{windowInfo}");
            return false;
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(outputPath);
        encoder.Save(stream);
        return true;
    }

    private static void Report(string outputPath, string message)
    {
        try
        {
            File.WriteAllText(outputPath + ".error.txt", message);
        }
        catch (IOException)
        {
        }
    }
}
