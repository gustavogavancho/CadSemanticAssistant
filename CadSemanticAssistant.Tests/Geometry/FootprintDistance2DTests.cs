using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class FootprintDistance2DTests
{
    [Fact]
    public void SeparatedCircles_ReturnSurfaceToSurfaceDistance()
    {
        WorldCircle2D first = new(new CadPoint2D(0, 0), 1000);
        WorldCircle2D second = new(new CadPoint2D(2500, 0), 1000);
        Assert.Equal(500, FootprintDistance2D.MinimumClearanceMm(first, second), 6);
        Assert.Equal(500, FootprintDistance2D.MinimumClearanceMm(second, first), 6);
    }

    [Fact]
    public void OverlappingAndTangentCircles_ReturnZero()
    {
        WorldCircle2D first = new(new CadPoint2D(0, 0), 1000);
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(first,
            new WorldCircle2D(new CadPoint2D(1900, 0), 1000)));
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(first,
            new WorldCircle2D(new CadPoint2D(2000, 0), 1000)));
    }

    [Fact]
    public void Rectangles_ComputeGapInsteadOfAabbOnly()
    {
        WorldPolygon2D first = Rectangle(0, 0, 4000, 1000);
        WorldPolygon2D second = Rectangle(4500, 0, 8500, 1000);
        Assert.Equal(500, FootprintDistance2D.MinimumClearanceMm(first, second), 6);
    }

    [Fact]
    public void CrossingPolygons_ReturnZero()
    {
        WorldPolygon2D first = Rectangle(0, 0, 4000, 1000);
        WorldPolygon2D second = Rectangle(3900, -1000, 4500, 2000);
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(first, second));
    }

    [Fact]
    public void ContainedPolygon_ReturnsZero()
    {
        WorldPolygon2D outer = Rectangle(0, 0, 10000, 10000);
        WorldPolygon2D inner = Rectangle(2000, 2000, 4000, 4000);
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(outer, inner));
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(inner, outer));
    }

    [Fact]
    public void CircleTangentToRack_ReturnsZero()
    {
        WorldPolygon2D rack = Rectangle(0, 0, 4000, 1000);
        WorldCircle2D machine = new(new CadPoint2D(5000, 500), 1000);
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(rack, machine));
    }

    [Fact]
    public void CircleOutsideRack_ReturnsActualGap()
    {
        WorldPolygon2D rack = Rectangle(0, 0, 4000, 1000);
        WorldCircle2D machine = new(new CadPoint2D(5100, 500), 1000);
        Assert.Equal(100, FootprintDistance2D.MinimumClearanceMm(rack, machine), 6);
    }

    [Fact]
    public void MachineInsideRack_ReturnsZero()
    {
        WorldPolygon2D rack = Rectangle(0, 0, 4000, 1000);
        WorldCircle2D machine = new(new CadPoint2D(2000, 500), 100);
        Assert.Equal(0, FootprintDistance2D.MinimumClearanceMm(machine, rack));
    }

    [Fact]
    public void OverlappingBoundingBoxes_DoNotMeanGeometricCollision()
    {
        WorldPolygon2D rack = Rectangle(0, 0, 4000, 1000);
        WorldCircle2D machine = new(new CadPoint2D(4900, 1700), 1000);
        double expected = Math.Sqrt(900 * 900 + 700 * 700) - 1000;
        Assert.Equal(expected, FootprintDistance2D.MinimumClearanceMm(rack, machine), 6);
        Assert.True(machine.Bounds.MinX < rack.Bounds.MaxX);
        Assert.True(machine.Bounds.MinY < rack.Bounds.MaxY);
    }

    [Fact]
    public void ConcavePolygonNotch_DoesNotProduceFalsePositive()
    {
        WorldPolygon2D lShape = new([
            new CadPoint2D(0, 0), new CadPoint2D(4, 0), new CadPoint2D(4, 1),
            new CadPoint2D(1, 1), new CadPoint2D(1, 4), new CadPoint2D(0, 4)]);
        WorldCircle2D circleInNotch = new(new CadPoint2D(3, 3), 0.5);
        Assert.Equal(1.5, FootprintDistance2D.MinimumClearanceMm(lShape, circleInNotch), 6);
    }

    private static WorldPolygon2D Rectangle(double left, double bottom, double right, double top)
    {
        return new WorldPolygon2D([
            new CadPoint2D(left, bottom), new CadPoint2D(right, bottom),
            new CadPoint2D(right, top), new CadPoint2D(left, top)]);
    }
}
