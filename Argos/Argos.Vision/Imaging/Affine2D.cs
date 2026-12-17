using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>
/// Transformación afín 2x3 inmutable:  x' = A·x + B·y + C ;  y' = D·x + E·y + F.
/// En el sistema se usa siempre en sentido "imagen inspeccionada → golden".
/// </summary>
public readonly record struct Affine2D(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine2D Identity = new(1, 0, 0, 0, 1, 0);

    public static Affine2D FromMat(Mat m)
    {
        using var m64 = new Mat();
        m.ConvertTo(m64, MatType.CV_64F);
        return new Affine2D(m64.At<double>(0, 0), m64.At<double>(0, 1), m64.At<double>(0, 2),
                            m64.At<double>(1, 0), m64.At<double>(1, 1), m64.At<double>(1, 2));
    }

    public Mat ToMat()
    {
        var m = new Mat(2, 3, MatType.CV_64F);
        m.Set(0, 0, A); m.Set(0, 1, B); m.Set(0, 2, C);
        m.Set(1, 0, D); m.Set(1, 1, E); m.Set(1, 2, F);
        return m;
    }

    public Point2d Apply(double x, double y) => new(A * x + B * y + C, D * x + E * y + F);

    /// <summary>Composición: primero <paramref name="first"/>, luego this.</summary>
    public Affine2D After(Affine2D first) => new(
        A * first.A + B * first.D, A * first.B + B * first.E, A * first.C + B * first.F + C,
        D * first.A + E * first.D, D * first.B + E * first.E, D * first.C + E * first.F + F);

    public Affine2D Invert()
    {
        double det = A * E - B * D;
        if (Math.Abs(det) < 1e-12) throw new InvalidOperationException("Transformación no invertible.");
        double ia = E / det, ib = -B / det, id = -D / det, ie = A / det;
        return new Affine2D(ia, ib, -(ia * C + ib * F), id, ie, -(id * C + ie * F));
    }

    public static Affine2D Scaling(double s) => new(s, 0, 0, 0, s, 0);
    public static Affine2D Translation(double tx, double ty) => new(1, 0, tx, 0, 1, ty);

    public double Scale => Math.Sqrt(Math.Abs(A * E - B * D));
    public double AngleDeg => Math.Atan2(D, A) * 180.0 / Math.PI;
}
