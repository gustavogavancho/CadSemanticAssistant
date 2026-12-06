using System.Collections.ObjectModel;

namespace CadSemanticAssistant.Domain.Geometry;

/// <summary>2D point expressed in WCS millimetres.</summary>
public readonly record struct CadPoint2D(double XMm, double YMm)
{
    public bool IsFinite => double.IsFinite(XMm) && double.IsFinite(YMm);
}

/// <summary>Rigid 2D transform: local coordinates are rotated about (0,0), then translated.</summary>
public readonly record struct CadPose2D(CadPoint2D OriginMm, double RotationRadians);

/// <summary>Input geometry for one EXISTING or PROPOSED reference; Key is a stable snapshot ID, not necessarily INSTANCE_CODE.</summary>
public sealed class CadBlockPlacement2D
{
    public required string Key { get; init; }
    public required string BlockName { get; init; }
    public CadPose2D Pose { get; init; }
}

public readonly record struct CadBounds2D(double MinX, double MinY, double MaxX, double MaxY)
{
    public double WidthMm => MaxX - MinX;
    public double HeightMm => MaxY - MinY;
    public CadPoint2D CenterMm => new((MinX + MaxX) / 2.0, (MinY + MaxY) / 2.0);
}

/// <summary>Immutable world-space footprint; never a DWG object or a modification request.</summary>
public abstract class WorldFootprint2D
{
    public abstract CadBounds2D Bounds { get; }
}

public sealed class WorldPolygon2D : WorldFootprint2D
{
    public WorldPolygon2D(IEnumerable<CadPoint2D> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        CadPoint2D[] copy = vertices.ToArray();
        if (copy.Length < 3 || copy.Any(point => !point.IsFinite))
        {
            throw new ArgumentException("Polygon requires at least three finite vertices.", nameof(vertices));
        }

        Vertices = Array.AsReadOnly(copy);
        Bounds = new CadBounds2D(copy.Min(point => point.XMm), copy.Min(point => point.YMm),
            copy.Max(point => point.XMm), copy.Max(point => point.YMm));
    }

    public ReadOnlyCollection<CadPoint2D> Vertices { get; }
    public override CadBounds2D Bounds { get; }
}

public sealed class WorldCircle2D : WorldFootprint2D
{
    public WorldCircle2D(CadPoint2D centerMm, double radiusMm)
    {
        if (!centerMm.IsFinite || !double.IsFinite(radiusMm) || radiusMm <= 0)
        {
            throw new ArgumentException("Circle requires a finite center and positive radius.");
        }

        CenterMm = centerMm;
        RadiusMm = radiusMm;
        Bounds = new CadBounds2D(centerMm.XMm - radiusMm, centerMm.YMm - radiusMm,
            centerMm.XMm + radiusMm, centerMm.YMm + radiusMm);
    }

    public CadPoint2D CenterMm { get; }
    public double RadiusMm { get; }
    public override CadBounds2D Bounds { get; }
}
