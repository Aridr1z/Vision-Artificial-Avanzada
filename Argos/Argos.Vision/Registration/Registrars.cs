using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Registration;

/// <summary>Resultado intermedio de un registrador (escala reducida, imagen→golden).</summary>
public readonly record struct RegistrationCandidate(Affine2D Transform, int Inliers, double Quality, string Method);

/// <summary>Patrón Strategy: distintos métodos de registro (IR) intercambiables.</summary>
public interface IImageRegistrar
{
    string Name { get; }
    /// <param name="testReg">Gris reducido + CLAHE de la imagen a inspeccionar.</param>
    /// <param name="initial">Estimación previa (para refinar), o null.</param>
    RegistrationCandidate? TryRegister(GoldenModel golden, Mat testReg, Affine2D? initial, out string message);
}

/// <summary>ORB + emparejamiento con ratio test + RANSAC (rotación + traslación + escala uniforme).</summary>
public sealed class FeatureRegistrar : IImageRegistrar
{
    public string Name => "ORB+RANSAC";

    public RegistrationCandidate? TryRegister(GoldenModel golden, Mat testReg, Affine2D? initial, out string message)
    {
        var s = golden.Recipe.Registration;
        // La búsqueda rápida basta casi siempre; si el resultado no es seguro, se repite con la completa.
        var fast = Attempt(golden.FastFeatures, testReg, Math.Min(OrbFeatures.FastCount, s.MaxFeatures), OrbFeatures.FastLevels, s, out message);
        if (IsSolid(fast, s)) return fast;
        var full = Attempt(golden.FullFeatures, testReg, s.MaxFeatures, OrbFeatures.FullLevels, s, out var fullMessage);
        if (full is null) return fast;
        if (fast is { } f && f.Inliers >= full.Value.Inliers) return fast;
        message = fullMessage;
        return full;
    }

    private static bool IsSolid(RegistrationCandidate? cand, RegistrationSettings s) =>
        cand is { } c && c.Inliers >= Math.Max(80, 3 * s.MinInliers) && c.Quality >= 0.5;

    private RegistrationCandidate? Attempt(OrbFeatures golden, Mat testReg, int count, int levels,
        RegistrationSettings s, out string message)
    {
        if (golden.KeyPoints.Length < 4)
        {
            message = "golden sin puntos característicos";
            return null;
        }
        var test = OrbFeatures.Detect(testReg, null, count, levels);
        if (test.KeyPoints.Length < 4)
        {
            message = $"pocos puntos en la imagen ({test.KeyPoints.Length})";
            return null;
        }

        // Primero solo los puntos mejores; si no bastan, todos.
        var order = HammingMatcher.SpreadOrder(test.KeyPoints, testReg.Size(), FastQueries);
        var src = new List<Point2f>();
        var dst = new List<Point2f>();
        int first = Math.Min(FastQueries, order.Length);
        AddMatches(0, first);
        var cand = Estimate(src, dst, s, out message);
        if (!IsSolid(cand, s) && first < order.Length)
        {
            AddMatches(first, order.Length);
            cand = Estimate(src, dst, s, out message);
        }
        return cand;

        void AddMatches(int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                int t = HammingMatcher.Match(test.Descriptors, order[i], golden.Descriptors, 0.75f);
                if (t < 0) continue;
                src.Add(test.KeyPoints[order[i]].Pt);
                dst.Add(golden.KeyPoints[t].Pt);
            }
        }
    }

    private const int FastQueries = 900;

    private RegistrationCandidate? Estimate(List<Point2f> src, List<Point2f> dst, RegistrationSettings s, out string message)
    {
        if (src.Count < s.MinInliers)
        {
            message = $"pocas correspondencias ({src.Count})";
            return null;
        }

        using var inliersMask = new Mat();
        using var srcMat = Mat.FromArray(src.ToArray());
        using var dstMat = Mat.FromArray(dst.ToArray());
        using var est = Cv2.EstimateAffinePartial2D(srcMat, dstMat, inliersMask,
            RobustEstimationAlgorithms.RANSAC, 3.0, 2000, 0.995, 10);
        if (est is null || est.Empty())
        {
            message = "RANSAC no convergió";
            return null;
        }
        int inliers = Cv2.CountNonZero(inliersMask);
        if (inliers < s.MinInliers)
        {
            message = $"pocos inliers ({inliers})";
            return null;
        }
        message = "";
        return new RegistrationCandidate(Affine2D.FromMat(est), inliers, inliers / (double)src.Count, Name);
    }
}

/// <summary>
/// Correlación de fase (traslación global, muy rápida) + ECC euclídeo (rotación fina).
/// Sirve como respaldo cuando las placas tienen poca textura o muchos reflejos.
/// </summary>
public sealed class EccRegistrar : IImageRegistrar
{
    public double MinCorrelation { get; init; } = 0.5;
    public string Name => "Fase+ECC";

