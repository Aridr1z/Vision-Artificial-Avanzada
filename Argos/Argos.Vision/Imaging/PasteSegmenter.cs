using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>Separa la pasta térmica del fondo dentro de una ROI.</summary>
public static class PasteSegmenter
{
    public static Mat ExtractChannel(Mat bgr, ColorChannel channel)
    {
        switch (channel)
        {
            case ColorChannel.Gray:
                {
                    var g = new Mat();
                    Cv2.CvtColor(bgr, g, ColorConversionCodes.BGR2GRAY);
                    return g;
                }
            case ColorChannel.Saturation:
            case ColorChannel.Value:
                {
                    using var hsv = new Mat();
                    Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
                    return hsv.ExtractChannel(channel == ColorChannel.Saturation ? 1 : 2);
                }
            case ColorChannel.Blue: return bgr.ExtractChannel(0);
            case ColorChannel.Green: return bgr.ExtractChannel(1);
            case ColorChannel.Red: return bgr.ExtractChannel(2);
            default: throw new ArgumentOutOfRangeException(nameof(channel));
        }
    }

    /// <summary>Umbral de Otsu calculado solo con los píxeles de la máscara.</summary>
    public static int OtsuMasked(Mat channel8u, Mat mask)
    {
        var hist = Histogram(channel8u, mask);
        double total = hist.Sum();
        if (total < 1) return 128;
        double sumAll = 0;
        for (int i = 0; i < 256; i++) sumAll += i * hist[i];
        double wB = 0, sumB = 0, best = -1;
        int thr = 128;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            double wF = total - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB, mF = (sumAll - sumB) / wF;
            double between = wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; thr = t; }
        }
        return thr;
    }

    public static double[] Histogram(Mat channel8u, Mat? mask)
    {
        using var hist = new Mat();
        InputArray? m = mask is null ? null : (InputArray)mask;
        Cv2.CalcHist(new[] { channel8u }, new[] { 0 }, m, hist, 1, new[] { 256 }, new[] { new Rangef(0, 256) });
        var h = new double[256];
        for (int i = 0; i < 256; i++) h[i] = hist.At<float>(i);
        return h;
    }

    /// <summary>
    /// Umbral para el mapa de contraste. Otsu de 2 clases falla si hay metal brillante: separa "brillo" del resto y
    /// la pasta queda fuera. Por eso se buscan 3 clases (fondo / pasta / brillo) y, si la del medio es una clase
    /// de verdad (grande y bien separada del fondo), el corte se pone entre fondo y pasta.
    /// </summary>
    public static int PasteThreshold(Mat contrast, Mat mask)
    {
        int two = OtsuMasked(contrast, mask);
        var h = Histogram(contrast, mask);
        var n = new double[257];
        var s = new double[257];
        for (int i = 0; i < 256; i++) { n[i + 1] = n[i] + h[i]; s[i + 1] = s[i] + i * h[i]; }
        if (n[256] < 50) return two;
        double best = -1;
        int b1 = 0, b2 = 0;
        for (int t1 = 0; t1 < 254; t1++)
        {
            double w1 = n[t1 + 1];
            if (w1 == 0) continue;
            for (int t2 = t1 + 1; t2 < 255; t2++)
            {
                double w2 = n[t2 + 1] - n[t1 + 1], w3 = n[256] - n[t2 + 1];
                if (w2 == 0 || w3 == 0) continue;
                double m1 = s[t1 + 1], m2 = s[t2 + 1] - s[t1 + 1], m3 = s[256] - s[t2 + 1];
                double v = m1 * m1 / w1 + m2 * m2 / w2 + m3 * m3 / w3; // equivalente a la varianza entre clases
                if (v > best) { best = v; b1 = t1; b2 = t2; }
            }
        }
        if (best < 0) return two;
        double c1 = s[b1 + 1] / n[b1 + 1];
        double n2 = n[b2 + 1] - n[b1 + 1], n3 = n[256] - n[b2 + 1];
        double c2 = (s[b2 + 1] - s[b1 + 1]) / n2, c3 = (s[256] - s[b2 + 1]) / n3;
        bool middleIsPaste = n2 >= 0.6 * n3 && c2 - c1 >= 0.35 * (c3 - c1) && c2 - c1 >= 18;
        return middleIsPaste ? Math.Min(two, b1) : two;
    }
}