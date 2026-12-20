using System.Windows.Media;
using System.Windows.Media.Imaging;
using SlideColours.Services;

namespace SlideColours.Tests;

public class ColorExtractorTests
{
    [Fact]
    public void Extract_FindsASaturatedRedField()
    {
        byte[] png = SolidPng(Colors.Red);
        var colour = ColorExtractor.Extract(png);

        Assert.NotNull(colour);
        Assert.True(colour.Value.R > 200);
        Assert.True(colour.Value.G < 40);
        Assert.True(colour.Value.B < 40);
    }

    [Fact]
    public void Extract_ReturnsNullForAWhiteSlide()
    {
        Assert.Null(ColorExtractor.Extract(SolidPng(Colors.White)));
    }

    [Fact]
    public void ShapeForLighting_CanForceFullValue()
    {
        var shaped = ColorExtractor.ShapeForLighting(Color.FromRgb(80, 20, 20), 0, fullBrightness: true);
        ColorExtractor.RgbToHsv(shaped.R, shaped.G, shaped.B, out _, out _, out double value);
        Assert.True(value > 0.98);
    }

    private static byte[] SolidPng(Color colour)
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = colour.B;
            pixels[i + 1] = colour.G;
            pixels[i + 2] = colour.R;
            pixels[i + 3] = 255;
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
