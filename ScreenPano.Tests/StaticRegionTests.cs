using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPano.Tests;

public class StaticRegionTests
{
    [Fact]
    public void FrameRegistrar_RegistersMovementAccuratelyWithStaticSidebarsAndBars()
    {
        const int width = 400;
        const int height = 360;
        var worldCenter = CreateTexturedCanvas(180, 600, seed: 303);

        var frame0 = CreateWindowWithStaticChrome(
            width, height,
            mLeft: 110, mTop: 50, mRight: 290, mBottom: 310,
            worldCenter, scrollY: 0);
        var frame1 = CreateWindowWithStaticChrome(
            width, height,
            mLeft: 110, mTop: 50, mRight: 290, mBottom: 310,
            worldCenter, scrollY: 42);

        var result = new FrameRegistrar().Register(frame0, frame1);

        Assert.True(result.IsAccepted, result.RejectionReason);
        Assert.InRange(result.MovementX, -1, 1);
        Assert.InRange(result.MovementY, 41, 43);
    }

    [Fact]
    public void FrameRegistrar_RegistersMovementWithFloatingBottomPillOverlay()
    {
        const int width = 220;
        const int height = 320;
        var world = CreateTexturedCanvas(width, 600, seed: 707);

        var frame0 = CropAndStampPill(world, 0, width, height, 40, 265, 140, 30);
        var frame1 = CropAndStampPill(world, 36, width, height, 40, 265, 140, 30);

        var result = new FrameRegistrar().Register(frame0, frame1);

        Assert.True(result.IsAccepted, result.RejectionReason);
        Assert.InRange(result.MovementX, -1, 1);
        Assert.InRange(result.MovementY, 35, 37);
    }

    [Fact]
    public void FrameRegistrar_DoesNotReportFakeScrollForSmallStaticAnimation()
    {
        const int width = 280;
        const int height = 240;
        var basePixels = new byte[width * height * 4];
        var rng = new Random(19);
        rng.NextBytes(basePixels);
        for (var a = 3; a < basePixels.Length; a += 4) basePixels[a] = 255;

        var changedPixels = (byte[])basePixels.Clone();
        // Mutate a small 20x20 patch (like a blinking cursor or animated badge) without translating anything
        for (var y = 100; y < 120; y++)
        {
            for (var x = 120; x < 140; x++)
            {
                var idx = (y * width + x) * 4;
                changedPixels[idx] = 255;
                changedPixels[idx + 1] = 80;
                changedPixels[idx + 2] = 40;
            }
        }

        var f0 = CreateBitmap(width, height, basePixels);
        var f1 = CreateBitmap(width, height, changedPixels);

        var result = new FrameRegistrar().Register(f0, f1);

        Assert.True(!result.IsAccepted || (result.MovementX == 0 && result.MovementY == 0));
    }

    [Fact]
    public void PanoramaBuilder_OverwritesFloatingBottomPillInMiddleAndKeepsItOnceAtBottom()
    {
        const int width = 200;
        const int height = 260;
        var world = CreateDistinctRowsCanvas(width, 500);

        var builder = new PanoramaBuilder();
        // Frame 0: no pill yet (top of list)
        builder.AddInitialFrame(CropCanvas(world, 0, width, height));
        // Frames 1..3: floating pill at y=210..240 while scrolling down by 40 px each step
        Assert.True(builder.AddFrame(CropAndStampPill(world, 40, width, height, 40, 210, 120, 30), 0, 40));
        Assert.True(builder.AddFrame(CropAndStampPill(world, 80, width, height, 40, 210, 120, 30), 0, 40));
        Assert.True(builder.AddFrame(CropAndStampPill(world, 120, width, height, 40, 210, 120, 30), 0, 40));

        var panorama = builder.Build(StaticRegionMode.KeepStaticFrame);
        Assert.Equal(width, panorama.PixelWidth);
        Assert.Equal(height + 120, panorama.PixelHeight);

        var pixels = ReadPixels(panorama);
        // Where Frame 1 (210+40=250..280) and Frame 2 (210+80=290..320) had the red pill,
        // clean uncovered pixels from Frames 2 and 3 must have overwritten the red pill!
        Assert.False(IsRedPillPixel(pixels, width, 100, 265), "Middle pill from frame 1 should be overwritten.");
        Assert.False(IsRedPillPixel(pixels, width, 100, 305), "Middle pill from frame 2 should be overwritten.");
        // At the very bottom (210+120=330..360), the final frame's pill should appear once.
        Assert.True(IsRedPillPixel(pixels, width, 100, 345), "Bottom-most pill should remain once at the bottom.");
    }

