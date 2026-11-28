using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace LuminaControl.Remote;

internal static class QrSvgHelper
{
    public static string BuildPngDataUrl(string content, int pixelsPerModule = 8)
    {
        using var gen = new QRCodeGenerator();
        using QRCodeData data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        byte[] png = qr.GetGraphic(pixelsPerModule, [0x12, 0x13, 0x18], [0xFF, 0xFF, 0xFF], drawQuietZones: true);
        return $"data:image/png;base64,{Convert.ToBase64String(png)}";
    }

    public static BitmapSource RenderWpfBitmap(string content, int scale = 6)
    {
        using var gen = new QRCodeGenerator();
        using QRCodeData data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        int size = data.ModuleMatrix.Count;
        int pxSize = size * scale;

        byte[] pixels = new byte[pxSize * pxSize];
        for (int y = 0; y < size; y++)
        {
            var row = data.ModuleMatrix[y];
            for (int x = 0; x < size; x++)
            {
                byte color = row[x] ? (byte)0x12 : (byte)0xFF;
                for (int sy = 0; sy < scale; sy++)
                {
                    int rowOffset = (y * scale + sy) * pxSize + x * scale;
                    for (int sx = 0; sx < scale; sx++)
                    {
                        pixels[rowOffset + sx] = color;
                    }
                }
            }
        }

        var bmp = BitmapSource.Create(pxSize, pxSize, 96, 96, PixelFormats.Gray8, null, pixels, pxSize);
        bmp.Freeze();
        return bmp;
    }
}
