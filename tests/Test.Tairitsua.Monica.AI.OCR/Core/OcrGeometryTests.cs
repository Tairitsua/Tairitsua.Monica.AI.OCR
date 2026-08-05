using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrGeometryTests
{
    [Theory]
    [InlineData(double.NaN, 0d)]
    [InlineData(0d, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 0d)]
    public void PointRejectsNonFiniteCoordinates(double x, double y)
    {
        var act = () => new OcrPoint(x, y);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 10)]
    [InlineData(10, -1)]
    public void RasterSizeRejectsNonPositiveDimensions(int width, int height)
    {
        var act = () => new OcrRasterSize(width, height);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void InputCoordinateSpaceRequiresValidExtent()
    {
        var act = () => OcrCoordinateSpace.InputRaster(default);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void PolygonSupportsMoreThanFourPointsAndComputesBounds()
    {
        var polygon = new OcrPolygon([
            new OcrPoint(10, 10),
            new OcrPoint(30, 5),
            new OcrPoint(60, 20),
            new OcrPoint(50, 50),
            new OcrPoint(15, 45)
        ]);

        polygon.Points.Should().HaveCount(5);
        polygon.Bounds.Should().Be(new OcrBoundingBox(10, 5, 50, 45));
    }

    [Fact]
    public void PolygonRejectsVertexCountsBeforeQuadraticValidation()
    {
        var points = Enumerable.Range(0, OcrResultLimits.MaximumPolygonVertices + 1)
            .Select(index =>
            {
                var angle = index * Math.Tau / (OcrResultLimits.MaximumPolygonVertices + 1);
                return new OcrPoint(100d + 90d * Math.Cos(angle), 100d + 90d * Math.Sin(angle));
            });

        var act = () => new OcrPolygon(points);

        act.Should().Throw<ArgumentException>().WithMessage("*vertices*");
    }

    [Theory]
    [InlineData(16385, 1)]
    [InlineData(10000, 10000)]
    public void RasterSizeRejectsUnsafeDecodedDimensions(int width, int height)
    {
        var act = () => new OcrRasterSize(width, height);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void PolygonRejectsSelfIntersectionEvenWhenShoelaceAreaIsNonZero()
    {
        var act = () => new OcrPolygon([
            new OcrPoint(0, 0),
            new OcrPoint(4, 4),
            new OcrPoint(0, 5),
            new OcrPoint(5, 0),
            new OcrPoint(5, 5)
        ]);

        act.Should().Throw<ArgumentException>().WithMessage("*self-intersect*");
    }

    [Fact]
    public void PageRejectsPolygonOutsideRequiredCoordinateExtent()
    {
        var act = () => new OcrRecognitionPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            [
                new OcrTextRegion(
                    "outside",
                    "text",
                    new OcrPolygon([
                        new OcrPoint(90, 10),
                        new OcrPoint(110, 10),
                        new OcrPoint(110, 30),
                        new OcrPoint(90, 30)
                    ]))
            ]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ProcessorAlignedCoordinateSpaceRequiresExtent()
    {
        var coordinateSpace = OcrCoordinateSpace.ProcessorAligned(new OcrRasterSize(1200, 800));

        coordinateSpace.Kind.Should().Be(OcrCoordinateSpaceKind.ProcessorAlignedPixels);
        coordinateSpace.Extent.Should().Be(new OcrRasterSize(1200, 800));
    }
}
