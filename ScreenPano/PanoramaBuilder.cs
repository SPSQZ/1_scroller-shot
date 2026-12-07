using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPano;

public enum StaticRegionMode
{
    KeepStaticFrame = 0,
    MovingContentOnly = 1
}

public sealed class PanoramaBuilder
{
    private const long MaximumOutputPixels = 40_000_000;
    private const int ChannelDiffThreshold = 8;
    private const int OverlayDiffThreshold = 14;
    private const int SnapshotStepThreshold = 18;
    private const int LocalContrastThreshold = 5;

    private readonly List<PlacedFrame> _frames = [];
    private int _width;
    private int _height;
    private double _dpiX = 96;
    private double _dpiY = 96;
    private double _preciseX;
    private double _preciseY;
    private int _lastX;
    private int _lastY;
    private byte[]? _previousPixels;
    private bool[]? _anyChanged;

    public int FrameCount => _frames.Count;

    public Int32Rect LastDetectedMovingRegion { get; private set; }

    public void AddInitialFrame(BitmapSource frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_frames.Count != 0)
        {
            throw new InvalidOperationException("The panorama already has an initial frame.");
        }

        _width = frame.PixelWidth;
        _height = frame.PixelHeight;
        _dpiX = frame.DpiX;
        _dpiY = frame.DpiY;

