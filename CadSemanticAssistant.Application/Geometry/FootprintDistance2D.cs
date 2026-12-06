using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Exact planar minimum clearance for circles and simple (possibly concave) polygons.
/// A value of 0 means overlap, containment or contact. No AABB-only collision shortcuts.
/// </summary>
public static class FootprintDistance2D
{
    private const double CrossProductEpsilon = 1e-9;

    public static double MinimumClearanceMm(WorldFootprint2D first, WorldFootprint2D second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        return (first, second) switch
        {
            (WorldCircle2D a, WorldCircle2D b) =>
                Math.Max(0, Distance(a.CenterMm, b.CenterMm) - a.RadiusMm - b.RadiusMm),
            (WorldPolygon2D a, WorldPolygon2D b) => PolygonToPolygon(a, b),
            (WorldCircle2D a, WorldPolygon2D b) => CircleToPolygon(a, b),
            (WorldPolygon2D a, WorldCircle2D b) => CircleToPolygon(b, a),
            _ => throw new NotSupportedException("Unsupported footprint geometry type.")
        };
    }

    private static double CircleToPolygon(WorldCircle2D circle, WorldPolygon2D polygon)
    {
        if (Contains(polygon, circle.CenterMm))
        {
            return 0;
        }

        double distanceToBoundary = double.PositiveInfinity;
        IReadOnlyList<CadPoint2D> vertices = polygon.Vertices;
        for (int i = 0; i < vertices.Count; i++)
        {
            double candidate = PointToSegment(circle.CenterMm, vertices[i], vertices[(i + 1) % vertices.Count]);
            distanceToBoundary = Math.Min(distanceToBoundary, candidate);
        }

        return Math.Max(0, distanceToBoundary - circle.RadiusMm);
    }

    private static double PolygonToPolygon(WorldPolygon2D first, WorldPolygon2D second)
    {
        IReadOnlyList<CadPoint2D> a = first.Vertices;
        IReadOnlyList<CadPoint2D> b = second.Vertices;

        if (Contains(first, b[0]) || Contains(second, a[0]))
        {
            return 0;
        }

        double minimum = double.PositiveInfinity;
        for (int i = 0; i < a.Count; i++)
        {
            CadPoint2D a0 = a[i];
            CadPoint2D a1 = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                CadPoint2D b0 = b[j];
                CadPoint2D b1 = b[(j + 1) % b.Count];
                if (SegmentsIntersect(a0, a1, b0, b1))
                {
                    return 0;
                }

                minimum = Math.Min(minimum, PointToSegment(a0, b0, b1));
                minimum = Math.Min(minimum, PointToSegment(a1, b0, b1));
                minimum = Math.Min(minimum, PointToSegment(b0, a0, a1));
                minimum = Math.Min(minimum, PointToSegment(b1, a0, a1));
            }
        }

        return minimum;
    }

    private static bool Contains(WorldPolygon2D polygon, CadPoint2D point)
    {
        bool inside = false;
        IReadOnlyList<CadPoint2D> vertices = polygon.Vertices;
        for (int i = 0, j = vertices.Count - 1; i < vertices.Count; j = i++)
        {
            CadPoint2D a = vertices[j];
            CadPoint2D b = vertices[i];
            if (PointToSegment(point, a, b) <= 1e-9)
            {
                return true;
            }

            if ((a.YMm > point.YMm) != (b.YMm > point.YMm))
            {
                double crossingX = (b.XMm - a.XMm) * (point.YMm - a.YMm) /
                    (b.YMm - a.YMm) + a.XMm;
                if (point.XMm < crossingX)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    private static bool SegmentsIntersect(CadPoint2D a, CadPoint2D b,
        CadPoint2D c, CadPoint2D d)
    {
        double o1 = Cross(a, b, c);
        double o2 = Cross(a, b, d);
        double o3 = Cross(c, d, a);
        double o4 = Cross(c, d, b);

        if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0)) &&
            ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0)))
        {
            return true;
        }

        if (Math.Abs(o1) <= CrossProductEpsilon && OnSegment(a, b, c))
        {
            return true;
        }
        if (Math.Abs(o2) <= CrossProductEpsilon && OnSegment(a, b, d))
        {
            return true;
        }
        if (Math.Abs(o3) <= CrossProductEpsilon && OnSegment(c, d, a))
        {
            return true;
        }
        if (Math.Abs(o4) <= CrossProductEpsilon && OnSegment(c, d, b))
        {
            return true;
        }

        return false;
    }

    private static bool OnSegment(CadPoint2D a, CadPoint2D b, CadPoint2D p)
    {
        return p.XMm >= Math.Min(a.XMm, b.XMm) - 1e-9 &&
               p.XMm <= Math.Max(a.XMm, b.XMm) + 1e-9 &&
               p.YMm >= Math.Min(a.YMm, b.YMm) - 1e-9 &&
               p.YMm <= Math.Max(a.YMm, b.YMm) + 1e-9;
    }

    private static double Cross(CadPoint2D a, CadPoint2D b, CadPoint2D c)
    {
        return (b.XMm - a.XMm) * (c.YMm - a.YMm) -
               (b.YMm - a.YMm) * (c.XMm - a.XMm);
    }

    private static double PointToSegment(CadPoint2D point, CadPoint2D first, CadPoint2D last)
    {
        double dx = last.XMm - first.XMm;
        double dy = last.YMm - first.YMm;
        double lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= 0)
        {
            return Distance(point, first);
        }

        double projection = ((point.XMm - first.XMm) * dx +
            (point.YMm - first.YMm) * dy) / lengthSquared;
        double factor = Math.Clamp(projection, 0, 1);
        CadPoint2D closest = new(first.XMm + factor * dx, first.YMm + factor * dy);
        return Distance(point, closest);
    }

    private static double Distance(CadPoint2D first, CadPoint2D second)
    {
        return double.Hypot(first.XMm - second.XMm, first.YMm - second.YMm);
    }
}
