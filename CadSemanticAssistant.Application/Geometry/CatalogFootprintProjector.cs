using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>Projects the catalog's local polygon/circle onto the WCS-XY plane (millimetres, radians).</summary>
public static class CatalogFootprintProjector
{
    public static WorldFootprint2D Project(CatalogFootprint definition, CadPose2D pose)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!pose.OriginMm.IsFinite || !double.IsFinite(pose.RotationRadians))
        {
            throw new ArgumentOutOfRangeException(nameof(pose), "Position and rotation must be finite.");
        }

        double cosine = Math.Cos(pose.RotationRadians);
        double sine = Math.Sin(pose.RotationRadians);

        if (definition.Kind == "polygon")
        {
            if (definition.VerticesLocalMm is not { Length: >= 3 })
            {
                throw new ArgumentException("Catalog polygon needs at least three vertices.", nameof(definition));
            }

            List<CadPoint2D> vertices = new(definition.VerticesLocalMm.Length);
            foreach (double[] point in definition.VerticesLocalMm)
            {
                if (point is not { Length: 2 } || !double.IsFinite(point[0]) || !double.IsFinite(point[1]))
                {
                    throw new ArgumentException("Invalid local polygon vertex.", nameof(definition));
                }

                vertices.Add(Transform(new CadPoint2D(point[0], point[1]), pose.OriginMm, cosine, sine));
            }

            return new WorldPolygon2D(vertices);
        }

        if (definition.Kind == "circle")
        {
            double[]? center = definition.CenterLocalMm;
            if (center is not { Length: 2 } || !double.IsFinite(center[0]) ||
                !double.IsFinite(center[1]) || definition.RadiusMm is null ||
                !double.IsFinite(definition.RadiusMm.Value) || definition.RadiusMm.Value <= 0)
            {
                throw new ArgumentException("Invalid catalog circle.", nameof(definition));
            }

            CadPoint2D centerWorld = Transform(new CadPoint2D(center[0], center[1]),
                pose.OriginMm, cosine, sine);
            return new WorldCircle2D(centerWorld, definition.RadiusMm.Value);
        }

        throw new NotSupportedException($"Unsupported catalog footprint kind '{definition.Kind}'.");
    }

    private static CadPoint2D Transform(CadPoint2D local, CadPoint2D origin, double cos, double sin)
    {
        CadPoint2D world = new(origin.XMm + local.XMm * cos - local.YMm * sin,
            origin.YMm + local.XMm * sin + local.YMm * cos);
        if (!world.IsFinite)
        {
            throw new ArgumentOutOfRangeException(nameof(local), "World coordinate overflow.");
        }

        return world;
    }
}