        var pixels = ExtractBgra32Pixels(frame);
        _previousPixels = pixels;
        _anyChanged = new bool[checked(_width * _height)];
        _frames.Add(new PlacedFrame(pixels, 0, 0));
        LastDetectedMovingRegion = new Int32Rect(0, 0, _width, _height);
    }

    public bool AddFrame(BitmapSource frame, double movementX, double movementY)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_frames.Count == 0)
        {
            throw new InvalidOperationException("Add an initial frame before adding moved frames.");
        }

        if (frame.PixelWidth != _width || frame.PixelHeight != _height)
        {
            throw new ArgumentException("All panorama frames must have the same dimensions.", nameof(frame));
        }

        if (!double.IsFinite(movementX) || !double.IsFinite(movementY))
        {
            throw new ArgumentOutOfRangeException(nameof(movementX), "Movement must be finite.");
        }

        _preciseX += movementX;
        _preciseY += movementY;
        var offsetX = checked((int)Math.Round(_preciseX));
        var offsetY = checked((int)Math.Round(_preciseY));
        var deltaX = offsetX - _lastX;
        var deltaY = offsetY - _lastY;
        if (deltaX == 0 && deltaY == 0)
        {
            return false;
        }

        if (Math.Abs((long)deltaX) >= _width || Math.Abs((long)deltaY) >= _height)
        {
            throw new ArgumentOutOfRangeException(nameof(movementX), "Consecutive frames must overlap on both axes.");
        }

        var pixels = ExtractBgra32Pixels(frame);
        if (_previousPixels is not null && _anyChanged is not null)
        {
            var pixelCount = _width * _height;
            for (var p = 0; p < pixelCount; p++)
            {
                if (!_anyChanged[p] && MaxChannelDiff(pixels, _previousPixels, p) > ChannelDiffThreshold)
                {
                    _anyChanged[p] = true;
                }
            }
        }

        _previousPixels = pixels;
        _lastX = offsetX;
        _lastY = offsetY;
        _frames.Add(new PlacedFrame(pixels, _lastX, _lastY));
        return true;
    }

    public BitmapSource Build() => Build(StaticRegionMode.KeepStaticFrame);

    public BitmapSource Build(StaticRegionMode staticMode)
    {
        if (_frames.Count == 0)
        {
            throw new InvalidOperationException("The panorama does not contain any frames.");
        }

        if (_frames.Count == 1)
        {
            LastDetectedMovingRegion = new Int32Rect(0, 0, _width, _height);
            return CreateFrozenBitmap(_width, _height, _frames[0].Pixels);
        }

        var movingRegion = DetectMovingRegion();
        LastDetectedMovingRegion = movingRegion;

        var mLeft = movingRegion.X;
        var mTop = movingRegion.Y;
        var mWidth = movingRegion.Width;
        var mHeight = movingRegion.Height;
        var mRight = mLeft + mWidth;
        var mBottom = mTop + mHeight;

        var staticOverlays = BuildPerFrameStaticOverlays(movingRegion);
        var seamBounds = ComputeFrameSeamBounds(movingRegion);

        var minX = _frames.Min(f => f.X);
        var minY = _frames.Min(f => f.Y);
        var maxX = _frames.Max(f => checked(f.X + mWidth));
        var maxY = _frames.Max(f => checked(f.Y + mHeight));
        var expandedWidth = checked(maxX - minX);
        var expandedHeight = checked(maxY - minY);

        var leftMargin = staticMode == StaticRegionMode.KeepStaticFrame ? mLeft : 0;
        var topMargin = staticMode == StaticRegionMode.KeepStaticFrame ? mTop : 0;
        var rightMargin = staticMode == StaticRegionMode.KeepStaticFrame ? _width - mRight : 0;
        var bottomMargin = staticMode == StaticRegionMode.KeepStaticFrame ? _height - mBottom : 0;

        var outputWidth = checked(leftMargin + expandedWidth + rightMargin);
        var outputHeight = checked(topMargin + expandedHeight + bottomMargin);
        var pixelCount = checked((long)outputWidth * outputHeight);
        if (pixelCount > MaximumOutputPixels)
        {
            throw new InvalidOperationException("The panorama exceeds the 40-megapixel MVP limit.");
        }

        var output = new byte[checked((int)pixelCount * 4)];
        // 0 = uncovered, 1 = written by static-overlay-masked pixel, 2 = written by clean moving pixel
        var coverage = new byte[checked((int)pixelCount)];

        var frameStride = checked(_width * 4);
        var outputStride = checked(outputWidth * 4);

        for (var frameIndex = 0; frameIndex < _frames.Count; frameIndex++)
        {
            var frame = _frames[frameIndex];
            var frameMask = staticOverlays[frameIndex];
            var bounds = seamBounds[frameIndex];
            var destX = leftMargin + (frame.X - minX);
            var destY = topMargin + (frame.Y - minY);

            for (var vy = bounds.Top; vy < bounds.Bottom; vy++)
            {
                var srcRow = vy * frameStride;
                var dstRow = (destY + (vy - mTop)) * outputWidth + destX;
                var maskRow = vy * _width;

                for (var vx = bounds.Left; vx < bounds.Right; vx++)
                {
                    var isStaticOverlay = frameMask is not null && frameMask[maskRow + vx];
                    var dstPixel = dstRow + (vx - mLeft);
                    var existing = coverage[dstPixel];

                    if (existing == 2)
                    {
                        continue;
                    }

                    // Clean pixels overwrite uncovered or static-overlay pixels;
                    // later static-overlay pixels replace earlier static-overlay pixels so bottom/top overlays stay crisp once.
                    var srcOffset = srcRow + (vx * 4);
                    var dstOffset = dstPixel * 4;
                    output[dstOffset] = frame.Pixels[srcOffset];
                    output[dstOffset + 1] = frame.Pixels[srcOffset + 1];
                    output[dstOffset + 2] = frame.Pixels[srcOffset + 2];
                    output[dstOffset + 3] = frame.Pixels[srcOffset + 3];
                    coverage[dstPixel] = isStaticOverlay ? (byte)1 : (byte)2;
                }
            }
        }

        if (staticMode == StaticRegionMode.KeepStaticFrame)
        {
            PlaceStaticMargins(
                output, outputWidth, outputHeight, outputStride,
                mLeft, mTop, mRight, mBottom,
                expandedWidth, expandedHeight,
                minX, minY, maxX, maxY);
        }

        return CreateFrozenBitmap(outputWidth, outputHeight, output);
    }

    private Int32Rect DetectMovingRegion()
    {
        if (_width < 48 || _height < 48 || _frames.Count < 2 || _anyChanged is null)
        {
            return new Int32Rect(0, 0, _width, _height);
        }

        var firstPixels = _frames[0].Pixels;
        var lastPixels = _frames[^1].Pixels;
        var hasTexture = ComputeStaticLocalTextureMap(firstPixels, lastPixels);

        var rowChanged = new int[_height];
        var rowStaticTextured = new int[_height];
        for (var y = 0; y < _height; y++)
        {
            var rowOffset = y * _width;
            var changed = 0;
            var staticTex = 0;
            for (var x = 0; x < _width; x++)
            {
                var p = rowOffset + x;
                if (_anyChanged[p])
                {
                    changed++;
                }
                else if (hasTexture[p])
                {
                    staticTex++;
                }
            }

            rowChanged[y] = changed;
            rowStaticTextured[y] = staticTex;
        }

        var (activeTop, activeBottom) = FindDominantActiveSpan(rowChanged, rowStaticTextured, _height, _width);
        if (activeBottom - activeTop < 24)
        {
            return new Int32Rect(0, 0, _width, _height);
        }

        var movingBg = SampleModeColor(firstPixels, 0, activeTop, _width, activeBottom);

        var mTop = 0;
        var minRowTextured = Math.Max(3, (int)Math.Ceiling(_width * 0.01));
        if (activeTop >= 6 && CountStaticTextured(rowStaticTextured, 0, activeTop) >= Math.Max(12, activeTop * _width / 100))
        {
            mTop = RecoverFlatPaddingTop(firstPixels, rowStaticTextured, activeTop, minRowTextured, movingBg, maxPadding: 36);
        }

        var mBottom = _height;
        var bottomGap = _height - activeBottom;
        if (bottomGap >= 6 && CountStaticTextured(rowStaticTextured, activeBottom, _height) >= Math.Max(12, bottomGap * _width / 100))
        {
            mBottom = RecoverFlatPaddingBottom(firstPixels, rowStaticTextured, activeBottom, _height, minRowTextured, movingBg, maxPadding: 36);
        }

        var activeHeight = mBottom - mTop;
        if (activeHeight < 24)
        {
            return new Int32Rect(0, 0, _width, _height);
        }

        var colChanged = new int[_width];
        var colStaticTextured = new int[_width];
        for (var x = 0; x < _width; x++)
        {
            var changed = 0;
            var staticTex = 0;
            for (var y = mTop; y < mBottom; y++)
            {
                var p = y * _width + x;
                if (_anyChanged[p])
                {
                    changed++;
                }
                else if (hasTexture[p])
                {
                    staticTex++;
                }
            }

            colChanged[x] = changed;
            colStaticTextured[x] = staticTex;
        }

        var (activeLeft, activeRight) = FindDominantActiveSpan(colChanged, colStaticTextured, _width, activeHeight);
        if (activeRight - activeLeft < 24)
        {
            return new Int32Rect(0, mTop, _width, activeHeight);
        }

        movingBg = SampleModeColor(firstPixels, activeLeft, mTop, activeRight, mBottom);
        var minColTextured = Math.Max(3, (int)Math.Ceiling(activeHeight * 0.01));
        var mLeft = 0;
        if (activeLeft >= 6 && CountStaticTextured(colStaticTextured, 0, activeLeft) >= Math.Max(12, activeLeft * activeHeight / 100))
        {
            mLeft = RecoverFlatPaddingLeft(firstPixels, colStaticTextured, mTop, mBottom, activeLeft, minColTextured, movingBg, maxPadding: 48);
        }

        var mRight = _width;
        var rightGap = _width - activeRight;
        if (rightGap >= 6 && CountStaticTextured(colStaticTextured, activeRight, _width) >= Math.Max(12, rightGap * activeHeight / 100))
        {
            mRight = RecoverFlatPaddingRight(firstPixels, colStaticTextured, mTop, mBottom, activeRight, _width, minColTextured, movingBg, maxPadding: 48);
        }

        if (mRight - mLeft < 24)
        {
            return new Int32Rect(0, mTop, _width, activeHeight);
        }

        return new Int32Rect(mLeft, mTop, mRight - mLeft, mBottom - mTop);
    }

    private static (int Start, int End) FindDominantActiveSpan(
        int[] changedCounts, int[] staticTexturedCounts, int length, int crossLength)
    {
        var minChanged = Math.Max(3, (int)Math.Ceiling(crossLength * 0.02));
        var minTextured = Math.Max(3, (int)Math.Ceiling(crossLength * 0.015));

        var runs = new List<(int Start, int End, long Weight)>();
        var idx = 0;
        while (idx < length)
        {
            if (changedCounts[idx] < minChanged)
            {
                idx++;
                continue;
            }

            var start = idx;
            long weight = 0;
            while (idx < length && changedCounts[idx] >= minChanged)
            {
                weight += changedCounts[idx];
                idx++;
            }

            runs.Add((start, idx, weight));
        }

        if (runs.Count == 0)
        {
            return (0, length);
        }

        // Merge consecutive runs separated only by small gaps or untextured background padding,
        // while keeping runs separated by textured static UI panels (like a scrollbar + member list) apart.
        var merged = new List<(int Start, int End, long Weight)> { runs[0] };
        for (var i = 1; i < runs.Count; i++)
        {
            var prev = merged[^1];
            var next = runs[i];
            var gap = next.Start - prev.End;
            var gapStaticTextured = CountStaticTextured(staticTexturedCounts, prev.End, next.Start);
            var isStaticPanel = gap >= 28 && gapStaticTextured >= gap * minTextured / 2;

            if (!isStaticPanel && gap <= 64)
            {
                merged[^1] = (prev.Start, next.End, prev.Weight + next.Weight);
            }
            else
            {
                merged.Add(next);
            }
        }

        var dominant = merged.MaxBy(r => r.Weight);
        return (dominant.Start, dominant.End);
    }

    private int RecoverFlatPaddingTop(
        byte[] pixels, int[] staticTextured, int activeTop, int minTextured,
        (byte B, byte G, byte R, byte A) movingBg, int maxPadding)
    {
        var limit = Math.Max(0, activeTop - maxPadding);
        var y = activeTop - 1;
        while (y >= limit && staticTextured[y] < minTextured &&
               RowMatchesColor(pixels, y, 0, _width, movingBg))
        {
            y--;
        }

        return y >= 0 ? Math.Min(activeTop, y + 2) : 0;
    }

    private int RecoverFlatPaddingBottom(
        byte[] pixels, int[] staticTextured, int activeBottom, int height, int minTextured,
        (byte B, byte G, byte R, byte A) movingBg, int maxPadding)
    {
        var limit = Math.Min(height, activeBottom + maxPadding);
        var y = activeBottom;
        while (y < limit && staticTextured[y] < minTextured &&
               RowMatchesColor(pixels, y, 0, _width, movingBg))
        {
            y++;
        }

        return y < height ? Math.Max(activeBottom, y - 1) : height;
    }

    private int RecoverFlatPaddingLeft(
        byte[] pixels, int[] staticTextured, int mTop, int mBottom, int activeLeft, int minTextured,
        (byte B, byte G, byte R, byte A) movingBg, int maxPadding)
    {
        var limit = Math.Max(0, activeLeft - maxPadding);
        var x = activeLeft - 1;
        while (x >= limit && staticTextured[x] < minTextured &&
               ColumnMatchesColor(pixels, x, mTop, mBottom, movingBg))
        {
            x--;
        }

        return x >= 0 ? Math.Min(activeLeft, x + 2) : 0;
    }

    private int RecoverFlatPaddingRight(
        byte[] pixels, int[] staticTextured, int mTop, int mBottom, int activeRight, int width, int minTextured,
        (byte B, byte G, byte R, byte A) movingBg, int maxPadding)
    {
        var limit = Math.Min(width, activeRight + maxPadding);
        var x = activeRight;
        while (x < limit && staticTextured[x] < minTextured &&
               ColumnMatchesColor(pixels, x, mTop, mBottom, movingBg))
        {
            x++;
        }

        return x < width ? Math.Max(activeRight, x - 1) : width;
    }

    private bool RowMatchesColor(byte[] pixels, int y, int x0, int x1, (byte B, byte G, byte R, byte A) color)
    {
        var step = Math.Max(1, (x1 - x0) / 16);
        var matches = 0;
        var total = 0;
        for (var x = x0; x < x1; x += step)
        {
            total++;
            if (MaxDiffFromColor(pixels, y * _width + x, color) <= 4) matches++;
        }

        return total > 0 && matches * 2 >= total;
    }

    private bool ColumnMatchesColor(byte[] pixels, int x, int y0, int y1, (byte B, byte G, byte R, byte A) color)
    {
        var step = Math.Max(1, (y1 - y0) / 16);
        var matches = 0;
        var total = 0;
        for (var y = y0; y < y1; y += step)
        {
            total++;
            if (MaxDiffFromColor(pixels, y * _width + x, color) <= 4) matches++;
        }

        return total > 0 && matches * 2 >= total;
    }

    private SeamRect[] ComputeFrameSeamBounds(Int32Rect movingRegion)
    {
        var mLeft = movingRegion.X;
        var mTop = movingRegion.Y;
        var mRight = mLeft + movingRegion.Width;
        var mBottom = mTop + movingRegion.Height;

        var bounds = new SeamRect[_frames.Count];
        for (var i = 0; i < _frames.Count; i++)
        {
            bounds[i] = new SeamRect(mLeft, mTop, mRight, mBottom);
        }

        if (_frames.Count < 2 || movingRegion.Width < 48 || movingRegion.Height < 64)
        {
            return bounds;
        }

        const int searchDepth = 28;
        for (var i = 0; i < _frames.Count - 1; i++)
        {
            var curr = _frames[i];
            var next = _frames[i + 1];
            var dx = next.X - curr.X;
            var dy = next.Y - curr.Y;

            // Vertical dominant step with negligible horizontal drift: place seam on a clean background row
            if (Math.Abs(dy) >= 6 && Math.Abs(dx) <= 4 && Math.Abs(dy) <= movingRegion.Height - 36)
            {
                if (dy > 0)
                {
                    var minVy = Math.Max(mTop + dy + 2, mBottom - searchDepth);
                    var maxVy = mBottom - 2;
                    if (minVy < maxVy)
                    {
                        var seamVy = FindLowestDiffSeamRow(curr.Pixels, next.Pixels, dx, dy, mLeft, mRight, minVy, maxVy);
                        bounds[i] = bounds[i] with { Bottom = seamVy + 1 };
                    }
                }
                else
                {
                    var minVy = mTop + 2;
                    var maxVy = Math.Min(mBottom + dy - 2, mTop + searchDepth);
                    if (minVy < maxVy)
                    {
                        var seamVy = FindLowestDiffSeamRow(curr.Pixels, next.Pixels, dx, dy, mLeft, mRight, minVy, maxVy);
                        bounds[i] = bounds[i] with { Top = seamVy };
                    }
                }
            }
            else if (Math.Abs(dx) >= 6 && Math.Abs(dy) <= 4 && Math.Abs(dx) <= movingRegion.Width - 36)
            {
                if (dx > 0)
                {
                    var minVx = Math.Max(mLeft + dx + 2, mRight - searchDepth);
                    var maxVx = mRight - 2;
                    if (minVx < maxVx)
                    {
                        var seamVx = FindLowestDiffSeamColumn(curr.Pixels, next.Pixels, dx, dy, mTop, mBottom, minVx, maxVx);
                        bounds[i] = bounds[i] with { Right = seamVx + 1 };
                    }
                }
                else
                {
                    var minVx = mLeft + 2;
                    var maxVx = Math.Min(mRight + dx - 2, mLeft + searchDepth);
                    if (minVx < maxVx)
                    {
                        var seamVx = FindLowestDiffSeamColumn(curr.Pixels, next.Pixels, dx, dy, mTop, mBottom, minVx, maxVx);
                        bounds[i] = bounds[i] with { Left = seamVx };
                    }
                }
            }
        }

        return bounds;
    }

    private int FindLowestDiffSeamRow(
        byte[] curr, byte[] next, int dx, int dy, int mLeft, int mRight, int minVy, int maxVy)
    {
        var bestVy = maxVy;
        var bestScore = double.MaxValue;
        var stride = _width * 4;
        var stepX = Math.Max(1, (mRight - mLeft) / 160);

        for (var vy = minVy; vy <= maxVy; vy++)
        {
            var nextVy = vy - dy;
            long diffSum = 0;
            long edgeSum = 0;
            var samples = 0;

            for (var vx = mLeft; vx < mRight; vx += stepX)
            {
                var nextVx = vx - dx;
                if (nextVx < 0 || nextVx >= _width)
                {
                    continue;
                }

                var cIdx = vy * stride + (vx * 4);
                var nIdx = nextVy * stride + (nextVx * 4);
                diffSum += Math.Abs(curr[cIdx] - next[nIdx]) +
                           Math.Abs(curr[cIdx + 1] - next[nIdx + 1]) +
                           Math.Abs(curr[cIdx + 2] - next[nIdx + 2]);

                if (vx + stepX < mRight)
                {
                    var rIdx = cIdx + (stepX * 4);
                    edgeSum += Math.Abs(curr[cIdx] - curr[rIdx]) +
                               Math.Abs(curr[cIdx + 1] - curr[rIdx + 1]) +
                               Math.Abs(curr[cIdx + 2] - curr[rIdx + 2]);
                }

                samples++;
            }

            if (samples == 0)
            {
                continue;
            }

            var score = (diffSum + 0.5 * edgeSum) / samples;
            if (score < bestScore)
            {
                bestScore = score;
                bestVy = vy;
            }
        }

        return bestVy;
    }

    private int FindLowestDiffSeamColumn(
        byte[] curr, byte[] next, int dx, int dy, int mTop, int mBottom, int minVx, int maxVx)
    {
        var bestVx = maxVx;
        var bestScore = double.MaxValue;
        var stride = _width * 4;
        var stepY = Math.Max(1, (mBottom - mTop) / 160);

        for (var vx = minVx; vx <= maxVx; vx++)
        {
            var nextVx = vx - dx;
            long diffSum = 0;
            long edgeSum = 0;
            var samples = 0;

            for (var vy = mTop; vy < mBottom; vy += stepY)
            {
                var nextVy = vy - dy;
                if (nextVy < 0 || nextVy >= _height)
                {
                    continue;
                }

                var cIdx = vy * stride + (vx * 4);
                var nIdx = nextVy * stride + (nextVx * 4);
                diffSum += Math.Abs(curr[cIdx] - next[nIdx]) +
                           Math.Abs(curr[cIdx + 1] - next[nIdx + 1]) +
                           Math.Abs(curr[cIdx + 2] - next[nIdx + 2]);

                if (vy + stepY < mBottom)
                {
                    var dIdx = (vy + stepY) * stride + (vx * 4);
                    edgeSum += Math.Abs(curr[cIdx] - curr[dIdx]) +
                               Math.Abs(curr[cIdx + 1] - curr[dIdx + 1]) +
                               Math.Abs(curr[cIdx + 2] - curr[dIdx + 2]);
                }

                samples++;
            }

            if (samples == 0)
            {
                continue;
            }

            var score = (diffSum + 0.5 * edgeSum) / samples;
            if (score < bestScore)
            {
                bestScore = score;
                bestVx = vx;
            }
        }

        return bestVx;
    }

    private bool[]?[] BuildPerFrameStaticOverlays(Int32Rect movingRegion)
    {
        var result = new bool[]?[_frames.Count];
        if (_width < 32 || _height < 32 || _frames.Count < 2)
        {
            return result;
        }

        var snapshotIndices = new List<int> { 0 };
        var lastSnap = _frames[0];
        for (var i = 1; i < _frames.Count; i++)
        {
            var f = _frames[i];
            if (Math.Abs(f.X - lastSnap.X) + Math.Abs(f.Y - lastSnap.Y) >= SnapshotStepThreshold)
            {
                snapshotIndices.Add(i);
                lastSnap = f;
            }
        }

        if (snapshotIndices.Count == 1)
        {
            var last = _frames[^1];
            if (Math.Abs(last.X - _frames[0].X) + Math.Abs(last.Y - _frames[0].Y) >= 12)
            {
                snapshotIndices.Add(_frames.Count - 1);
            }
            else
            {
                return result;
            }
        }

        var snapshotMasks = new bool[snapshotIndices.Count][];
        for (var s = 0; s < snapshotIndices.Count; s++)
        {
            var currIdx = snapshotIndices[s];
            var curr = _frames[currIdx];
            var prev = s > 0 ? _frames[snapshotIndices[s - 1]] : null;
            var next = s + 1 < snapshotIndices.Count ? _frames[snapshotIndices[s + 1]] : null;
            snapshotMasks[s] = ComputeSnapshotStaticOverlay(curr.Pixels, prev?.Pixels, next?.Pixels, movingRegion);
        }

        var currentSnap = 0;
        for (var i = 0; i < _frames.Count; i++)
        {
            while (currentSnap + 1 < snapshotIndices.Count && i >= snapshotIndices[currentSnap + 1])
            {
                currentSnap++;
            }

            result[i] = snapshotMasks[currentSnap];
        }

        return result;
    }

    private bool[] ComputeSnapshotStaticOverlay(byte[] curr, byte[]? prev, byte[]? next, Int32Rect movingRegion)
    {
        var mask = new bool[_width * _height];
        var mLeft = movingRegion.X;
        var mTop = movingRegion.Y;
        var mRight = mLeft + movingRegion.Width;
        var mBottom = mTop + movingRegion.Height;
        var modeBg = SampleModeColor(curr, mLeft, mTop, mRight, mBottom);
        var anyFlagged = false;

        for (var y = mTop; y < mBottom; y++)
        {
            var row = y * _width;
            for (var x = mLeft; x < mRight; x++)
            {
                var p = row + x;
                var matchesPrev = prev is not null && MaxChannelDiff(curr, prev, p) <= OverlayDiffThreshold;
                var matchesNext = next is not null && MaxChannelDiff(curr, next, p) <= OverlayDiffThreshold;
                if (!matchesPrev && !matchesNext)
                {
                    continue;
                }

                // Flag both high-contrast static edges (text/icons) AND solid-fill floating banners
                // whose color differs from the moving region's background (e.g. Discord's #5865F2 bar).
                if (!HasLocalContrast(curr, x, y, LocalContrastThreshold) &&
                    MaxDiffFromColor(curr, p, modeBg) <= 12)
                {
                    continue;
                }

                mask[p] = true;
                anyFlagged = true;
            }
        }

        if (!anyFlagged)
        {
            return mask;
        }

        return DilateMask(mask, movingRegion, radiusX: 8, radiusY: 5);
    }

    private bool[] DilateMask(bool[] source, Int32Rect region, int radiusX, int radiusY)
    {
        var mLeft = region.X;
        var mTop = region.Y;
        var mRight = mLeft + region.Width;
        var mBottom = mTop + region.Height;

        var horizontal = new bool[_width * _height];
        for (var y = mTop; y < mBottom; y++)
        {
            var row = y * _width;
            var activeRun = 0;
            for (var x = mLeft; x < Math.Min(mRight, mLeft + radiusX); x++)
            {
                if (source[row + x]) activeRun++;
            }

            for (var x = mLeft; x < mRight; x++)
            {
                var enter = x + radiusX;
                if (enter < mRight && source[row + enter]) activeRun++;
                var leave = x - radiusX - 1;
                if (leave >= mLeft && source[row + leave]) activeRun--;
                if (activeRun > 0) horizontal[row + x] = true;
            }
        }

        var result = new bool[_width * _height];
        for (var x = mLeft; x < mRight; x++)
        {
            var activeRun = 0;
            for (var y = mTop; y < Math.Min(mBottom, mTop + radiusY); y++)
            {
                if (horizontal[y * _width + x]) activeRun++;
            }

            for (var y = mTop; y < mBottom; y++)
            {
                var enter = y + radiusY;
                if (enter < mBottom && horizontal[enter * _width + x]) activeRun++;
                var leave = y - radiusY - 1;
                if (leave >= mTop && horizontal[leave * _width + x]) activeRun--;
                if (activeRun > 0) result[y * _width + x] = true;
            }
        }

        return result;
    }

    private void PlaceStaticMargins(
        byte[] output,
        int outputWidth,
        int outputHeight,
        int outputStride,
        int mLeft,
        int mTop,
        int mRight,
        int mBottom,
        int expandedWidth,
        int expandedHeight,
        int minX,
        int minY,
        int maxX,
        int maxY)
    {
        var mWidth = mRight - mLeft;
        var mHeight = mBottom - mTop;
        var leftMargin = mLeft;
        var topMargin = mTop;
        var rightMargin = _width - mRight;
        var bottomMargin = _height - mBottom;

        var topFrame = _frames.First(f => f.Y == minY);
        var bottomFrame = _frames.Last(f => f.Y + mHeight == maxY);
        var leftFrame = _frames.First(f => f.X == minX);
        var rightFrame = _frames.Last(f => f.X + mWidth == maxX);

        if (leftMargin > 0)
        {
            var bg = SampleModeColor(leftFrame.Pixels, 0, mTop, leftMargin, mBottom);
            FillRect(output, outputStride, 0, topMargin, leftMargin, expandedHeight, bg);
            CopyRegion(leftFrame.Pixels, _width * 4, 0, mTop, output, outputStride, 0, topMargin, leftMargin, mHeight);
        }

        if (rightMargin > 0)
        {
            var destRightX = leftMargin + expandedWidth;
            var bg = SampleModeColor(rightFrame.Pixels, mRight, mTop, _width, mBottom);
            FillRect(output, outputStride, destRightX, topMargin, rightMargin, expandedHeight, bg);
            CopyRegion(rightFrame.Pixels, _width * 4, mRight, mTop, output, outputStride, destRightX, topMargin, rightMargin, mHeight);
        }

        if (topMargin > 0)
        {
            var bg = SampleModeColor(topFrame.Pixels, mLeft, 0, mRight, topMargin);
            FillRect(output, outputStride, 0, 0, outputWidth, topMargin, bg);
            if (leftMargin > 0)
            {
                CopyRegion(topFrame.Pixels, _width * 4, 0, 0, output, outputStride, 0, 0, leftMargin, topMargin);
            }

            if (rightMargin > 0)
            {
                CopyRegion(topFrame.Pixels, _width * 4, mRight, 0, output, outputStride, leftMargin + expandedWidth, 0, rightMargin, topMargin);
            }

            CopyRegion(topFrame.Pixels, _width * 4, mLeft, 0, output, outputStride, leftMargin + (topFrame.X - minX), 0, mWidth, topMargin);
        }

        if (bottomMargin > 0)
        {
            var destBottomY = topMargin + expandedHeight;
            var bg = SampleModeColor(bottomFrame.Pixels, mLeft, mBottom, mRight, _height);
            FillRect(output, outputStride, 0, destBottomY, outputWidth, bottomMargin, bg);
            if (leftMargin > 0)
            {
                CopyRegion(bottomFrame.Pixels, _width * 4, 0, mBottom, output, outputStride, 0, destBottomY, leftMargin, bottomMargin);
            }

            if (rightMargin > 0)
            {
                CopyRegion(bottomFrame.Pixels, _width * 4, mRight, mBottom, output, outputStride, leftMargin + expandedWidth, destBottomY, rightMargin, bottomMargin);
            }

            CopyRegion(bottomFrame.Pixels, _width * 4, mLeft, mBottom, output, outputStride, leftMargin + (bottomFrame.X - minX), destBottomY, mWidth, bottomMargin);
        }
    }

    private bool[] ComputeStaticLocalTextureMap(byte[] firstPixels, byte[] lastPixels)
    {
        var map = new bool[_width * _height];
        if (_anyChanged is null)
        {
            return map;
        }

        for (var y = 0; y < _height; y++)
        {
            var row = y * _width;
            for (var x = 0; x < _width; x++)
            {
                var p = row + x;
                if (_anyChanged[p])
                {
                    continue;
                }

                // Compare only against non-moving neighbors so moving text at x=activeStart doesn't
                // make the adjacent padding pixel x=activeStart-1 look like static sidebar texture.
                if (HasStaticNeighborContrast(firstPixels, x, y, LocalContrastThreshold) ||
                    HasStaticNeighborContrast(lastPixels, x, y, LocalContrastThreshold))
                {
                    map[p] = true;
                }
            }
        }

        return map;
    }

    private bool HasStaticNeighborContrast(byte[] pixels, int x, int y, int threshold)
    {
        if (_anyChanged is null)
        {
            return HasLocalContrast(pixels, x, y, threshold);
        }

        var idx = (y * _width + x) * 4;
        var b = pixels[idx];
        var g = pixels[idx + 1];
        var r = pixels[idx + 2];

        if (x > 0 && !_anyChanged[y * _width + (x - 1)])
        {
            var left = idx - 4;
            if (Math.Abs(b - pixels[left]) > threshold ||
                Math.Abs(g - pixels[left + 1]) > threshold ||
                Math.Abs(r - pixels[left + 2]) > threshold)
            {
                return true;
            }
        }

        if (x + 1 < _width && !_anyChanged[y * _width + (x + 1)])
        {
            var right = idx + 4;
            if (Math.Abs(b - pixels[right]) > threshold ||
                Math.Abs(g - pixels[right + 1]) > threshold ||
                Math.Abs(r - pixels[right + 2]) > threshold)
            {
                return true;
            }
        }

        if (y > 0 && !_anyChanged[(y - 1) * _width + x])
        {
            var up = idx - (_width * 4);
            if (Math.Abs(b - pixels[up]) > threshold ||
                Math.Abs(g - pixels[up + 1]) > threshold ||
                Math.Abs(r - pixels[up + 2]) > threshold)
            {
                return true;
            }
        }

        if (y + 1 < _height && !_anyChanged[(y + 1) * _width + x])
        {
            var down = idx + (_width * 4);
            if (Math.Abs(b - pixels[down]) > threshold ||
                Math.Abs(g - pixels[down + 1]) > threshold ||
                Math.Abs(r - pixels[down + 2]) > threshold)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasLocalContrast(byte[] pixels, int x, int y, int threshold)
    {
        var idx = (y * _width + x) * 4;
        var b = pixels[idx];
        var g = pixels[idx + 1];
        var r = pixels[idx + 2];

        if (x > 0)
        {
            var left = idx - 4;
            if (Math.Abs(b - pixels[left]) > threshold ||
                Math.Abs(g - pixels[left + 1]) > threshold ||
                Math.Abs(r - pixels[left + 2]) > threshold)
            {
                return true;
            }
        }

        if (x + 1 < _width)
        {
            var right = idx + 4;
            if (Math.Abs(b - pixels[right]) > threshold ||
                Math.Abs(g - pixels[right + 1]) > threshold ||
                Math.Abs(r - pixels[right + 2]) > threshold)
            {
                return true;
            }
        }

        if (y > 0)
        {
            var up = idx - (_width * 4);
            if (Math.Abs(b - pixels[up]) > threshold ||
                Math.Abs(g - pixels[up + 1]) > threshold ||
                Math.Abs(r - pixels[up + 2]) > threshold)
            {
                return true;
            }
        }

        if (y + 1 < _height)
        {
            var down = idx + (_width * 4);
            if (Math.Abs(b - pixels[down]) > threshold ||
                Math.Abs(g - pixels[down + 1]) > threshold ||
                Math.Abs(r - pixels[down + 2]) > threshold)
            {
                return true;
            }
        }

        return false;
    }

    private (byte B, byte G, byte R, byte A) SampleModeColor(byte[] pixels, int x0, int y0, int x1, int y1)
    {
        var w = Math.Max(1, x1 - x0);
        var h = Math.Max(1, y1 - y0);
        var stepX = Math.Max(1, w / 24);
        var stepY = Math.Max(1, h / 24);
        var counts = new Dictionary<int, (int Count, byte B, byte G, byte R, byte A)>();

        for (var y = y0; y < y1; y += stepY)
        {
            for (var x = x0; x < x1; x += stepX)
            {
                var idx = (y * _width + x) * 4;
                var b = pixels[idx];
                var g = pixels[idx + 1];
                var r = pixels[idx + 2];
                var a = pixels[idx + 3];
                var bucket = ((r >> 2) << 12) | ((g >> 2) << 6) | (b >> 2);
                if (counts.TryGetValue(bucket, out var entry))
                {
                    counts[bucket] = (entry.Count + 1, entry.B, entry.G, entry.R, entry.A);
                }
                else
                {
                    counts[bucket] = (1, b, g, r, a);
                }
            }
        }

        if (counts.Count == 0)
        {
            return (0, 0, 0, 255);
        }

        var best = counts.Values.MaxBy(v => v.Count);
        return (best.B, best.G, best.R, best.A);
    }

    private static int CountStaticTextured(int[] counts, int start, int end)
    {
        var sum = 0;
        for (var i = start; i < end; i++)
        {
            sum += counts[i];
        }

        return sum;
    }

    private static int MaxDiffFromColor(byte[] pixels, int pixelIndex, (byte B, byte G, byte R, byte A) color)
    {
        var idx = pixelIndex * 4;
        var db = Math.Abs(pixels[idx] - color.B);
        var dg = Math.Abs(pixels[idx + 1] - color.G);
        var dr = Math.Abs(pixels[idx + 2] - color.R);
        return Math.Max(db, Math.Max(dg, dr));
    }

    private static int MaxChannelDiff(byte[] a, byte[] b, int pixelIndex)
    {
        var idx = pixelIndex * 4;
        var db = Math.Abs(a[idx] - b[idx]);
        var dg = Math.Abs(a[idx + 1] - b[idx + 1]);
        var dr = Math.Abs(a[idx + 2] - b[idx + 2]);
        return Math.Max(db, Math.Max(dg, dr));
    }

    private static void FillRect(
        byte[] dst, int dstStride, int x, int y, int width, int height,
        (byte B, byte G, byte R, byte A) color)
    {
        for (var row = 0; row < height; row++)
        {
            var offset = (y + row) * dstStride + (x * 4);
            for (var col = 0; col < width; col++)
            {
                var px = offset + (col * 4);
                dst[px] = color.B;
                dst[px + 1] = color.G;
                dst[px + 2] = color.R;
                dst[px + 3] = color.A;
            }
        }
    }

    private static void CopyRegion(
        byte[] src, int srcStride, int srcX, int srcY,
        byte[] dst, int dstStride, int dstX, int dstY,
        int width, int height)
    {
        var copyBytes = checked(width * 4);
        for (var row = 0; row < height; row++)
        {
            var srcOffset = (srcY + row) * srcStride + (srcX * 4);
            var dstOffset = (dstY + row) * dstStride + (dstX * 4);
            Buffer.BlockCopy(src, srcOffset, dst, dstOffset, copyBytes);
        }
    }

    private static byte[] ExtractBgra32Pixels(BitmapSource frame)
    {
        var source = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private BitmapSource CreateFrozenBitmap(int width, int height, byte[] pixels)
    {
        var result = BitmapSource.Create(
            width,
            height,
            _dpiX,
            _dpiY,
            PixelFormats.Bgra32,
            null,
            pixels,
            checked(width * 4));
        result.Freeze();
        return result;
    }

    private sealed record PlacedFrame(byte[] Pixels, int X, int Y);

    private readonly record struct SeamRect(int Left, int Top, int Right, int Bottom);
}
