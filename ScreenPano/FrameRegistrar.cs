using OpenCvSharp;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPano;

public sealed record FrameRegistration(
    bool IsAccepted,
    double MovementX,
    double MovementY,
    double Confidence,
    string? RejectionReason);

public sealed class FrameRegistrar
{
    private const double MinimumCorrelation = 0.25;
    private const double MinimumTileResponse = 0.12;
    private const double MaximumUnambiguousMovement = 0.45;
    private const int MaximumRegistrationDimension = 720;
    private const double NoMovementThreshold = 2.5;
    private const int DiffThreshold = 6;
    private const int RefinementRadius = 4;

    public FrameRegistration Register(BitmapSource previous, BitmapSource current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        if (previous.PixelWidth != current.PixelWidth || previous.PixelHeight != current.PixelHeight)
        {
            return Reject("Frame dimensions changed.");
        }

        using var previousGray = ToGrayscale(previous);
        using var currentGray = ToGrayscale(current);

        Cv2.MeanStdDev(previousGray, out _, out var previousDeviation);
        Cv2.MeanStdDev(currentGray, out _, out var currentDeviation);
        if (previousDeviation.Val0 < 2 || currentDeviation.Val0 < 2)
        {
            return Reject("The frames do not contain enough visual detail to estimate movement.");
        }

        using var absDiff = new Mat();
        Cv2.Absdiff(previousGray, currentGray, absDiff);
        using var changedMask = new Mat();
        Cv2.Threshold(absDiff, changedMask, DiffThreshold, 255, ThresholdTypes.Binary);

        if (Cv2.CountNonZero(changedMask) == 0)
        {
            return new FrameRegistration(true, 0, 0, 1.0, null);
        }

        var width = previousGray.Cols;
        var height = previousGray.Rows;
        var grid = AnalyzeMotionGrid(previousGray, changedMask);

        var activeBounds = grid.HasActiveRegion
            ? grid.ActiveBounds
            : new Rect(0, 0, width, height);

        if (activeBounds.Width < 24 || activeBounds.Height < 24)
        {
            activeBounds = new Rect(0, 0, width, height);
        }

        using var staticPixelMask = BuildStaticTexturedMask(grid, width, height);
        var candidates = CollectShiftCandidates(previousGray, currentGray, staticPixelMask, activeBounds, grid);
        if (candidates.Count == 0)
        {
            return Reject("The frames do not contain enough stable visual detail to align confidently.");
        }

        var best = EvaluateCandidates(previousGray, currentGray, absDiff, staticPixelMask, activeBounds, candidates);
        if (best is null)
        {
            return Reject("The frames do not contain enough stable visual detail to align confidently.");
        }

        if (best.IsTooLarge)
        {
            return Reject("The movement is too large to determine the overlap unambiguously.", best.Confidence);
        }

        if (!best.IsAccepted)
        {
            return Reject("The frames do not contain enough stable visual detail to align confidently.", best.Confidence);
        }

        var movementX = Math.Abs(best.ShiftX) < NoMovementThreshold ? 0 : -best.ShiftX;
        var movementY = Math.Abs(best.ShiftY) < NoMovementThreshold ? 0 : -best.ShiftY;
        return new FrameRegistration(true, movementX, movementY, best.Confidence, null);
    }

