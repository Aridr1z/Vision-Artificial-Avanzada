using OpenCvSharp;

namespace Argos.Vision.Models;

/// <summary>Forma geométrica de una ROI.</summary>
public enum RoiShape
{
    Rectangle,
    Circle,
    Ellipse,
    Triangle,
    Polygon
}

/// <summary>Punto en coordenadas de la imagen golden (píxeles, resolución completa).</summary>
public readonly record struct RoiPoint(float X, float Y)
{
    public Point2f ToPoint2f() => new(X, Y);
}

/// <summary>
/// Utilidades geométricas para todas las formas: caja envolvente, máscara y prueba de pertenencia.
/// Los puntos que define cada forma:
///  - Rectangle / Ellipse: dos esquinas opuestas de la caja.
///  - Circle: centro y un punto del perímetro.
///  - Triangle: 3 vértices. Polygon: N ≥ 3 vértices.
/// </summary>
public static class RoiGeometry
{
    public static int RequiredPoints(RoiShape shape) => shape switch
    {
        RoiShape.Triangle => 3,
        RoiShape.Polygon => 3, // mínimo
        _ => 2
    };

    public static bool IsValid(RoiShape shape, IReadOnlyList<RoiPoint> pts)
    {
        if (pts.Count < RequiredPoints(shape)) return false;
        if (shape == RoiShape.Triangle && pts.Count != 3) return false;
        var b = BoundsF(shape, pts);
        return b.Width >= 2 && b.Height >= 2;
    }

    /// <summary>Caja envolvente en coma flotante (x, y, ancho, alto).</summary>
    public static Rect2f BoundsF(RoiShape shape, IReadOnlyList<RoiPoint> pts)
    {
        if (pts.Count == 0) return default;
        if (shape == RoiShape.Circle && pts.Count >= 2)
        {
            float r = Radius(pts);
            return new Rect2f(pts[0].X - r, pts[0].Y - r, 2 * r, 2 * r);
        }
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in pts)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }
        return new Rect2f(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>Caja envolvente entera (incluye todos los píxeles tocados).</summary>
    public static Rect Bounds(RoiShape shape, IReadOnlyList<RoiPoint> pts)
    {
        var b = BoundsF(shape, pts);
        int x0 = (int)Math.Floor(b.X), y0 = (int)Math.Floor(b.Y);
        int x1 = (int)Math.Ceiling(b.X + b.Width), y1 = (int)Math.Ceiling(b.Y + b.Height);
        return new Rect(x0, y0, Math.Max(1, x1 - x0 + 1), Math.Max(1, y1 - y0 + 1));
    }

    public static float Radius(IReadOnlyList<RoiPoint> pts)
    {
        float dx = pts[1].X - pts[0].X, dy = pts[1].Y - pts[0].Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Crea una máscara CV_8UC1 del tamaño de <paramref name="canvas"/> (255 dentro de la forma).
    /// <paramref name="canvas"/> está en coordenadas golden; la forma se desplaza a su origen.
    /// </summary>
    public static Mat CreateMask(RoiShape shape, IReadOnlyList<RoiPoint> pts, Rect canvas)
    {
        var mask = new Mat(canvas.Height, canvas.Width, MatType.CV_8UC1, Scalar.All(0));
        Draw(mask, shape, pts, -canvas.X, -canvas.Y, 1.0, Scalar.All(255), -1);
        return mask;
    }

    /// <summary>
    /// Dibuja la forma en <paramref name="img"/>: p' = (p + offset) * scale. thickness &lt; 0 rellena.
    /// </summary>
    public static void Draw(Mat img, RoiShape shape, IReadOnlyList<RoiPoint> pts, double offX, double offY,
        double scale, Scalar color, int thickness)
    {
        if (pts.Count < 2) return;
        Point T(RoiPoint p) => new((int)Math.Round((p.X + offX) * scale), (int)Math.Round((p.Y + offY) * scale));
        var lineType = thickness < 0 ? LineTypes.Link8 : LineTypes.AntiAlias;
        switch (shape)
        {
            case RoiShape.Circle:
                Cv2.Circle(img, T(pts[0]), Math.Max(1, (int)Math.Round(Radius(pts) * scale)), color, thickness, lineType);
                break;
            case RoiShape.Ellipse:
                {
                    var b = BoundsF(shape, pts);
                    var c = new Point2f((float)((b.X + b.Width / 2 + offX) * scale), (float)((b.Y + b.Height / 2 + offY) * scale));
                    var rr = new RotatedRect(c, new Size2f(b.Width * scale, b.Height * scale), 0);
                    Cv2.Ellipse(img, rr, color, thickness, lineType);
                    break;
                }
            case RoiShape.Rectangle:
                {
                    var b = BoundsF(shape, pts);
                    var poly = new[]
                    {
                        T(new RoiPoint(b.X, b.Y)), T(new RoiPoint(b.X + b.Width, b.Y)),
                        T(new RoiPoint(b.X + b.Width, b.Y + b.Height)), T(new RoiPoint(b.X, b.Y + b.Height))
                    };
                    DrawPoly(img, poly, color, thickness, lineType);
                    break;
                }
            default:
                DrawPoly(img, pts.Select(T).ToArray(), color, thickness, lineType);
                break;
        }
    }

    private static void DrawPoly(Mat img, Point[] poly, Scalar color, int thickness, LineTypes lt)
    {
        if (thickness < 0) Cv2.FillPoly(img, new[] { poly }, color, lt);
        else Cv2.Polylines(img, new[] { poly }, true, color, thickness, lt);
    }

    /// <summary>Prueba si (x, y) está dentro de la forma (para selección con el ratón).</summary>
    public static bool Contains(RoiShape shape, IReadOnlyList<RoiPoint> pts, float x, float y)
    {
        if (pts.Count < 2) return false;
        switch (shape)
        {
            case RoiShape.Circle:
                {
                    float r = Radius(pts), dx = x - pts[0].X, dy = y - pts[0].Y;
                    return dx * dx + dy * dy <= r * r;
                }
            case RoiShape.Ellipse:
                {
                    var b = BoundsF(shape, pts);
                    float rx = b.Width / 2, ry = b.Height / 2;
                    if (rx <= 0 || ry <= 0) return false;
                    float nx = (x - (b.X + rx)) / rx, ny = (y - (b.Y + ry)) / ry;
                    return nx * nx + ny * ny <= 1;
                }
            case RoiShape.Rectangle:
                {
                    var b = BoundsF(shape, pts);
                    return x >= b.X && x <= b.X + b.Width && y >= b.Y && y <= b.Y + b.Height;
                }
            default:
                {
                    bool inside = false;
                    for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
                    {
                        if ((pts[i].Y > y) != (pts[j].Y > y) &&
                            x < (pts[j].X - pts[i].X) * (y - pts[i].Y) / (pts[j].Y - pts[i].Y) + pts[i].X)
                            inside = !inside;
                    }
                    return inside;
                }
        }
    }
}
