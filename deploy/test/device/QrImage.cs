#:package ZXing.Net@0.16.9
#:package SkiaSharp@3.119.2
#:package SkiaSharp.NativeAssets.macOS@3.119.2
#:package SkiaSharp.NativeAssets.Linux.NoDependencies@3.119.2
#:property PublishAot=false
// XD01-662: writes a QR code of a text as a PNG, for the emulator's back camera (scripts/maui-device-e2e.sh camera-qr):
// a 4:3 white page with the code centered in its left 9/16 — the part the emulated back camera keeps for its 960 × 1280
// portrait still (it scales the image to cover a 4:3 frame, then takes that frame's left 720 of 1280 columns).
//   dotnet run deploy/test/device/QrImage.cs -- <text> <out.png>
using System.Runtime.InteropServices;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace GeoAssets.Test.Device;

internal static class QrImage
{
    private const int PageWidth = 1600;
    private const int PageHeight = 1200;
    private const int KeptWidth = PageWidth * 9 / 16;
    private const int CodeSize = 600;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 2)
        {
            await Console.Error.WriteLineAsync("usage: dotnet run deploy/test/device/QrImage.cs -- <text> <out.png>").ConfigureAwait(false);
            return 2;
        }

        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = CodeSize, Height = CodeSize, Margin = 0 },
        };
        var pixels = writer.Write(args[0]);
        using var code = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(pixels.Pixels, 0, code.GetPixels(), pixels.Pixels.Length);

        using var surface = SKSurface.Create(new SKImageInfo(PageWidth, PageHeight));
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawBitmap(code, (KeptWidth - code.Width) / 2f, (PageHeight - code.Height) / 2f);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(args[1], png.ToArray()).ConfigureAwait(false);
        return 0;
    }
}