    public RegistrationCandidate? TryRegister(GoldenModel golden, Mat testReg, Affine2D? initial, out string message)
    {
        // Se trabaja a la mitad de la escala de registro: ECC es iterativo y así es mucho más rápido.
        const double f = 0.5;
        using var g = Prepare(golden.RegGray, golden.RegGray.Size(), f);
        using var t = Prepare(testReg, golden.RegGray.Size(), f);

        Affine2D init;
        if (initial is { } ini)
        {
            init = ini;
        }
        else
        {
            using var win = new Mat();
            Cv2.CreateHanningWindow(win, g.Size(), MatType.CV_32F);
            var shift = Cv2.PhaseCorrelate(g, t, win, out _);
            // t(x) ≈ g(x - shift)  ⇒  golden = test - shift  (a escala reducida f)
            init = Affine2D.Translation(-shift.X / f, -shift.Y / f);
        }

        // ECC busca W: golden → imagen (a escala f).
        var w = Affine2D.Scaling(f).After(init.Invert()).After(Affine2D.Scaling(1 / f));
        using var warp = w.ToMat();
        warp.ConvertTo(warp, MatType.CV_32F);
        double cc;
        try
        {
            cc = Cv2.FindTransformECC(g, t, warp, MotionTypes.Euclidean,
                new TermCriteria(CriteriaTypes.Count | CriteriaTypes.Eps, 50, 1e-4), null, 5);
        }
        catch (OpenCVException ex)
        {
            message = "ECC no convergió: " + ex.Message;
            return null;
        }
        if (cc < MinCorrelation)
        {
            message = $"correlación ECC baja ({cc:0.00})";
            return null;
        }
        var wFinal = Affine2D.FromMat(warp);
        var testToGolden = Affine2D.Scaling(1 / f).After(wFinal.Invert()).After(Affine2D.Scaling(f));
        message = "";
        return new RegistrationCandidate(testToGolden, 0, cc, Name);
    }

    private static Mat Prepare(Mat gray, Size size, double f)
    {
        // Mismo tamaño que la golden (PhaseCorrelate lo exige), relleno con borde replicado.
        using var canvas = new Mat();
        if (gray.Size() == size) gray.CopyTo(canvas);
        else
        {
            using var roi = new Mat(gray, new Rect(0, 0, Math.Min(gray.Cols, size.Width), Math.Min(gray.Rows, size.Height)));
            Cv2.CopyMakeBorder(roi, canvas, 0, size.Height - roi.Rows, 0, size.Width - roi.Cols, BorderTypes.Replicate);
        }
        var small = new Mat();
        Cv2.Resize(canvas, small, new Size(), f, f, InterpolationFlags.Area);
        small.ConvertTo(small, MatType.CV_32F, 1.0 / 255);
        return small;
    }
}

/// <summary>
/// Patrón Chain of Responsibility: prueba cada registrador en orden hasta que uno da una
/// transformación válida (dentro de los límites de rotación/traslación/escala de la receta).
/// </summary>
public sealed class RegistrationChain
{
    private readonly IReadOnlyList<IImageRegistrar> _chain;
    private readonly IImageRegistrar? _refiner;

    private RegistrationChain(IReadOnlyList<IImageRegistrar> chain, IImageRegistrar? refiner)
    {
        _chain = chain; _refiner = refiner;
    }

    public static RegistrationChain Create(RegistrationSettings s)
    {
        var feat = new FeatureRegistrar();
        var ecc = new EccRegistrar();
        return s.Method switch
        {
            RegistrationMethod.Features => new RegistrationChain(new IImageRegistrar[] { feat }, s.RefineWithEcc ? ecc : null),
            RegistrationMethod.Ecc => new RegistrationChain(new IImageRegistrar[] { ecc }, null),
            RegistrationMethod.None => new RegistrationChain(Array.Empty<IImageRegistrar>(), null),
            _ => new RegistrationChain(new IImageRegistrar[] { feat, ecc }, s.RefineWithEcc ? ecc : null)
        };
    }

    /// <summary>Devuelve la transformación a escala reducida (imagen reducida → golden reducida).</summary>
    public (Affine2D transform, RegistrationResult info) Register(GoldenModel golden, Mat testReg)
    {
        var s = golden.Recipe.Registration;
        var info = new RegistrationResult();
        if (_chain.Count == 0)
        {
            info.Success = true; info.Method = "Ninguno"; info.Quality = 1;
            return (Affine2D.Identity, info);
        }

        var messages = new List<string>();
        foreach (var reg in _chain)
        {
            var cand = reg.TryRegister(golden, testReg, null, out var msg);
            if (cand is null) { messages.Add($"{reg.Name}: {msg}"); continue; }
            var c = cand.Value;
            if (_refiner is not null && reg is not EccRegistrar)
            {
                var refined = _refiner.TryRegister(golden, testReg, c.Transform, out _);
                if (refined is { } rf) c = c with { Transform = rf.Transform, Method = c.Method + "+ECC" };
            }
            if (!Validate(c.Transform, golden, s, out var why)) { messages.Add($"{reg.Name}: {why}"); continue; }

            info.Success = true;
            info.Method = c.Method;
            info.Inliers = c.Inliers;
            info.Quality = c.Quality;
            return (c.Transform, info);
        }
        info.Success = false;
        info.Message = string.Join("; ", messages);
        return (Affine2D.Identity, info);
    }

    private static bool Validate(Affine2D m, GoldenModel g, RegistrationSettings s, out string why)
    {
        var (dx, dy) = Displacement(m, g.SmallGray.Size(), g.SmallScale);
        if (Math.Abs(m.AngleDeg) > s.MaxRotationDeg) { why = $"rotación {m.AngleDeg:0.0}° fuera de límite"; return false; }
        if (Math.Abs(m.Scale - 1) > s.MaxScaleDeviation) { why = $"escala {m.Scale:0.000} fuera de límite"; return false; }
        if (Math.Sqrt(dx * dx + dy * dy) > s.MaxTranslationPx) { why = $"traslación {dx:0},{dy:0} fuera de límite"; return false; }
        why = "";
        return true;
    }

    /// <summary>
    /// Cuánto se movió la placa respecto a la golden (px a resolución completa), medido en el centro.
    /// </summary>
    public static (double dx, double dy) Displacement(Affine2D smallTestToGolden, Size smallSize, double scale)
    {
        double cx = smallSize.Width / 2.0, cy = smallSize.Height / 2.0;
        var p = smallTestToGolden.Invert().Apply(cx, cy); // dónde aparece el centro golden en la imagen
        return ((p.X - cx) / scale, (p.Y - cy) / scale);
    }
}