    private static MotionGridInfo AnalyzeMotionGrid(Mat previousGray, Mat changedMask)
    {
        var width = previousGray.Cols;
        var height = previousGray.Rows;
        var cols = Math.Clamp(width / 24, 4, 24);
        var rows = Math.Clamp(height / 24, 4, 24);

        using var blurred = new Mat();
        using var highPass = new Mat();
        using var textureMask = new Mat();
        Cv2.GaussianBlur(previousGray, blurred, new Size(5, 5), 0);
        Cv2.Absdiff(previousGray, blurred, highPass);
        Cv2.Threshold(highPass, textureMask, 6, 255, ThresholdTypes.Binary);

        using var changedGrid = new Mat();
        using var textureGrid = new Mat();
        Cv2.Resize(changedMask, changedGrid, new Size(cols, rows), interpolation: InterpolationFlags.Area);
        Cv2.Resize(textureMask, textureGrid, new Size(cols, rows), interpolation: InterpolationFlags.Area);

        var isActive = new bool[rows, cols];
        var isStaticTextured = new bool[rows, cols];
        var rawActive = new bool[rows, cols];

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var changedRatio = changedGrid.At<byte>(r, c) / 255.0;
                var textureRatio = textureGrid.At<byte>(r, c) / 255.0;
                if (changedRatio >= 0.025)
                {
                    rawActive[r, c] = true;
                }
                else if (changedRatio <= 0.015 && textureRatio >= 0.025)
                {
                    isStaticTextured[r, c] = true;
                }
            }
        }

        // Require at least one 4-neighbor active cell (unless only 1 cell changed overall)
        // so an isolated hover/status dot inside a static sidebar doesn't widen ActiveBounds.
        var minCol = cols;
        var minRow = rows;
        var maxCol = -1;
        var maxRow = -1;
        var activeCellCount = 0;
        var rawCount = 0;
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                if (rawActive[r, c]) rawCount++;

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                if (!rawActive[r, c]) continue;
                var hasNeighbor = rawCount <= 2 ||
                    (r > 0 && rawActive[r - 1, c]) ||
                    (r + 1 < rows && rawActive[r + 1, c]) ||
                    (c > 0 && rawActive[r, c - 1]) ||
                    (c + 1 < cols && rawActive[r, c + 1]);
                if (!hasNeighbor)
                {
                    isStaticTextured[r, c] = true;
                    continue;
                }

                isActive[r, c] = true;
                activeCellCount++;
                minCol = Math.Min(minCol, c);
                minRow = Math.Min(minRow, r);
                maxCol = Math.Max(maxCol, c);
                maxRow = Math.Max(maxRow, r);
            }
        }

        if (activeCellCount == 0)
        {
            return new MotionGridInfo(cols, rows, false, new Rect(0, 0, width, height), isActive, isStaticTextured);
        }

        // Expand slightly by half a cell to avoid clipping moving borders
        var cellW = (double)width / cols;
        var cellH = (double)height / rows;
        var padX = (int)Math.Ceiling(cellW * 0.5);
        var padY = (int)Math.Ceiling(cellH * 0.5);
        var left = Math.Max(0, (int)Math.Floor(minCol * cellW) - padX);
        var top = Math.Max(0, (int)Math.Floor(minRow * cellH) - padY);
        var right = Math.Min(width, (int)Math.Ceiling((maxCol + 1) * cellW) + padX);
        var bottom = Math.Min(height, (int)Math.Ceiling((maxRow + 1) * cellH) + padY);

        return new MotionGridInfo(cols, rows, true, new Rect(left, top, right - left, bottom - top),
            isActive, isStaticTextured);
    }

    private static Mat BuildStaticTexturedMask(MotionGridInfo grid, int width, int height)
    {
        using var tiny = new Mat(grid.Rows, grid.Cols, MatType.CV_8UC1, Scalar.All(0));
        var hasStatic = false;
        for (var r = 0; r < grid.Rows; r++)
        {
            for (var c = 0; c < grid.Cols; c++)
            {
                if (grid.IsStaticTextured[r, c])
                {
                    tiny.Set(r, c, (byte)255);
                    hasStatic = true;
                }
            }
        }

        var full = new Mat(height, width, MatType.CV_8UC1, Scalar.All(0));
        if (hasStatic)
        {
            Cv2.Resize(tiny, full, new Size(width, height), interpolation: InterpolationFlags.Nearest);
        }

        return full;
    }

    private static List<ShiftVote> CollectShiftCandidates(
        Mat previousGray,
        Mat currentGray,
        Mat staticPixelMask,
        Rect activeBounds,
        MotionGridInfo grid)
    {
        var votes = new List<ShiftVote>();

        // 1. Active bounding region phase correlation (with static textured blocks zeroed out)
        var activeVote = EstimateRegionShift(previousGray, currentGray, staticPixelMask, activeBounds);
        if (activeVote is not null)
        {
            votes.Add(activeVote);
        }

        // 2. Overlapping tile votes inside activeBounds (3x3 or 2x2 depending on dimensions)
        var tileCols = activeBounds.Width >= 240 ? 3 : 2;
        var tileRows = activeBounds.Height >= 240 ? 3 : 2;
        var tileW = Math.Max(48, (int)(activeBounds.Width * 0.55));
        var tileH = Math.Max(48, (int)(activeBounds.Height * 0.55));

        if (tileW < activeBounds.Width || tileH < activeBounds.Height)
        {
            for (var tr = 0; tr < tileRows; tr++)
            {
                var y = tileRows == 1
                    ? activeBounds.Y
                    : activeBounds.Y + (int)Math.Round((activeBounds.Height - tileH) * (tr / (double)(tileRows - 1)));
                var h = Math.Min(tileH, activeBounds.Bottom - y);
                for (var tc = 0; tc < tileCols; tc++)
                {
                    var x = tileCols == 1
                        ? activeBounds.X
                        : activeBounds.X + (int)Math.Round((activeBounds.Width - tileW) * (tc / (double)(tileCols - 1)));
                    var w = Math.Min(tileW, activeBounds.Right - x);
                    if (w < 32 || h < 32)
                    {
                        continue;
                    }

                    var tileRect = new Rect(x, y, w, h);
                    if (!TileHasActiveMotion(tileRect, grid, previousGray.Cols, previousGray.Rows))
                    {
                        continue;
                    }

                    var vote = EstimateRegionShift(previousGray, currentGray, staticPixelMask, tileRect);
                    if (vote is not null)
                    {
                        votes.Add(vote);
                    }
                }
            }
        }

        if (votes.Count == 0)
        {
            return votes;
        }

        // Cluster votes within +-3.5 px and prioritize non-zero clusters over (0, 0) static pull
        var clusters = ClusterVotes(votes);
        var ordered = clusters
            .OrderByDescending(c => c.IsNonZero ? 1 : 0)
            .ThenByDescending(c => c.Count)
            .ThenByDescending(c => c.TotalResponse)
            .Take(3)
            .Select(c => new ShiftVote(c.MedianX, c.MedianY, c.TotalResponse / c.Count))
            .ToList();

        return ordered;
    }

    private static bool TileHasActiveMotion(Rect tile, MotionGridInfo grid, int fullWidth, int fullHeight)
    {
        var c0 = Math.Clamp((int)Math.Floor(tile.Left * grid.Cols / (double)fullWidth), 0, grid.Cols - 1);
        var c1 = Math.Clamp((int)Math.Ceiling(tile.Right * grid.Cols / (double)fullWidth) - 1, 0, grid.Cols - 1);
        var r0 = Math.Clamp((int)Math.Floor(tile.Top * grid.Rows / (double)fullHeight), 0, grid.Rows - 1);
        var r1 = Math.Clamp((int)Math.Ceiling(tile.Bottom * grid.Rows / (double)fullHeight) - 1, 0, grid.Rows - 1);

        for (var r = r0; r <= r1; r++)
        {
            for (var c = c0; c <= c1; c++)
            {
                if (grid.IsActive[r, c])
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ShiftVote? EstimateRegionShift(Mat previousGray, Mat currentGray, Mat staticPixelMask, Rect roi)
    {
        using var prevRoi = new Mat(previousGray, roi);
        using var currRoi = new Mat(currentGray, roi);
        using var maskRoi = new Mat(staticPixelMask, roi);

        Cv2.MeanStdDev(prevRoi, out var prevMean, out var prevStd);
        Cv2.MeanStdDev(currRoi, out var currMean, out var currStd);
        if (prevStd.Val0 < 2.0 || currStd.Val0 < 2.0)
        {
            return null;
        }

        var regW = Math.Min(roi.Width, MaximumRegistrationDimension);
        var regH = Math.Min(roi.Height, MaximumRegistrationDimension);
        var scaleX = (double)roi.Width / regW;
        var scaleY = (double)roi.Height / regH;

        using var prevScaled = new Mat();
        using var currScaled = new Mat();
        using var maskScaled = new Mat();
        Cv2.Resize(prevRoi, prevScaled, new Size(regW, regH), interpolation: InterpolationFlags.Area);
        Cv2.Resize(currRoi, currScaled, new Size(regW, regH), interpolation: InterpolationFlags.Area);
        Cv2.Resize(maskRoi, maskScaled, new Size(regW, regH), interpolation: InterpolationFlags.Nearest);

        using var prevFloat = new Mat();
        using var currFloat = new Mat();
        prevScaled.ConvertTo(prevFloat, MatType.CV_32FC1);
        currScaled.ConvertTo(currFloat, MatType.CV_32FC1);

        // Zero-center and suppress static-textured pixels so they cannot form a false (0,0) peak
        Cv2.Subtract(prevFloat, prevMean, prevFloat);
        Cv2.Subtract(currFloat, currMean, currFloat);
        prevFloat.SetTo(Scalar.All(0), maskScaled);
        currFloat.SetTo(Scalar.All(0), maskScaled);

        using var window = new Mat();
        Cv2.CreateHanningWindow(window, prevFloat.Size(), MatType.CV_32FC1);

        var shift = Cv2.PhaseCorrelate(prevFloat, currFloat, window, out var response);
        if (!double.IsFinite(shift.X) || !double.IsFinite(shift.Y) || !double.IsFinite(response))
        {
            return null;
        }

        if (response < MinimumTileResponse)
        {
            return null;
        }

        return new ShiftVote(shift.X * scaleX, shift.Y * scaleY, response);
    }

    private static List<VoteCluster> ClusterVotes(List<ShiftVote> votes)
    {
        var clusters = new List<List<ShiftVote>>();
        foreach (var vote in votes)
        {
            List<ShiftVote>? matched = null;
            foreach (var cluster in clusters)
            {
                var rep = cluster[0];
                if (Math.Abs(rep.ShiftX - vote.ShiftX) <= 3.5 && Math.Abs(rep.ShiftY - vote.ShiftY) <= 3.5)
                {
                    matched = cluster;
                    break;
                }
            }

            if (matched is not null)
            {
                matched.Add(vote);
            }
            else
            {
                clusters.Add([vote]);
            }
        }

        return clusters.Select(c =>
        {
            var xs = c.Select(v => v.ShiftX).OrderBy(x => x).ToList();
            var ys = c.Select(v => v.ShiftY).OrderBy(y => y).ToList();
            var medianX = xs[xs.Count / 2];
            var medianY = ys[ys.Count / 2];
            var isNonZero = Math.Abs(medianX) >= 2.0 || Math.Abs(medianY) >= 2.0;
            return new VoteCluster(medianX, medianY, c.Count, c.Sum(v => v.Response), isNonZero);
        }).ToList();
    }

    private static CandidateEvaluation? EvaluateCandidates(
        Mat previousGray,
        Mat currentGray,
        Mat absDiffAtZero,
        Mat staticPixelMask,
        Rect activeBounds,
        List<ShiftVote> candidates)
    {
        CandidateEvaluation? best = null;
        var maxShiftX = activeBounds.Width * MaximumUnambiguousMovement;
        var maxShiftY = activeBounds.Height * MaximumUnambiguousMovement;

        foreach (var candidate in candidates)
        {
            if (Math.Abs(candidate.ShiftX) > maxShiftX || Math.Abs(candidate.ShiftY) > maxShiftY)
            {
                best ??= new CandidateEvaluation(false, true, candidate.ShiftX, candidate.ShiftY, candidate.Response);
                continue;
            }

            var refined = RefineAndVerifyCandidate(
                previousGray, currentGray, absDiffAtZero, staticPixelMask, activeBounds, candidate);
            if (refined is null)
            {
                continue;
            }

            if (Math.Abs(refined.ShiftX) > maxShiftX || Math.Abs(refined.ShiftY) > maxShiftY)
            {
                if (best is null || !best.IsAccepted)
                {
                    best = new CandidateEvaluation(false, true, refined.ShiftX, refined.ShiftY, refined.Confidence);
                }
                continue;
            }

            if (refined.IsAccepted && (best is null || !best.IsAccepted || refined.Confidence > best.Confidence))
            {
                best = refined;
            }
            else if (best is null)
            {
                best = refined;
            }
        }

        return best;
    }

    private static CandidateEvaluation? RefineAndVerifyCandidate(
        Mat previousGray,
        Mat currentGray,
        Mat absDiffAtZero,
        Mat staticPixelMask,
        Rect activeBounds,
        ShiftVote candidate)
    {
        var roundSx = (int)Math.Round(candidate.ShiftX);
        var roundSy = (int)Math.Round(candidate.ShiftY);

        var radius = Math.Min(RefinementRadius, Math.Min(activeBounds.Width, activeBounds.Height) / 8);
        var templateLeft = Math.Max(activeBounds.Left, activeBounds.Left - roundSx) + radius;
        var templateTop = Math.Max(activeBounds.Top, activeBounds.Top - roundSy) + radius;
        var templateRight = Math.Min(activeBounds.Right, activeBounds.Right - roundSx) - radius;
        var templateBottom = Math.Min(activeBounds.Bottom, activeBounds.Bottom - roundSy) - radius;

        var templateW = templateRight - templateLeft;
        var templateH = templateBottom - templateTop;
        if (templateW < 16 || templateH < 16)
        {
            return null;
        }

        var templateRect = new Rect(templateLeft, templateTop, templateW, templateH);
        var searchRect = new Rect(
            templateLeft + roundSx - radius,
            templateTop + roundSy - radius,
            templateW + (radius * 2),
            templateH + (radius * 2));

        using var prevTemplate = new Mat(previousGray, templateRect);
        using var currSearch = new Mat(currentGray, searchRect);
        using var staticRoi = new Mat(staticPixelMask, templateRect);

        Cv2.MeanStdDev(prevTemplate, out _, out var templateStd);
        if (templateStd.Val0 < 2.0)
        {
            return null;
        }

        using var activeMask = new Mat();
        Cv2.BitwiseNot(staticRoi, activeMask);
        var activePixels = Cv2.CountNonZero(activeMask);
        var useMask = activePixels > (templateW * templateH * 0.1) && activePixels < (templateW * templateH);

        using var matchResult = new Mat();
        if (useMask)
        {
            Cv2.MatchTemplate(currSearch, prevTemplate, matchResult, TemplateMatchModes.CCoeffNormed, activeMask);
        }
        else
        {
            Cv2.MatchTemplate(currSearch, prevTemplate, matchResult, TemplateMatchModes.CCoeffNormed);
        }

        Cv2.MinMaxLoc(matchResult, out _, out var maxCorr, out _, out var maxLoc);
        if (!double.IsFinite(maxCorr))
        {
            return null;
        }

        var refinedSx = roundSx - radius + maxLoc.X;
        var refinedSy = roundSy - radius + maxLoc.Y;

        if (maxCorr < MinimumCorrelation)
        {
            return new CandidateEvaluation(false, false, refinedSx, refinedSy, maxCorr);
        }

        // If non-zero shift, verify that active pixels actually match better at (refinedSx, refinedSy) than at (0, 0)
        if (Math.Abs(refinedSx) >= NoMovementThreshold || Math.Abs(refinedSy) >= NoMovementThreshold)
        {
            var shiftedRect = new Rect(templateLeft + refinedSx, templateTop + refinedSy, templateW, templateH);
            using var currShifted = new Mat(currentGray, shiftedRect);
            using var zeroDiffRoi = new Mat(absDiffAtZero, templateRect);
            using var shiftedDiff = new Mat();
            Cv2.Absdiff(prevTemplate, currShifted, shiftedDiff);

            // Compare error on active pixels (excluding static-masked blocks)
            var zeroMeanErr = useMask
                ? Cv2.Mean(zeroDiffRoi, activeMask).Val0
                : Cv2.Mean(zeroDiffRoi).Val0;
            var shiftedMeanErr = useMask
                ? Cv2.Mean(shiftedDiff, activeMask).Val0
                : Cv2.Mean(shiftedDiff).Val0;

            if (zeroMeanErr > 0.5 && shiftedMeanErr >= zeroMeanErr * 0.85)
            {
                return new CandidateEvaluation(false, false, refinedSx, refinedSy, maxCorr);
            }
        }

        return new CandidateEvaluation(true, false, refinedSx, refinedSy, maxCorr);
    }

    private static Mat ToGrayscale(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(converted.PixelWidth * 4);
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);

        var pinnedPixels = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var bgra = Mat.FromPixelData(converted.PixelHeight, converted.PixelWidth, MatType.CV_8UC4,
                pinnedPixels.AddrOfPinnedObject(), stride);
            var grayscale = new Mat();
            Cv2.CvtColor(bgra, grayscale, ColorConversionCodes.BGRA2GRAY);
            return grayscale;
        }
        finally
        {
            pinnedPixels.Free();
        }
    }

    private static FrameRegistration Reject(string reason, double confidence = 0) =>
        new(false, 0, 0, confidence, reason);

    private sealed record MotionGridInfo(
        int Cols,
        int Rows,
        bool HasActiveRegion,
        Rect ActiveBounds,
        bool[,] IsActive,
        bool[,] IsStaticTextured);

    private sealed record ShiftVote(double ShiftX, double ShiftY, double Response);

    private sealed record VoteCluster(double MedianX, double MedianY, int Count, double TotalResponse, bool IsNonZero);

    private sealed record CandidateEvaluation(bool IsAccepted, bool IsTooLarge, double ShiftX, double ShiftY, double Confidence);
}
