using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPano.Tests;

public class FrameRegistrarTests
{
    [Theory]
    [InlineData(65, 0)]
    [InlineData(145, 0)]
    [InlineData(0, -48)]
    [InlineData(52, -37)]
    public void Register_ReportsTwoDimensionalTranslation(int shiftX, int shiftY)
    {
        var registrar = new FrameRegistrar();
        var previous = CreateTexture(360, 280, 412);
        var current = Translate(previous, shiftX, shiftY);

        var result = registrar.Register(previous, current);

        Assert.True(result.IsAccepted, result.RejectionReason);
        Assert.InRange(result.MovementX, -shiftX - 2.5, -shiftX + 2.5);
        Assert.InRange(result.MovementY, -shiftY - 2.5, -shiftY + 2.5);
    }

    [Fact]
    public void Register_ReportsNoMovementForAnUnchangedFrame()
    {
        var frame = CreateTexture(360, 280, 824);

        var result = new FrameRegistrar().Register(frame, frame);

        Assert.True(result.IsAccepted, result.RejectionReason);
        Assert.Equal(0, result.MovementX);
        Assert.Equal(0, result.MovementY);
    }

    [Fact]
    public void Register_IgnoresTinyMovementLikelyCausedByScreenNoise()
    {
        var previous = CreateTexture(360, 280, 951);
        var current = Translate(previous, 1, 0);

        var result = new FrameRegistrar().Register(previous, current);

        Assert.True(result.IsAccepted, result.RejectionReason);
        Assert.Equal(0, result.MovementX);
        Assert.Equal(0, result.MovementY);
    }

    [Fact]
    public void Register_RejectsFramesWithoutStableVisualDetail()
    {
        var flatPixels = Enumerable.Repeat((byte)255, 360 * 280 * 4).ToArray();
        var flatFrame = BitmapSource.Create(360, 280, 96, 96, PixelFormats.Bgra32, null, flatPixels, 360 * 4);

        var result = new FrameRegistrar().Register(flatFrame, flatFrame);

        Assert.False(result.IsAccepted);
        Assert.NotNull(result.RejectionReason);
    }

    [Fact]
    public void Register_RejectsMovementBeyondUnambiguousOverlap()
    {
        var previous = CreateTexture(360, 280, 121);
        var current = Translate(previous, 190, 0);

        var result = new FrameRegistrar().Register(previous, current);

        Assert.False(result.IsAccepted);
        Assert.NotNull(result.RejectionReason);
    }

    [Fact]
    public void PanoramaBuilder_ExpandsInTwoDimensionsAndKeepsEarlierOverlapPixels()
    {
        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateSolidFrame(8, 8, 30));
        Assert.True(builder.AddFrame(CreateSolidFrame(8, 8, 180), -3, 4));

        var panorama = builder.Build();
        var pixels = new byte[panorama.PixelWidth * panorama.PixelHeight * 4];
        panorama.CopyPixels(pixels, panorama.PixelWidth * 4, 0);

        Assert.Equal(11, panorama.PixelWidth);
        Assert.Equal(12, panorama.PixelHeight);
        Assert.Equal((byte)30, pixels[3 * 4]);
        Assert.Equal((byte)180, pixels[(10 * panorama.PixelWidth + 4) * 4]);
    }

    [Fact]
    public void PanoramaBuilder_KeepsOverlappingTextPixelsSharpInsteadOfBlendingThem()
    {
        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateSolidFrame(8, 8, 0));
        builder.AddFrame(CreateSolidFrame(8, 8, 200), 0, 3);

        var panorama = builder.Build();
        var pixels = new byte[panorama.PixelWidth * panorama.PixelHeight * 4];
        panorama.CopyPixels(pixels, panorama.PixelWidth * 4, 0);

        Assert.Equal((byte)0, pixels[(3 * panorama.PixelWidth) * 4]);
        Assert.Equal((byte)0, pixels[(6 * panorama.PixelWidth) * 4]);
        Assert.Equal((byte)200, pixels[(9 * panorama.PixelWidth) * 4]);
    }

    [Fact]
    public void PanoramaBuilder_AccumulatesSubpixelMovementBeforePlacingAFrame()
    {
        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateSolidFrame(8, 8, 30));

        Assert.False(builder.AddFrame(CreateSolidFrame(8, 8, 180), 0.4, 0));
        Assert.True(builder.AddFrame(CreateSolidFrame(8, 8, 180), 0.4, 0));
        Assert.Equal(2, builder.FrameCount);
        Assert.Equal(9, builder.Build().PixelWidth);
    }

    private static BitmapSource CreateSolidFrame(int width, int height, byte value)
    {
        var pixels = new byte[width * height * 4];
        for (var channel = 0; channel < pixels.Length; channel += 4)
        {
            pixels[channel] = value;
            pixels[channel + 1] = value;
            pixels[channel + 2] = value;
            pixels[channel + 3] = 255;
        }

        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static BitmapSource CreateTexture(int width, int height, int seed)
    {
        var pixels = new byte[width * height * 4];
        new Random(seed).NextBytes(pixels);
        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
        {
            pixels[alpha] = 255;
        }

        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static BitmapSource Translate(BitmapSource source, int shiftX, int shiftY)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var input = new byte[width * height * 4];
        var output = new byte[input.Length];
        source.CopyPixels(input, width * 4, 0);

        for (var y = 0; y < height; y++)
        {
            var sourceY = (y - shiftY + height) % height;
            for (var x = 0; x < width; x++)
            {
                var sourceX = (x - shiftX + width) % width;
                Buffer.BlockCopy(input, (sourceY * width + sourceX) * 4,
                    output, (y * width + x) * 4, 4);
            }
        }

        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, output, width * 4);
    }
}
