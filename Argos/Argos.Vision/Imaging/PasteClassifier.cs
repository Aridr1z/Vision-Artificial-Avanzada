using System.Runtime.Intrinsics;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>
/// Clasificador pasta / no pasta aprendido de las marcas del usuario sobre la golden.
/// Cada clase se resume en unos pocos prototipos (color Lab + textura) y cada píxel se asigna al más cercano.
/// Sirve donde un umbral no puede: un procesador metálico es a la vez más claro y más oscuro que la pasta
/// según el reflejo, pero su color y textura son distintos. Inmutable: lo comparten todos los hilos.
/// </summary>
public sealed class PasteClassifier
{
    /// <summary>Nivel del mapa de puntuación que separa pasta (≥) de fondo.</summary>
    public const int Boundary = 128;
    private const int Features = 4;      // L, a, b, textura
    private const int MaxPrototypes = 8;
    private const int MaxSamples = 4000;
    private const int MinSamples = 12;

    private readonly float[] _scale;
    private readonly float[][] _paste;   // [característica][prototipo]
    private readonly float[][]? _background;
    private readonly float _maxDistance; // solo si no hay marcas de fondo

    private PasteClassifier(float[] scale, float[][] paste, float[][]? background, float maxDistance)
    {
        _scale = scale; _paste = paste; _background = background; _maxDistance = maxDistance;
    }

    /// <summary>Aprende de las marcas que caen en el recorte, o devuelve null si no hay suficientes de pasta.</summary>
    public static PasteClassifier? Train(Mat crop, Mat roiMask, Rect cropRect, IReadOnlyList<PasteMark> marks)
    {
        if (marks.Count == 0) return null;
        using var pasteMask = Paint(marks, true, crop.Size(), cropRect, roiMask);
        using var backMask = Paint(marks, false, crop.Size(), cropRect, roiMask);
        // Si se pisan, la última intención es ambigua: no se aprende de esos píxeles.
        using (var both = new Mat())
        {
            Cv2.BitwiseAnd(pasteMask, backMask, both);
            pasteMask.SetTo(Scalar.All(0), both);
            backMask.SetTo(Scalar.All(0), both);
        }
        if (Cv2.CountNonZero(pasteMask) < MinSamples) return null;

        using var f = ComputeFeatures(crop);
        var paste = Collect(f, pasteMask);
        var back = Collect(f, backMask);
        bool hasBack = back.Count >= MinSamples;

        // Escala de cada característica: dispersión típica dentro de una clase, con un mínimo por el ruido.
        float[] floor = { 10f, 3f, 3f, 4f };
        var scale = new float[Features];
        for (int k = 0; k < Features; k++)
        {
            double sd = Std(paste, k);
            if (hasBack) sd = Math.Min(sd, Std(back, k));
            scale[k] = 1f / Math.Max(floor[k], (float)sd);
        }
        foreach (var s in paste.Concat(back))
            for (int k = 0; k < Features; k++) s[k] *= scale[k];

        var pp = Prototypes(paste);
        var pb = hasBack ? Prototypes(back) : null;
        var d = paste.Select(s => Nearest(s, pp)).OrderBy(x => x).ToArray();
        float maxDistance = 1.5f * d[(int)(0.95 * (d.Length - 1))] + 1f;
        return new PasteClassifier(scale, Transpose(pp), pb is null ? null : Transpose(pb), maxDistance);
    }

    /// <summary>Mapa 0-255: ≥ <see cref="Boundary"/> es pasta; cuanto más lejos, más seguro.</summary>
    public unsafe Mat Score(Mat crop, Mat roiMask)
    {
        using var f = ComputeFeatures(crop);
        var score = new Mat(crop.Size(), MatType.CV_8UC1, Scalar.All(0));
        int rows = crop.Rows, cols = crop.Cols;
        for (int y = 0; y < rows; y++)
        {
            var src = new ReadOnlySpan<float>((void*)f.Ptr(y), cols * Features);
            var mask = Morphology.Row(roiMask, y);
            var dst = Morphology.Row(score, y);
            for (int x = 0; x < cols; x++)
            {
                if (mask[x] == 0) continue;
                int i = x * Features;
                float l = src[i] * _scale[0], a = src[i + 1] * _scale[1], b = src[i + 2] * _scale[2], t = src[i + 3] * _scale[3];
                float dp = MathF.Sqrt(Distance2(_paste, l, a, b, t));
                float db = _background is null ? _maxDistance : MathF.Sqrt(Distance2(_background, l, a, b, t));
                dst[x] = (byte)Math.Clamp(Boundary + 16f * (db - dp), 0f, 255f);
            }
        }
        // Coherencia espacial: un píxel suelto no decide por sí mismo.
        Cv2.GaussianBlur(score, score, new Size(0, 0), 1.0);
        return score;
    }

    private static float Distance2(float[][] protos, float l, float a, float b, float t)
    {
        // Los prototipos se rellenan hasta MaxPrototypes, así caben exactos en Vector128/256.
        var acc = Square(protos[0], l) + Square(protos[1], a) + Square(protos[2], b) + Square(protos[3], t);
        return MathF.Min(Min4(Vector256.GetLower(acc)), Min4(Vector256.GetUpper(acc)));
    }

