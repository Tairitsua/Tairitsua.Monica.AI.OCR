using System.Collections.ObjectModel;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Identifies a point in the enclosing page result's coordinate space.</summary>
public readonly record struct OcrPoint
{
    /// <summary>Creates a validated point.</summary>
    public OcrPoint(double x, double y)
    {
        if (!double.IsFinite(x))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "OCR points must contain finite coordinates.");
        }

        if (!double.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(y), "OCR points must contain finite coordinates.");
        }

        X = x;
        Y = y;
    }

    /// <summary>Gets the horizontal coordinate.</summary>
    public double X { get; }

    /// <summary>Gets the vertical coordinate.</summary>
    public double Y { get; }
}

/// <summary>Represents an axis-aligned bound in a page coordinate space.</summary>
public readonly record struct OcrBoundingBox
{
    /// <summary>Creates validated bounds.</summary>
    public OcrBoundingBox(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "OCR bounds must contain finite coordinates.");
        }

        if (!double.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(y), "OCR bounds must contain finite coordinates.");
        }

        if (!double.IsFinite(width) || width < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "OCR bound widths must be finite and non-negative.");
        }

        if (!double.IsFinite(height) || height < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "OCR bound heights must be finite and non-negative.");
        }

        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the left coordinate.</summary>
    public double X { get; }

    /// <summary>Gets the top coordinate.</summary>
    public double Y { get; }

    /// <summary>Gets the width.</summary>
    public double Width { get; }

    /// <summary>Gets the height.</summary>
    public double Height { get; }
}

/// <summary>Represents an arbitrary, non-degenerate polygon in page coordinates.</summary>
public sealed class OcrPolygon
{
    /// <summary>Creates a validated polygon with at least three distinct vertices.</summary>
    public OcrPolygon(IEnumerable<OcrPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var snapshot = points.Take(OcrResultLimits.MaximumPolygonVertices + 1).ToArray();
        if (snapshot.Length > OcrResultLimits.MaximumPolygonVertices)
        {
            throw new ArgumentException(
                $"OCR polygons cannot exceed {OcrResultLimits.MaximumPolygonVertices} vertices.",
                nameof(points));
        }

        if (snapshot.Length < 3 || snapshot.Distinct().Count() != snapshot.Length)
        {
            throw new ArgumentException("An OCR polygon requires at least three unique points.", nameof(points));
        }

        EnsureSimplePolygon(snapshot, nameof(points));

        var twiceArea = 0d;
        for (var index = 0; index < snapshot.Length; index++)
        {
            var current = snapshot[index];
            var next = snapshot[(index + 1) % snapshot.Length];
            twiceArea += (current.X * next.Y) - (next.X * current.Y);
        }

        if (!double.IsFinite(twiceArea) || Math.Abs(twiceArea) <= double.Epsilon)
        {
            throw new ArgumentException("An OCR polygon must enclose a non-zero finite area.", nameof(points));
        }

        var minimumX = snapshot.Min(static point => point.X);
        var maximumX = snapshot.Max(static point => point.X);
        var minimumY = snapshot.Min(static point => point.Y);
        var maximumY = snapshot.Max(static point => point.Y);
        Points = new ReadOnlyCollection<OcrPoint>(snapshot);
        Bounds = new OcrBoundingBox(minimumX, minimumY, maximumX - minimumX, maximumY - minimumY);
    }

    /// <summary>Gets vertices in provider-reported winding order.</summary>
    public IReadOnlyList<OcrPoint> Points { get; }

    /// <summary>Gets the polygon's computed axis-aligned bounds.</summary>
    public OcrBoundingBox Bounds { get; }

    private static void EnsureSimplePolygon(OcrPoint[] points, string parameterName)
    {
        for (var first = 0; first < points.Length; first++)
        {
            var firstNext = (first + 1) % points.Length;
            for (var second = first + 1; second < points.Length; second++)
            {
                var secondNext = (second + 1) % points.Length;
                var adjacent = first == second || firstNext == second || secondNext == first;
                if (!adjacent && SegmentsIntersect(
                        points[first],
                        points[firstNext],
                        points[second],
                        points[secondNext]))
                {
                    throw new ArgumentException("OCR polygons cannot self-intersect.", parameterName);
                }
            }
        }
    }