    [Fact]
    public void PanoramaBuilder_KeepStaticFramePinsTopBottomAndNeverRepeatsSidebars()
    {
        const int width = 320;
        const int height = 260;
        const int mLeft = 70;
        const int mTop = 40;
        const int mRight = 250;
        const int mBottom = 220;
        var worldCenter = CreateTexturedCanvas(mRight - mLeft, 450, seed: 505);

        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 0));
        Assert.True(builder.AddFrame(
            CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 50), 0, 50));
        Assert.True(builder.AddFrame(
            CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 100), 0, 50));

        var panorama = builder.Build(StaticRegionMode.KeepStaticFrame);
        Assert.Equal(width, panorama.PixelWidth);
        Assert.Equal(height + 100, panorama.PixelHeight);

        var pixels = ReadPixels(panorama);
        // Top header (blue) at y=5 and inner stripe at y=20, x=160
        Assert.True(HasColor(pixels, width, 160, 5, b: 220, g: 120, r: 50), "Top header should stay at top.");
        Assert.True(HasColor(pixels, width, 160, 20, b: 245, g: 190, r: 120), "Top header inner stripe should stay at top.");
        // Bottom bar (green) ONLY in lowest section (y >= 320), NOT stamped in middle at y=240 or y=290
        Assert.False(HasColor(pixels, width, 160, 240, b: 80, g: 200, r: 60), "Bottom bar must not repeat at y=240.");
        Assert.False(HasColor(pixels, width, 160, 290, b: 80, g: 200, r: 60), "Bottom bar must not repeat at y=290.");
        Assert.True(HasColor(pixels, width, 160, 324, b: 80, g: 200, r: 60), "Bottom bar must appear at lowest section.");
        Assert.True(HasColor(pixels, width, 160, 340, b: 170, g: 240, r: 160), "Bottom input box must appear at lowest section.");

        // Left sidebar icon (yellow at x=25, y=75 in frame 0) should appear once at y=75, NOT repeated at y=125 or y=175
        Assert.True(HasColor(pixels, width, 25, 75, b: 40, g: 220, r: 240), "Left sidebar icon should appear once at top.");
        Assert.False(HasColor(pixels, width, 25, 125, b: 40, g: 220, r: 240), "Left sidebar icon must not repeat.");
        Assert.False(HasColor(pixels, width, 25, 175, b: 40, g: 220, r: 240), "Left sidebar icon must not repeat.");

        // Right sidebar avatar (cyan at x=285, y=85) should appear once, NOT repeated at y=135 or y=185
        Assert.True(HasColor(pixels, width, 285, 85, b: 230, g: 200, r: 60), "Right sidebar avatar should appear once.");
        Assert.False(HasColor(pixels, width, 285, 135, b: 230, g: 200, r: 60), "Right sidebar avatar must not repeat.");
        Assert.False(HasColor(pixels, width, 285, 185, b: 230, g: 200, r: 60), "Right sidebar avatar must not repeat.");
    }

    [Fact]
    public void PanoramaBuilder_MovingContentOnlyTrimsStaticSidesTopAndBottom()
    {
        const int width = 320;
        const int height = 260;
        const int mLeft = 70;
        const int mTop = 40;
        const int mRight = 250;
        const int mBottom = 220;
        var worldCenter = CreateTexturedCanvas(mRight - mLeft, 450, seed: 505);

        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 0));
        Assert.True(builder.AddFrame(
            CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 50), 0, 50));
        Assert.True(builder.AddFrame(
            CreateWindowWithStaticChrome(width, height, mLeft, mTop, mRight, mBottom, worldCenter, 100), 0, 50));

        var panorama = builder.Build(StaticRegionMode.MovingContentOnly);

        Assert.InRange(panorama.PixelWidth, mRight - mLeft - 4, mRight - mLeft + 6);
        Assert.InRange(panorama.PixelHeight, (mBottom - mTop + 100) - 4, (mBottom - mTop + 100) + 6);
    }

    [Fact]
    public void PanoramaBuilder_KeepStaticFrameHandlesHorizontalScrollWithFrozenLeftColumnAndTopHeader()
    {
        const int width = 280;
        const int height = 220;
        const int mLeft = 60;
        const int mTop = 40;
        var worldCenter = CreateTexturedCanvas(500, height - mTop, seed: 909);

        var builder = new PanoramaBuilder();
        builder.AddInitialFrame(CreateHorizontalChromeFrame(width, height, mLeft, mTop, worldCenter, 0));
        Assert.True(builder.AddFrame(
            CreateHorizontalChromeFrame(width, height, mLeft, mTop, worldCenter, 45), 45, 0));
        Assert.True(builder.AddFrame(
            CreateHorizontalChromeFrame(width, height, mLeft, mTop, worldCenter, 90), 45, 0));

        var panorama = builder.Build(StaticRegionMode.KeepStaticFrame);
        Assert.Equal(width + 90, panorama.PixelWidth);
        Assert.Equal(height, panorama.PixelHeight);

        var pixels = ReadPixels(panorama);
        // Frozen left column icon (yellow at x=20, y=100) appears once on left, NOT repeated at x=110
        Assert.True(HasColor(pixels, panorama.PixelWidth, 20, 100, b: 40, g: 220, r: 240));
        Assert.False(HasColor(pixels, panorama.PixelWidth, 110, 100, b: 40, g: 220, r: 240));
        // Top header (blue at y=10, x=80) appears at top, NOT repeated horizontally at x=170
        Assert.True(HasColor(pixels, panorama.PixelWidth, 80, 10, b: 220, g: 120, r: 50));
    }

    [Fact]
    public void PanoramaBuilder_DetectsRightMemberListEvenWithRightEdgeScrollbarActivity()
    {
        const int width = 340;
        const int height = 260;
        const int mLeft = 60;
        const int mTop = 36;
        const int mRight = 240;
        const int mBottom = 224;
        var worldCenter = CreateTexturedCanvas(mRight - mLeft, 450, seed: 808);

        var builder = new PanoramaBuilder();
        for (var i = 0; i < 3; i++)
        {
            var bmp = CreateWindowWithRightScrollbarActivity(
                width, height, mLeft, mTop, mRight, mBottom, worldCenter, scrollY: i * 45, thumbY: 50 + i * 35);
            if (i == 0) builder.AddInitialFrame(bmp);
            else Assert.True(builder.AddFrame(bmp, 0, 45));
        }

        var trimmed = builder.Build(StaticRegionMode.MovingContentOnly);
        Assert.InRange(trimmed.PixelWidth, mRight - mLeft - 4, mRight - mLeft + 6);

        var kept = builder.Build(StaticRegionMode.KeepStaticFrame);
        var pixels = ReadPixels(kept);
        // Right sidebar avatar at x=275, y=75 appears once, NOT duplicated at y=120 or y=165
        Assert.True(HasColor(pixels, kept.PixelWidth, 275, 75, b: 230, g: 200, r: 60));
        Assert.False(HasColor(pixels, kept.PixelWidth, 275, 120, b: 230, g: 200, r: 60));
        Assert.False(HasColor(pixels, kept.PixelWidth, 275, 165, b: 230, g: 200, r: 60));
    }

    [Fact]
    public void PanoramaBuilder_OverwritesWideSolidBlueTopBannerWhenScrollingUp()
    {
        const int width = 280;
        const int height = 240;
        var world = CreateDistinctRowsCanvas(width, 420);

        var builder = new PanoramaBuilder();
        // Start at bottom (scrollY=150) and scroll UP by 45 px per step
        builder.AddInitialFrame(CropAndStampTopBanner(world, 150, width, height, bannerH: 26));
        Assert.True(builder.AddFrame(CropAndStampTopBanner(world, 105, width, height, bannerH: 26), 0, -45));
        Assert.True(builder.AddFrame(CropAndStampTopBanner(world, 60, width, height, bannerH: 26), 0, -45));
        Assert.True(builder.AddFrame(CropAndStampTopBanner(world, 15, width, height, bannerH: 26), 0, -45));

        var panorama = builder.Build(StaticRegionMode.KeepStaticFrame);
        Assert.Equal(height + 135, panorama.PixelHeight);

        var pixels = ReadPixels(panorama);
        // Middle solid-blue region (x=140, where solid #5865F2 had no local contrast) must be erased at y=58, y=103, y=148
        Assert.False(IsBlueBannerPixel(pixels, width, 140, 58), "Frame 2 solid-blue banner should be overwritten.");
        Assert.False(IsBlueBannerPixel(pixels, width, 140, 103), "Frame 1 solid-blue banner should be overwritten.");
        Assert.False(IsBlueBannerPixel(pixels, width, 140, 148), "Frame 0 solid-blue banner should be overwritten.");
        // Only appears once at the very top (y=10)
        Assert.True(IsBlueBannerPixel(pixels, width, 140, 10), "Top banner should stay once at the very top.");
    }

    [Fact]
    public void PanoramaBuilder_PreservesChatLeftPaddingAfterSidebarDivider()
    {
        const int width = 300;
        const int height = 240;
        const int sidebarEnd = 100;
        const int textStart = 132; // 32 px of flat dark padding between divider and moving text
        var movingW = width - textStart;
        var movingBand = new byte[movingW * 420 * 4];
        FillBytes(movingBand, movingW, 0, 0, movingW, 420, 56, 51, 49);
        for (var lineY = 8; lineY < 410; lineY += 20)
        {
            FillBytes(movingBand, movingW, 0, lineY, movingW - 12, 7, 220, 220, 225);
        }

        var builder = new PanoramaBuilder();
        for (var i = 0; i < 3; i++)
        {
            var pixels = new byte[width * height * 4];
            // Left sidebar (#1E1F22) + divider line at x=100 + chat bg (#313338)
            FillBytes(pixels, width, 0, 0, sidebarEnd, height, 34, 31, 30);
            FillBytes(pixels, width, 20, 40, 40, 40, 40, 220, 240);
            FillBytes(pixels, width, sidebarEnd, 0, 2, height, 90, 95, 100);
            FillBytes(pixels, width, sidebarEnd + 2, 0, width - (sidebarEnd + 2), height, 56, 51, 49);

            for (var y = 0; y < height; y++)
            {
                Buffer.BlockCopy(movingBand, (i * 45 + y) * movingW * 4, pixels, (y * width + textStart) * 4, movingW * 4);
            }

            var bmp = CreateBitmap(width, height, pixels);
            if (i == 0) builder.AddInitialFrame(bmp);
            else Assert.True(builder.AddFrame(bmp, 0, 45));
        }

        var cropped = builder.Build(StaticRegionMode.MovingContentOnly);
        // Should preserve the ~30 px chat padding (width ~198), NOT cut all the way to textStart (width 168)!
        Assert.True(builder.LastDetectedMovingRegion.X <= sidebarEnd + 4,
            $"Expected moving region to start near divider {sidebarEnd}, got {builder.LastDetectedMovingRegion.X}.");
        Assert.True(cropped.PixelWidth >= width - sidebarEnd - 6);
    }

    private static BitmapSource CreateWindowWithRightScrollbarActivity(
        int width, int height,
        int mLeft, int mTop, int mRight, int mBottom,
        byte[] worldCenterPixels, int scrollY, int thumbY)
    {
        var pixels = new byte[width * height * 4];
        var centerW = mRight - mLeft;

        FillBytes(pixels, width, 0, 0, width, height, 49, 45, 43);
        FillBytes(pixels, width, 0, 0, width, mTop, 220, 120, 50);
        FillBytes(pixels, width, 20, 12, width - 40, 14, 245, 190, 120);
        FillBytes(pixels, width, 0, mBottom, width, height - mBottom, 80, 200, 60);
        FillBytes(pixels, width, mLeft + 10, mBottom + 10, centerW - 20, 12, 170, 240, 160);
        FillBytes(pixels, width, 15, 60, 25, 25, 40, 220, 240);
        FillBytes(pixels, width, 260, 60, 30, 30, 230, 200, 60);
        // Moving scrollbar thumb on the far right edge (x = width - 8 .. width)
        FillBytes(pixels, width, width - 8, thumbY, 6, 30, 180, 180, 180);

        for (var y = mTop; y < mBottom; y++)
        {
            var srcRow = (scrollY + (y - mTop)) * centerW * 4;
            var dstRow = (y * width + mLeft) * 4;
            Buffer.BlockCopy(worldCenterPixels, srcRow, pixels, dstRow, centerW * 4);
        }

        return CreateBitmap(width, height, pixels);
    }

    private static BitmapSource CropAndStampTopBanner(byte[] world, int scrollY, int width, int height, int bannerH)
    {
        var pixels = new byte[width * height * 4];
        Buffer.BlockCopy(world, scrollY * width * 4, pixels, 0, pixels.Length);
        // Discord Blurple #5865F2 top banner with white text on left & right, solid blue in middle
        FillBytes(pixels, width, 0, 0, width, bannerH, 242, 101, 88);
        FillBytes(pixels, width, 14, 7, 90, 8, 250, 250, 250);
        FillBytes(pixels, width, width - 80, 7, 65, 8, 250, 250, 250);
        return CreateBitmap(width, height, pixels);
    }

    private static bool IsBlueBannerPixel(byte[] pixels, int width, int x, int y)
    {
        var idx = (y * width + x) * 4;
        return pixels[idx] > 210 && pixels[idx + 1] < 130 && pixels[idx + 2] < 110;
    }

    private static BitmapSource CreateHorizontalChromeFrame(
        int width, int height, int mLeft, int mTop, byte[] worldCenterPixels, int scrollX)
    {
        var pixels = new byte[width * height * 4];
        FillBytes(pixels, width, 0, 0, width, height, 49, 45, 43);
        FillBytes(pixels, width, 0, 0, width, mTop, 220, 120, 50);
        FillBytes(pixels, width, mLeft + 10, 12, 80, 14, 245, 190, 120);
        FillBytes(pixels, width, 10, 80, 30, 40, 40, 220, 240);

        var centerW = width - mLeft;
        var worldW = worldCenterPixels.Length / (4 * (height - mTop));
        for (var y = mTop; y < height; y++)
        {
            var srcRow = ((y - mTop) * worldW + scrollX) * 4;
            var dstRow = (y * width + mLeft) * 4;
            Buffer.BlockCopy(worldCenterPixels, srcRow, pixels, dstRow, centerW * 4);
        }

        return CreateBitmap(width, height, pixels);
    }

    private static BitmapSource CreateWindowWithStaticChrome(
        int width, int height,
        int mLeft, int mTop, int mRight, int mBottom,
        byte[] worldCenterPixels, int scrollY)
    {
        var pixels = new byte[width * height * 4];
        var centerW = mRight - mLeft;

        // Fill base dark chrome (#2B2D31)
        FillBytes(pixels, width, 0, 0, width, height, 49, 45, 43);

        // Top header bar (blue, with textured stripe so static UI is structured)
        FillBytes(pixels, width, 0, 0, width, mTop, 220, 120, 50);
        FillBytes(pixels, width, 20, 12, width - 40, 14, 245, 190, 120);

        // Bottom input bar (green, with inner box)
        FillBytes(pixels, width, 0, mBottom, width, height - mBottom, 80, 200, 60);
        FillBytes(pixels, width, mLeft + 10, mBottom + 10, centerW - 20, 18, 170, 240, 160);

        // Left sidebar single icon (yellow at x=15..45, y=60..90)
        FillBytes(pixels, width, 15, 60, 30, 30, 40, 220, 240);

        // Right sidebar single avatar (cyan at x=270..300, y=70..100)
        FillBytes(pixels, width, 270, 70, 30, 30, 230, 200, 60);

        // Copy moving center slice from worldCenterPixels
        for (var y = mTop; y < mBottom; y++)
        {
            var srcRow = (scrollY + (y - mTop)) * centerW * 4;
            var dstRow = (y * width + mLeft) * 4;
            Buffer.BlockCopy(worldCenterPixels, srcRow, pixels, dstRow, centerW * 4);
        }

        return CreateBitmap(width, height, pixels);
    }

    private static byte[] CreateTexturedCanvas(int width, int height, int seed)
    {
        var pixels = new byte[width * height * 4];
        var rng = new Random(seed);
        // Draw distinct horizontal textured bands + random micro-texture so alignment is unique everywhere
        for (var y = 0; y < height; y++)
        {
            var bandColor = (byte)(40 + ((y * 7) % 160));
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                var noise = (byte)rng.Next(0, 70);
                var wave = (byte)((Math.Sin(x * 0.13 + y * 0.09) + 1) * 45);
                pixels[idx] = (byte)((bandColor + noise) % 255);
                pixels[idx + 1] = (byte)((wave + noise + (y % 97)) % 255);
                pixels[idx + 2] = (byte)((255 - bandColor + (x % 53)) % 255);
                pixels[idx + 3] = 255;
            }
        }

        return pixels;
    }

    private static byte[] CreateDistinctRowsCanvas(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            // Distinct blue-green-grey gradient rows (never red)
            var v = (byte)(60 + (y % 150));
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                pixels[idx] = v;
                pixels[idx + 1] = (byte)(210 - (y % 120));
                pixels[idx + 2] = (byte)(25 + (x % 30));
                pixels[idx + 3] = 255;
            }
        }

        return pixels;
    }

    private static BitmapSource CropCanvas(byte[] world, int scrollY, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Buffer.BlockCopy(world, scrollY * width * 4, pixels, 0, pixels.Length);
        return CreateBitmap(width, height, pixels);
    }

    private static BitmapSource CropAndStampPill(
        byte[] world, int scrollY, int width, int height,
        int pillX, int pillY, int pillW, int pillH)
    {
        var pixels = new byte[width * height * 4];
        Buffer.BlockCopy(world, scrollY * width * 4, pixels, 0, pixels.Length);
        // Red floating pill with white inner text stripes so it has strong local contrast
        FillBytes(pixels, width, pillX, pillY, pillW, pillH, 30, 30, 230);
        FillBytes(pixels, width, pillX + 12, pillY + 8, pillW - 24, 5, 250, 250, 250);
        FillBytes(pixels, width, pillX + 12, pillY + 17, pillW - 36, 5, 250, 250, 250);
        return CreateBitmap(width, height, pixels);
    }

    private static void FillBytes(byte[] pixels, int strideWidth, int x, int y, int w, int h, byte b, byte g, byte r)
    {
        for (var row = y; row < y + h; row++)
        {
            for (var col = x; col < x + w; col++)
            {
                var idx = (row * strideWidth + col) * 4;
                pixels[idx] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = 255;
            }
        }
    }

    private static BitmapSource CreateBitmap(int width, int height, byte[] pixels)
    {
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] ReadPixels(BitmapSource bmp)
    {
        var pixels = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
        bmp.CopyPixels(pixels, bmp.PixelWidth * 4, 0);
        return pixels;
    }

    private static bool IsRedPillPixel(byte[] pixels, int width, int x, int y)
    {
        var idx = (y * width + x) * 4;
        var b = pixels[idx];
        var g = pixels[idx + 1];
        var r = pixels[idx + 2];
        return (r > 200 && b < 60 && g < 60) || (r > 240 && g > 240 && b > 240);
    }

    private static bool HasColor(byte[] pixels, int width, int x, int y, byte b, byte g, byte r)
    {
        var idx = (y * width + x) * 4;
        return Math.Abs(pixels[idx] - b) <= 5 &&
               Math.Abs(pixels[idx + 1] - g) <= 5 &&
               Math.Abs(pixels[idx + 2] - r) <= 5;
    }
}