    private static Vector256<float> Square(float[] p, float v)
    {
        var d = Vector256.Create(p.AsSpan()) - Vector256.Create(v);
        return d * d;
    }

    private static float Min4(Vector128<float> v)
    {
        var q = v.AsVector4();
        return MathF.Min(MathF.Min(q.X, q.Y), MathF.Min(q.Z, q.W));
    }

    /// <summary>L, a, b suavizados y textura (desviación local de L), intercalados en CV_32FC4.</summary>
    private static Mat ComputeFeatures(Mat bgr)
    {
        using var smooth = new Mat();
        Cv2.GaussianBlur(bgr, smooth, new Size(3, 3), 0);
        using var lab = new Mat();
        Cv2.CvtColor(smooth, lab, ColorConversionCodes.BGR2Lab);
        using var labF = new Mat();
        lab.ConvertTo(labF, MatType.CV_32FC3);
        using var l = labF.ExtractChannel(0);
        using var mean = new Mat();
        using var sq = new Mat();
        var win = new Size(7, 7);
        Cv2.BoxFilter(l, mean, MatType.CV_32F, win);
        Cv2.SqrBoxFilter(l, sq, MatType.CV_32F, win);
        using var var2 = new Mat();
        Cv2.Multiply(mean, mean, var2);
        Cv2.Subtract(sq, var2, var2);
        Cv2.Max(var2, 0, var2);
        Cv2.Sqrt(var2, var2);
        var f = new Mat();
        Cv2.Merge(new[] { labF, var2 }, f);
        return f;
    }

    private static Mat Paint(IReadOnlyList<PasteMark> marks, bool paste, Size size, Rect cropRect, Mat roiMask)
    {
        var m = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        foreach (var k in marks)
        {
            if (k.IsPaste != paste) continue;
            Cv2.Circle(m, new Point(k.X - cropRect.X, k.Y - cropRect.Y), Math.Max(1, (int)Math.Round(k.Radius)), Scalar.All(255), -1);
        }
        Cv2.BitwiseAnd(m, roiMask, m);
        return m;
    }

    private static unsafe List<float[]> Collect(Mat f, Mat mask)
    {
        int step = Math.Max(1, Cv2.CountNonZero(mask) / MaxSamples);
        var list = new List<float[]>();
        int n = 0, rows = f.Rows, cols = f.Cols;
        for (int y = 0; y < rows; y++)
        {
            var src = new ReadOnlySpan<float>((void*)f.Ptr(y), cols * Features);
            var m = Morphology.Row(mask, y);
            for (int x = 0; x < cols; x++)
                if (m[x] != 0 && n++ % step == 0) list.Add(src.Slice(x * Features, Features).ToArray());
        }
        return list;
    }

    private static double Std(List<float[]> s, int k)
    {
        double mean = s.Average(v => v[k]);
        return Math.Sqrt(s.Average(v => (v[k] - mean) * (v[k] - mean)));
    }

    /// <summary>K-means determinista (siembra "el más lejano"): la misma receta da siempre el mismo modelo.</summary>
    private static List<float[]> Prototypes(List<float[]> samples)
    {
        var centers = new List<float[]> { Mean(samples) };
        centers[0] = samples.MinBy(s => Dist2(s, centers[0]))!;
        int k = Math.Clamp(samples.Count / 25, 1, MaxPrototypes);
        while (centers.Count < k)
        {
            var far = samples.MaxBy(s => centers.Min(c => Dist2(s, c)))!;
            if (centers.Min(c => Dist2(far, c)) < 0.25f) break; // ya está todo representado
            centers.Add(far);
        }
        for (int it = 0; it < 10; it++)
        {
            var groups = samples.GroupBy(s => Enumerable.Range(0, centers.Count).MinBy(i => Dist2(s, centers[i])));
            var next = groups.OrderBy(g => g.Key).Select(g => Mean(g.ToList())).ToList();
            centers = next;
        }
        return centers;
    }

    private static float[] Mean(List<float[]> s)
    {
        var m = new float[Features];
        foreach (var v in s) for (int k = 0; k < Features; k++) m[k] += v[k];
        for (int k = 0; k < Features; k++) m[k] /= s.Count;
        return m;
    }

    private static float Nearest(float[] s, List<float[]> protos) => MathF.Sqrt(protos.Min(p => Dist2(s, p)));

    private static float Dist2(float[] a, float[] b)
    {
        float d = 0;
        for (int k = 0; k < Features; k++) d += (a[k] - b[k]) * (a[k] - b[k]);
        return d;
    }

    private static float[][] Transpose(List<float[]> protos)
    {
        var t = new float[Features][];
        for (int k = 0; k < Features; k++)
        {
            t[k] = new float[MaxPrototypes];
            for (int i = 0; i < MaxPrototypes; i++) t[k][i] = protos[Math.Min(i, protos.Count - 1)][k];
        }
        return t;
    }
}
