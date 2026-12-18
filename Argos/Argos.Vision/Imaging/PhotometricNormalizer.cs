using Argos.Vision.Inspection;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>
/// Corrección fotométrica decidida a partir del histograma; se aplica solo a los recortes de ROI.
/// </summary>
public sealed class PhotometricCorrection : IDisposable
{
    public PhotometricReport Report { get; } = new();
    /// <summary>Mapa de ganancia de iluminación (float, escala tiny, marco golden) o null.</summary>
    public Mat? GainMap { get; set; }
    public double TinyScale { get; set; }
    /// <summary>LUT 1x256 CV_8UC3 (por canal B, G, R) o null.</summary>
    public Mat? Lut { get; set; }

    /// <summary>
    /// Aplica flat-field + LUT al recorte <paramref name="crop"/> ubicado en <paramref name="cropRect"/> (golden).
    /// <paramref name="pixelScale"/>: escala de los píxeles del recorte respecto a la resolución completa.
    /// </summary>
    public Mat Apply(Mat crop, Rect cropRect, double pixelScale = 1.0)
    {
        Mat result = crop.Clone();
        if (GainMap is not null)
        {
            // Mapa tiny → recorte: x_tiny = (x + rx) * s
            double s = TinyScale / pixelScale;
            using var m = new Affine2D(s, 0, cropRect.X * s, 0, s, cropRect.Y * s).ToMat();
            using var gain = new Mat();
            Cv2.WarpAffine(GainMap, gain, m, crop.Size(), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap,
                BorderTypes.Replicate);
            using var gain3 = new Mat();
            Cv2.Merge(new[] { gain, gain, gain }, gain3);
            using var f = new Mat();
            result.ConvertTo(f, MatType.CV_32FC3);
            Cv2.Multiply(f, gain3, f);
            f.ConvertTo(result, MatType.CV_8UC3);
        }
        if (Lut is not null) Cv2.LUT(result, Lut, result);
        return result;
    }

    public void Dispose() { GainMap?.Dispose(); Lut?.Dispose(); }
}