    private static bool SegmentsIntersect(OcrPoint firstStart, OcrPoint firstEnd, OcrPoint secondStart, OcrPoint secondEnd)
    {
        var firstOrientation = Orientation(firstStart, firstEnd, secondStart);
        var secondOrientation = Orientation(firstStart, firstEnd, secondEnd);
        var thirdOrientation = Orientation(secondStart, secondEnd, firstStart);
        var fourthOrientation = Orientation(secondStart, secondEnd, firstEnd);

        if (firstOrientation != secondOrientation && thirdOrientation != fourthOrientation)
        {
            return true;
        }

        return firstOrientation == 0 && IsOnSegment(firstStart, secondStart, firstEnd) ||
               secondOrientation == 0 && IsOnSegment(firstStart, secondEnd, firstEnd) ||
               thirdOrientation == 0 && IsOnSegment(secondStart, firstStart, secondEnd) ||
               fourthOrientation == 0 && IsOnSegment(secondStart, firstEnd, secondEnd);
    }

    private static int Orientation(OcrPoint start, OcrPoint end, OcrPoint point)
    {
        var crossProduct = ((end.X - start.X) * (point.Y - start.Y)) -
                           ((end.Y - start.Y) * (point.X - start.X));
        return crossProduct switch
        {
            > 0d => 1,
            < 0d => -1,
            _ => 0
        };
    }

    private static bool IsOnSegment(OcrPoint start, OcrPoint point, OcrPoint end) =>
        point.X >= Math.Min(start.X, end.X) &&
        point.X <= Math.Max(start.X, end.X) &&
        point.Y >= Math.Min(start.Y, end.Y) &&
        point.Y <= Math.Max(start.Y, end.Y);
}

/// <summary>Identifies the pixel dimensions of a rasterized OCR page.</summary>
public readonly record struct OcrRasterSize
{
    /// <summary>Creates validated positive raster dimensions.</summary>
    public OcrRasterSize(int width, int height)
    {
        if (width is <= 0 or > OcrResultLimits.MaximumRasterDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                $"OCR raster widths must be between 1 and {OcrResultLimits.MaximumRasterDimension} pixels.");
        }

        if (height is <= 0 or > OcrResultLimits.MaximumRasterDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(height),
                height,
                $"OCR raster heights must be between 1 and {OcrResultLimits.MaximumRasterDimension} pixels.");
        }

        if ((long)width * height > OcrResultLimits.MaximumRasterPixels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                $"OCR rasters cannot exceed {OcrResultLimits.MaximumRasterPixels} decoded pixels.");
        }

        Width = width;
        Height = height;
    }

    /// <summary>Gets the raster width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the raster height in pixels.</summary>
    public int Height { get; }
}

/// <summary>Identifies the raster plane in which page geometry is measured.</summary>
public enum OcrCoordinateSpaceKind
{
    /// <summary>Coordinates refer directly to the processor's rasterization of the input page.</summary>
    InputRasterPixels,

    /// <summary>Coordinates refer to a rotated, unwarped, or otherwise processor-generated page.</summary>
    ProcessorAlignedPixels
}

/// <summary>Describes the required pixel extent used by every element on one page.</summary>
public sealed record OcrCoordinateSpace
{
    private OcrCoordinateSpace(OcrCoordinateSpaceKind kind, OcrRasterSize extent)
    {
        Kind = kind;
        Extent = extent;
    }

    /// <summary>Gets the raster plane represented by this coordinate space.</summary>
    public OcrCoordinateSpaceKind Kind { get; }

    /// <summary>Gets the required coordinate extent.</summary>
    public OcrRasterSize Extent { get; }

    /// <summary>Creates a coordinate space identical to the processor's rasterized input page.</summary>
    public static OcrCoordinateSpace InputRaster(OcrRasterSize extent) =>
        new(OcrCoordinateSpaceKind.InputRasterPixels, ValidateExtent(extent));

    /// <summary>Creates a coordinate space aligned with a processor-returned page visual.</summary>
    public static OcrCoordinateSpace ProcessorAligned(OcrRasterSize extent) =>
        new(OcrCoordinateSpaceKind.ProcessorAlignedPixels, ValidateExtent(extent));

    private static OcrRasterSize ValidateExtent(OcrRasterSize extent)
    {
        if (extent.Width <= 0 || extent.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(extent), "OCR coordinate extents must be positive.");
        }

        return extent;
    }
}

internal static class OcrGeometryValidation
{
    internal static void ValidatePolygonWithin(OcrPolygon polygon, OcrCoordinateSpace coordinateSpace, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        ArgumentNullException.ThrowIfNull(coordinateSpace);
        if (polygon.Points.Any(point =>
                point.X < 0d || point.Y < 0d ||
                point.X > coordinateSpace.Extent.Width ||
                point.Y > coordinateSpace.Extent.Height))
        {
            throw new ArgumentException("OCR geometry must stay inside its declared coordinate extent.", parameterName);
        }
    }
}
