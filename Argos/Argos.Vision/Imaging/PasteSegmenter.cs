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
    /// Devuelve la máscara binaria (0/255) de pasta dentro de <paramref name="roiMask"/>.
    /// Los píxeles de <paramref name="exclude"/> (reflejos) nunca cuentan como pasta.
    /// </summary>
    public static Mat Segment(Mat bgr, Mat roiMask, SegmentationParams p, int threshold, Mat? exclude)
    {
        using var ch = ExtractChannel(bgr, p.Channel);
        var bin = new Mat();
        Cv2.Threshold(ch, bin, threshold, 255,
            p.Polarity == Polarity.Brighter ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(bin, roiMask, bin);
        if (exclude is not null && !exclude.Empty())
        {
            using var inv = new Mat();
            Cv2.BitwiseNot(exclude, inv);
            Cv2.BitwiseAnd(bin, inv, bin);
        }
        if (p.OpenSize > 1)
        {
            using var k = Morphology.Ellipse(p.OpenSize);
            Cv2.MorphologyEx(bin, bin, MorphTypes.Open, k);
        }
        Morphology.RemoveSmallBlobs(bin, p.MinBlobArea);
        return bin;
    }
}
