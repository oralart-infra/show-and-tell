using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.WIC;

namespace ShowAndTell;

/// Shrinks a bitmap with Windows Imaging Component's high-quality cubic filter, which keeps text crisper than WPF's
/// own scaling, so a screenshot that has to be shown smaller than its real size stays readable.
static class SharpShrink
{
    private static readonly Lazy<IWICImagingFactory> Factory = new(() => new IWICImagingFactory());

    public static unsafe BitmapSource Shrink(BitmapSource source, int width, int height)
    {
        var converted = source.Format == PixelFormats.Pbgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        var shrunkStride = width * 4;
        var shrunk = new byte[shrunkStride * height];
        fixed (byte* input = pixels)
        fixed (byte* output = shrunk)
        {
            using var bitmap = Factory.Value.CreateBitmapFromMemory((uint)source.PixelWidth, (uint)source.PixelHeight,
                Vortice.WIC.PixelFormat.Format32bppPBGRA, (uint)stride, (uint)pixels.Length, input);
            using var scaler = Factory.Value.CreateBitmapScaler();
            scaler.Initialize(bitmap, (uint)width, (uint)height, BitmapInterpolationMode.HighQualityCubic);
            scaler.CopyPixels((uint)shrunkStride, (uint)shrunk.Length, (nint)output);
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, shrunk, shrunkStride);
        image.Freeze();
        return image;
    }
}
