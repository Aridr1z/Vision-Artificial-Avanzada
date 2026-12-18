using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>
/// Segmentación de pasta aprendida en la golden y aplicada igual a cada imagen. Inmutable (thread-safe).
///  - Con marcas del usuario: <see cref="PasteClassifier"/> (color + textura).
///  - Sin marcas: umbral sobre el contraste local (cada píxel contra el fondo de su alrededor), que no
///    depende de la luz de cada rincón. Con umbral Manual se usa el nivel de gris tal cual.
/// Después se quitan los restos mucho más finos que la pasta (pistas, rebabas metálicas).
/// </summary>
public sealed class PasteSegmentation
{
    private readonly SegmentationParams _p;
    private readonly PasteClassifier? _classifier;
    private readonly int _kernel;        // 0 = sin compensación de sombras
    private readonly int _thinDiameter;  // 0 = no quitar restos finos
    private readonly int _minBlob;

    /// <summary>Umbral efectivo (en el mapa que se use), ya con la sensibilidad aplicada.</summary>
    public int Threshold { get; }
    /// <summary>Ancho típico de la pasta en la golden (px).</summary>
    public double PasteWidth { get; }
    public bool UsesMarks => _classifier is not null;

    private PasteSegmentation(SegmentationParams p, PasteClassifier? classifier, int kernel, int threshold,
        int thinDiameter, int minBlob, double width)
    {
        _p = p; _classifier = classifier; _kernel = kernel; Threshold = threshold;
        _thinDiameter = thinDiameter; _minBlob = minBlob; PasteWidth = width;
    }

    /// <param name="thinFactor">Lo que sea más fino que esta fracción del ancho de la pasta se descarta.</param>
    public static PasteSegmentation Teach(SegmentationParams p, Mat crop, Mat mask, Rect cropRect, double thinFactor)
    {
        var classifier = PasteClassifier.Train(crop, mask, cropRect, p.Marks);
        bool manual = p.ThresholdMode == ThresholdMode.Manual;
        bool local = classifier is null && !manual && p.CorrectShadows;

        // El fondo se busca en una ventana que abarque la zona de lado a lado.
        int kernel = local ? Odd(Math.Clamp(InscribedDiameter(mask), 15, 401)) : 0;
        var seg = Create(kernel);
        double width = MeasureWidth(seg, crop, mask);

        // Si la zona es mucho más ancha que la pasta, una ventana más pequeña sigue mejor las sombras.
        int tight = Odd((int)Math.Max(21, 3 * width));
        if (local && width > 0 && tight < kernel * 0.75)
        {
            seg = Create(tight);
            width = MeasureWidth(seg, crop, mask);
        }

        int thin = p.IgnoreThinParts && width >= 6 ? Math.Min(31, Odd((int)Math.Round(width * thinFactor))) : 0;
        int minBlob = p.MinBlobArea;
        using (var bin = seg.Clean(crop, mask, null, thin, p.MinBlobArea))
            minBlob = Math.Max(minBlob, (int)(0.04 * LargestBlob(bin)));
        return new PasteSegmentation(p, classifier, seg._kernel, seg.Threshold, thin, minBlob, width);

        PasteSegmentation Create(int k)
        {
            int thr;
            if (classifier is not null) thr = PasteClassifier.Boundary;
            else if (manual) thr = p.ManualThreshold;
            else
            {
                using var map = ContrastMap(crop, mask, p, k);
                thr = k > 0 ? PasteSegmenter.PasteThreshold(map, mask) : PasteSegmenter.OtsuMasked(map, mask);
            }
            int s = Math.Clamp(p.Sensitivity, -50, 50);
            thr = classifier is not null ? thr - s : (int)Math.Round(thr * (1 - s / 100.0));
            return new PasteSegmentation(p, classifier, k, Math.Clamp(thr, 1, 254), 0, p.MinBlobArea, 0);
        }
    }

    /// <summary>Máscara 0/255 de pasta dentro de la zona. <paramref name="exclude"/> (reflejos) nunca cuenta como pasta.</summary>
    public Mat Segment(Mat crop, Mat mask, Mat? exclude) => Clean(crop, mask, exclude, _thinDiameter, _minBlob);