/// <summary>
/// Analiza el histograma de la imagen alineada frente al de la golden y decide qué filtro usar:
///  - Reflejos: % de píxeles saturados → se enmascaran en cada ROI (no se pueden evaluar).
///  - Iluminación no uniforme (degradado del palet): flat-field con el cociente de baja frecuencia.
///  - Brillo/contraste: nada si ya coincide; ganancia+offset si la forma del histograma es parecida;
///    ecualización (histogram matching) a la golden si la forma cambió (no lineal, gamma, etc.).
/// Así los umbrales aprendidos en la golden siguen siendo válidos en la imagen inspeccionada.
/// </summary>
public static class PhotometricNormalizer
{
    public static PhotometricCorrection Analyze(GoldenModel golden, Mat alignedSmallBgr, Mat validMaskSmall)
    {
        var s = golden.Recipe.Preprocess;
        var gp = golden.Photometry;
        var corr = new PhotometricCorrection { TinyScale = gp.TinyScale };
        var rep = corr.Report;

        using var mask = new Mat();
        Cv2.BitwiseAnd(gp.MaskSmall, validMaskSmall, mask);
        int maskCount = Math.Max(1, Cv2.CountNonZero(mask));

        using var gray = new Mat();
        Cv2.CvtColor(alignedSmallBgr, gray, ColorConversionCodes.BGR2GRAY);

        // --- Reflejos (saturación) ---
        using (var sat = new Mat())
        {
            Cv2.Threshold(gray, sat, s.GlareThreshold - 1, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(sat, mask, sat);
            rep.SaturatedPercent = 100.0 * Cv2.CountNonZero(sat) / maskCount;
        }
        if (rep.SaturatedPercent > 0.5)
            rep.Actions.Add($"Reflejos {rep.SaturatedPercent:0.0}%: máscara de saturación");

        // --- Iluminación no uniforme ---
        using var working = alignedSmallBgr.Clone();
        {
            var (lowT, _, _) = GoldenModel.LowFrequency(gray, null);
            using (lowT)
            using (var ratio = new Mat())
            {
                using var gPlus = new Mat();
                using var tPlus = new Mat();
                Cv2.Add(gp.LowFreq, Scalar.All(1), gPlus);
                Cv2.Add(lowT, Scalar.All(1), tPlus);
                Cv2.Divide(gPlus, tPlus, ratio);
                using var tinyMask = new Mat();
                using (var tinyValid = new Mat())
                {
                    Cv2.Resize(validMaskSmall, tinyValid, ratio.Size(), 0, 0, InterpolationFlags.Area);
                    Cv2.Threshold(tinyValid, tinyValid, 250, 255, ThresholdTypes.Binary);
                    Cv2.BitwiseAnd(gp.TinyMask, tinyValid, tinyMask);
                }
                if (Cv2.CountNonZero(tinyMask) > 10)
                {
                    Cv2.MeanStdDev(ratio, out var mean, out var sd, tinyMask);
                    rep.NonUniformity = mean.Val0 > 0 ? sd.Val0 / mean.Val0 : 0;
                    if (s.AutoFlatField && rep.NonUniformity > s.FlatFieldTrigger)
                    {
                        if (gp.TinyReflective is not null) FillFromSurroundings(ratio, tinyMask, gp.TinyReflective, mean.Val0);
                        var gain = new Mat();
                        ratio.ConvertTo(gain, MatType.CV_32F, 1.0 / mean.Val0); // el nivel global lo corrige la LUT
                        Cv2.Min(gain, 2.0, gain);
                        Cv2.Max(gain, 0.5, gain);
                        corr.GainMap = gain;
                        rep.Actions.Add($"Iluminación no uniforme {rep.NonUniformity:P0}: flat-field");
                        using var tmp = corr.Apply(working, new Rect(0, 0, working.Cols, working.Rows), golden.SmallScale);
                        tmp.CopyTo(working);
                    }
                }
            }
        }

        // --- Brillo / contraste ---
        var ch = working.Split();
        try
        {
            using var wGray = new Mat();
            Cv2.CvtColor(working, wGray, ColorConversionCodes.BGR2GRAY);
            Cv2.MeanStdDev(wGray, out var tm, out var ts, mask);
            rep.GoldenMean = gp.GrayMean; rep.GoldenStd = gp.GrayStd;
            rep.TestMean = tm.Val0; rep.TestStd = ts.Val0;

            var tHist = PasteSegmenter.Histogram(wGray, mask);
            rep.HistogramDistance = Bhattacharyya(GoldenModel.Normalize(tHist), gp.GrayHist);

            var mode = s.Normalization;
            double meanDiff = rep.TestMean - rep.GoldenMean;
            double stdRatio = rep.GoldenStd > 0 ? rep.TestStd / rep.GoldenStd : 1;
            if (mode == IlluminationNormalization.Auto)
            {
                if (Math.Abs(meanDiff) < 2 && Math.Abs(stdRatio - 1) < 0.04 && rep.HistogramDistance < 0.05)
                    mode = IlluminationNormalization.None;
                else
                {
                    // ¿Basta con una corrección lineal? Se prueba y se mide la distancia resultante.
                    using var linLut = GainOffsetLut(ch, mask, gp);
                    using var test = new Mat();
                    Cv2.LUT(working, linLut, test);
                    using var testGray = new Mat();
                    Cv2.CvtColor(test, testGray, ColorConversionCodes.BGR2GRAY);
                    double d = Bhattacharyya(GoldenModel.Normalize(PasteSegmenter.Histogram(testGray, mask)), gp.GrayHist);
                    mode = d <= 0.12 ? IlluminationNormalization.GainOffset : IlluminationNormalization.HistogramMatch;
                }
            }

            switch (mode)
            {
                case IlluminationNormalization.GainOffset:
                    corr.Lut = GainOffsetLut(ch, mask, gp);
                    rep.Actions.Add($"Brillo {meanDiff:+0;-0} / contraste x{stdRatio:0.00}: ganancia+offset");
                    break;
                case IlluminationNormalization.HistogramMatch:
                    corr.Lut = HistogramMatchLut(ch, mask, gp);
                    rep.Actions.Add($"Histograma distinto (d={rep.HistogramDistance:0.00}): ecualización a golden");
                    break;
            }
        }
        finally { foreach (var c in ch) c.Dispose(); }

        return corr;
    }

    /// <summary>Sustituye la iluminación bajo una superficie reflejante por la de la placa que la rodea.</summary>
    private static void FillFromSurroundings(Mat ratio, Mat trusted, Mat reflective, double fallback)
    {
        using var w = new Mat();
        trusted.ConvertTo(w, MatType.CV_32F, 1 / 255.0);
        using var sum = new Mat();
        Cv2.Multiply(ratio, w, sum);
        var size = new Size(0, 0);
        Cv2.GaussianBlur(sum, sum, size, 6);
        Cv2.GaussianBlur(w, w, size, 6);
        // Lejos de datos fiables tiende al valor medio en vez de dispararse.
        Cv2.ScaleAdd(new Mat(w.Size(), MatType.CV_32F, Scalar.All(fallback)), 1e-3, sum, sum);
        Cv2.Add(w, Scalar.All(1e-3), w);
        Cv2.Divide(sum, w, sum);
        sum.CopyTo(ratio, reflective);
    }

    private static Mat GainOffsetLut(Mat[] ch, Mat mask, GoldenPhotometry gp)
    {
        var luts = new Mat[3];
        for (int c = 0; c < 3; c++)
        {
            Cv2.MeanStdDev(ch[c], out var m, out var sd, mask);
            double gain = sd.Val0 > 1 ? gp.ChannelStd[c] / sd.Val0 : 1;
            gain = Math.Clamp(gain, 0.33, 3.0);
            var lut = new byte[256];
            for (int v = 0; v < 256; v++)
                lut[v] = (byte)Math.Clamp(Math.Round((v - m.Val0) * gain + gp.ChannelMean[c]), 0, 255);
            luts[c] = Mat.FromPixelData(1, 256, MatType.CV_8UC1, lut);
        }
        return MergeLuts(luts);
    }

    private static Mat HistogramMatchLut(Mat[] ch, Mat mask, GoldenPhotometry gp)
    {
        var luts = new Mat[3];
        for (int c = 0; c < 3; c++)
        {
            var th = GoldenModel.Normalize(PasteSegmenter.Histogram(ch[c], mask));
            var gh = gp.ChannelHist[c];
            var cdfT = Cdf(th);
            var cdfG = Cdf(gh);
            var lut = new byte[256];
            int g = 0;
            for (int v = 0; v < 256; v++)
            {
                while (g < 255 && cdfG[g] < cdfT[v]) g++;
                lut[v] = (byte)g;
            }
            luts[c] = Mat.FromPixelData(1, 256, MatType.CV_8UC1, lut);
        }
        return MergeLuts(luts);
    }

    private static Mat MergeLuts(Mat[] luts)
    {
        var lut = new Mat();
        Cv2.Merge(luts, lut);
        foreach (var l in luts) l.Dispose();
        return lut;
    }

    private static double[] Cdf(double[] h)
    {
        var c = new double[256];
        double acc = 0;
        for (int i = 0; i < 256; i++) { acc += h[i]; c[i] = acc; }
        return c;
    }

    private static double Bhattacharyya(double[] a, double[] b)
    {
        double bc = 0;
        for (int i = 0; i < 256; i++) bc += Math.Sqrt(a[i] * b[i]);
        return Math.Sqrt(Math.Max(0, 1 - bc));
    }
}
