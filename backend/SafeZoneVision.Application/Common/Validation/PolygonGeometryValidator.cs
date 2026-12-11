using SafeZoneVision.Application.Contracts.DangerZones;

namespace SafeZoneVision.Application.Common.Validation;

public sealed record PolygonValidationResult(bool IsValid, string? ErrorMessage = null);

/// <summary>
/// Validates normalized 2D danger-zone polygons in [0.0, 1.0] x [0.0, 1.0] (origin top-left, X right, Y down).
/// </summary>
public static class PolygonGeometryValidator
{
    public const double CoordinateEpsilon = 1e-9;
    public const double MinimumArea = 1e-6;

    public static PolygonValidationResult Validate(IReadOnlyList<PolygonPointDto>? points)
    {
        if (points is null || points.Count < 3)
        {
            return new PolygonValidationResult(false, "Polygon must contain at least 3 vertices.");
        }

        int n = points.Count;

        for (int i = 0; i < n; i++)
        {
            PolygonPointDto p = points[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
            {
                return new PolygonValidationResult(false, $"Vertex {i} must have finite X and Y coordinates.");
            }

            if (p.X < 0.0 || p.X > 1.0 || p.Y < 0.0 || p.Y > 1.0)
            {
                return new PolygonValidationResult(false, $"Vertex {i} coordinates must be within [0.0, 1.0].");
            }
        }

        // Reject duplicate consecutive vertices (including closing edge from last to first).
        for (int i = 0; i < n; i++)
        {
            PolygonPointDto current = points[i];
            PolygonPointDto next = points[(i + 1) % n];

            if (AreSamePoint(current, next))
            {
                return new PolygonValidationResult(false, "Polygon must not contain duplicate consecutive vertices.");
            }
        }

        // Require at least 3 distinct vertices within epsilon.
        var distinct = new List<PolygonPointDto>(n);
        foreach (PolygonPointDto point in points)
        {
            bool exists = false;
            foreach (PolygonPointDto existing in distinct)
            {
                if (AreSamePoint(point, existing))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
            {
                distinct.Add(point);
            }
        }

        if (distinct.Count < 3)
        {
            return new PolygonValidationResult(false, "Polygon must contain at least 3 distinct vertices.");
        }

        // Shoelace area check to reject collinear or degenerate polygons.
        double signedAreaTwice = 0.0;
        for (int i = 0; i < n; i++)
        {
            PolygonPointDto a = points[i];
            PolygonPointDto b = points[(i + 1) % n];
            signedAreaTwice += (a.X * b.Y) - (b.X * a.Y);
        }

        double area = Math.Abs(signedAreaTwice) * 0.5;
        if (area <= MinimumArea)
        {
            return new PolygonValidationResult(
                false,
                "Polygon area is too small or vertices are collinear (degenerate polygon).");
        }

        // Reject self-intersecting non-adjacent edges.
        for (int i = 0; i < n; i++)
        {
            PolygonPointDto a1 = points[i];
            PolygonPointDto a2 = points[(i + 1) % n];

            for (int j = i + 2; j < n; j++)
            {
                // Skip closing edge adjacency with the first edge.
                if (i == 0 && j == n - 1)
                {
                    continue;
                }

                PolygonPointDto b1 = points[j];
                PolygonPointDto b2 = points[(j + 1) % n];

                if (SegmentsIntersect(a1, a2, b1, b2))
                {
                    return new PolygonValidationResult(false, "Polygon edges must not self-intersect.");
                }
            }
        }

        return new PolygonValidationResult(true);
    }

    private static bool AreSamePoint(PolygonPointDto a, PolygonPointDto b)
    {
        return Math.Abs(a.X - b.X) <= CoordinateEpsilon &&
               Math.Abs(a.Y - b.Y) <= CoordinateEpsilon;
    }

    private static bool SegmentsIntersect(
        PolygonPointDto p1,
        PolygonPointDto q1,
        PolygonPointDto p2,
        PolygonPointDto q2)
    {
        int o1 = Orientation(p1, q1, p2);
        int o2 = Orientation(p1, q1, q2);
        int o3 = Orientation(p2, q2, p1);
        int o4 = Orientation(p2, q2, q1);

        if (o1 != o2 && o3 != o4)
        {
            return true;
        }

        if (o1 == 0 && OnSegment(p1, p2, q1)) return true;
        if (o2 == 0 && OnSegment(p1, q2, q1)) return true;
        if (o3 == 0 && OnSegment(p2, p1, q2)) return true;
        if (o4 == 0 && OnSegment(p2, q1, q2)) return true;

        return false;
    }

    private static int Orientation(PolygonPointDto a, PolygonPointDto b, PolygonPointDto c)
    {
        double cross = ((b.Y - a.Y) * (c.X - b.X)) - ((b.X - a.X) * (c.Y - b.Y));
        if (Math.Abs(cross) <= CoordinateEpsilon)
        {
            return 0;
        }

        return cross > 0 ? 1 : 2;
    }

    private static bool OnSegment(PolygonPointDto a, PolygonPointDto p, PolygonPointDto b)
    {
        return p.X <= Math.Max(a.X, b.X) + CoordinateEpsilon &&
               p.X >= Math.Min(a.X, b.X) - CoordinateEpsilon &&
               p.Y <= Math.Max(a.Y, b.Y) + CoordinateEpsilon &&
               p.Y >= Math.Min(a.Y, b.Y) - CoordinateEpsilon;
    }
}
