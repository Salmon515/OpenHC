using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ZXing;
using ZXing.QrCode;

namespace OpenHC.Desktop.Wireless;

/// <summary>把配对字符串画成二维码（ZXing 生成矩阵，XAML Canvas 画方块）。</summary>
internal static class QrCodeImage
{
    public static void Draw(Canvas canvas, string text)
    {
        canvas.Children.Clear();
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = 4,
            [EncodeHintType.CHARACTER_SET] = "UTF-8",
        };
        var matrix = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0, hints);
        var scale = Math.Floor(Math.Min(canvas.Width / matrix.Width, canvas.Height / matrix.Height));
        var left = Math.Floor((canvas.Width - matrix.Width * scale) / 2);
        var top = Math.Floor((canvas.Height - matrix.Height * scale) / 2);
        var black = new SolidColorBrush(Colors.Black);
        for (var y = 0; y < matrix.Height; y++)
        {
            for (var x = 0; x < matrix.Width; x++)
            {
                if (!matrix[x, y]) continue;
                var cell = new Rectangle
                {
                    Width = scale,
                    Height = scale,
                    Fill = black,
                };
                Canvas.SetLeft(cell, left + x * scale);
                Canvas.SetTop(cell, top + y * scale);
                canvas.Children.Add(cell);
            }
        }
    }
}