    private Mat Clean(Mat crop, Mat mask, Mat? exclude, int thin, int minBlob)
    {
        var bin = new Mat();
        using (var map = _classifier is not null ? _classifier.Score(crop, mask) : ContrastMap(crop, mask, _p, _kernel))
            Cv2.Threshold(map, bin, Threshold, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(bin, mask, bin);
        if (exclude is not null && !exclude.Empty()) bin.SetTo(Scalar.All(0), exclude);
        if (_p.OpenSize > 1)
        {
            using var k = Morphology.Ellipse(_p.OpenSize);
            Cv2.MorphologyEx(bin, bin, MorphTypes.Open, k);
        }
        if (thin > Math.Max(1, _p.OpenSize)) RemoveThin(bin, thin);
        Morphology.RemoveSmallBlobs(bin, minBlob);
        return bin;
    }

    /// <summary>Quita lo más fino que el diámetro dado sin redondear el contorno del resto.</summary>
    private static void RemoveThin(Mat bin, int diameter)
    {
        using var core = new Mat();
        using (var k = Morphology.Ellipse(diameter)) Cv2.MorphologyEx(bin, core, MorphTypes.Open, k);
        Cv2.Dilate(core, core, null, iterations: 2);
        Cv2.BitwiseAnd(bin, core, bin);
    }

    /// <summary>
    /// Mapa donde la pasta siempre es clara. Con <paramref name="kernel"/> &gt; 0 es el contraste respecto al fondo
    /// local: en escala logarítmica una sombra resta lo mismo a la pasta y al fondo, así que se cancela.
    /// </summary>
    private static Mat ContrastMap(Mat crop, Mat mask, SegmentationParams p, int kernel)
    {
        var ch = PasteSegmenter.ExtractChannel(crop, p.Channel);
        if (kernel > 0)
        {
            Cv2.GaussianBlur(ch, ch, new Size(3, 3), 0);
            // La saturación ya es casi independiente de la luz: solo se compara linealmente.
            if (p.Channel != ColorChannel.Saturation) Cv2.LUT(ch, LogLut, ch);
        }
        if (p.Polarity == Polarity.Darker) Cv2.BitwiseNot(ch, ch);
        if (kernel <= 0) return ch;

        using var outside = new Mat();
        Cv2.BitwiseNot(mask, outside);
        using var back = ch.Clone();
        back.SetTo(Scalar.All(255), outside);   // lo de fuera de la zona no influye en el fondo
        using (var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(kernel, kernel)))
            Cv2.MorphologyEx(back, back, MorphTypes.Open, k);
        Cv2.Subtract(ch, back, ch);
        return ch;
    }

    private static readonly Mat LogLut = BuildLogLut();

    private static Mat BuildLogLut()
    {
        const double offset = 12; // evita amplificar el ruido en las zonas casi negras
        var lut = new Mat(1, 256, MatType.CV_8UC1);
        for (int v = 0; v < 256; v++)
            lut.Set(0, v, (byte)Math.Round(255 * Math.Log((v + offset) / offset) / Math.Log((255 + offset) / offset)));
        return lut;
    }

    private static int InscribedDiameter(Mat mask)
    {
        using var padded = new Mat();
        Cv2.CopyMakeBorder(mask, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var dist = new Mat();
        Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.MinMaxLoc(dist, out _, out double max);
        return (int)Math.Ceiling(2 * max);
    }

    /// <summary>Ancho de la mancha principal: dos veces la distancia al borde a lo largo de su eje.</summary>
    private static double MeasureWidth(PasteSegmentation seg, Mat crop, Mat mask)
    {
        using var bin = seg.Clean(crop, mask, null, 0, seg._p.MinBlobArea);
        int largest = LargestBlob(bin);
        if (largest == 0) return 0;
        Morphology.RemoveSmallBlobs(bin, Math.Max(2, largest / 4));
        using var padded = new Mat();
        Cv2.CopyMakeBorder(bin, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var dist = new Mat();
        Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        using var axis = Morphology.Thin(padded);
        var values = new List<float>();
        int rows = axis.Rows;
        for (int y = 0; y < rows; y++)
        {
            var row = Morphology.Row(axis, y);
            for (int x = 0; x < row.Length; x++) if (row[x] != 0) values.Add(dist.At<float>(y, x));
        }
        if (values.Count == 0) return 0;
        values.Sort();
        return 2 * values[(int)(0.75 * (values.Count - 1))]; // las ramas finas no deben bajar el valor
    }

    private static int LargestBlob(Mat bin)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(bin, labels, stats, cents, PixelConnectivity.Connectivity8);
        int max = 0;
        for (int i = 1; i < n; i++) max = Math.Max(max, stats.At<int>(i, (int)ConnectedComponentsTypes.Area));
        return max;
    }

    private static int Odd(int v) => Math.Max(1, v | 1);
}
