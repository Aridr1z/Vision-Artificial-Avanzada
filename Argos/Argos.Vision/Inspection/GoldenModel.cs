using Argos.Vision.Imaging;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Inspection;

/// <summary>ROI de la golden con todo lo precalculado para inspeccionar rápido.</summary>
public sealed class GoldenRoi : IDisposable
{
    public required Roi Roi { get; init; }
    public required IRoiInspector Inspector { get; init; }
    /// <summary>Rectángulo (en coords golden) que se recorta: caja de la ROI + margen.</summary>
    public required Rect CropRect { get; init; }
    public required Rect InnerRect { get; init; }
    public required Mat Mask { get; init; }
    public required Mat Crop { get; init; }
    public required Mat Gray { get; init; }
    public int MaskArea { get; init; }
    public object? Model { get; set; }
    public string? TeachWarning { get; set; }

    public void Dispose()
    {
        Mask.Dispose(); Crop.Dispose(); Gray.Dispose();
        (Model as IDisposable)?.Dispose();
    }
}

/// <summary>Estadísticas fotométricas de la golden (referencia para normalizar la luminancia).</summary>
public sealed class GoldenPhotometry : IDisposable
{
    public required double[][] ChannelHist { get; init; }   // B, G, R normalizados
    public required double[] GrayHist { get; init; }
    public required double[] ChannelMean { get; init; }
    public required double[] ChannelStd { get; init; }
    public double GrayMean { get; init; }
    public double GrayStd { get; init; }
    /// <summary>Iluminación de baja frecuencia (float) a escala "tiny".</summary>
    public required Mat LowFreq { get; init; }
    public required Mat TinyMask { get; init; }
    /// <summary>Zona (reducida) que representa la luz de la placa: sin las superficies reflejantes marcadas por el usuario.</summary>
    public required Mat MaskSmall { get; init; }
    /// <summary>Superficies reflejantes a escala tiny (255), o null: ahí la luz se deduce de los alrededores.</summary>
    public Mat? TinyReflective { get; init; }
    /// <summary>Escala tiny respecto a la resolución completa.</summary>
    public double TinyScale { get; init; }

    public void Dispose() { LowFreq.Dispose(); TinyMask.Dispose(); MaskSmall.Dispose(); TinyReflective?.Dispose(); }
}

/// <summary>
/// Modelo golden inmutable: se construye una sola vez y se comparte (solo lectura)
/// entre todos los hilos de inspección. Así no hacen falta locks en el lote.
/// </summary>
public sealed class GoldenModel : IDisposable
{
    public const int TinyWidth = 64;

    public Recipe Recipe { get; }
    public Mat Image { get; }
    public Size Size => Image.Size();
    public double SmallScale { get; }
    public Mat SmallBgr { get; }
    public Mat SmallGray { get; }
    /// <summary>Gris reducido con CLAHE, usado solo para el registro.</summary>
    public Mat RegGray { get; }
    /// <summary>Máscara (reducida) de la zona de la placa usada para registrar y analizar luminancia.</summary>
    public Mat BoardMaskSmall { get; }
    public KeyPoint[] KeyPoints { get; }
    public Mat Descriptors { get; }
    /// <summary>Descriptores en palabras de 64 bits para el emparejador rápido.</summary>
    public ulong[] PackedDescriptors { get; }
    public GoldenPhotometry Photometry { get; }
    public IReadOnlyList<GoldenRoi> Rois { get; }
    public IReadOnlyList<string> Warnings { get; }

    private GoldenModel(Recipe recipe, Mat image, double smallScale, Mat smallBgr, Mat smallGray, Mat regGray,
        Mat boardMask, KeyPoint[] kps, Mat desc, GoldenPhotometry photometry, List<GoldenRoi> rois, List<string> warnings)
    {
        Recipe = recipe; Image = image; SmallScale = smallScale; SmallBgr = smallBgr; SmallGray = smallGray;
        RegGray = regGray; BoardMaskSmall = boardMask; KeyPoints = kps; Descriptors = desc;
        PackedDescriptors = Registration.HammingMatcher.Pack(desc);
        Photometry = photometry; Rois = rois; Warnings = warnings;
    }

    /// <summary>Construye el modelo. Se queda con una copia de la receta y de la imagen.</summary>
    public static GoldenModel Build(Recipe recipe, Mat goldenBgr, InspectorFactory factory)
    {
        recipe = recipe.Clone();
        var warnings = new List<string>();
        var image = goldenBgr.Clone();

        double s = Math.Min(1.0, recipe.Registration.WorkWidth / (double)image.Width);
        var smallBgr = new Mat();
        Cv2.Resize(image, smallBgr, new Size(), s, s, InterpolationFlags.Area);
        var smallGray = new Mat();
        Cv2.CvtColor(smallBgr, smallGray, ColorConversionCodes.BGR2GRAY);
        var regGray = PrepareForRegistration(smallGray);

        // Máscara de la placa: unión de las zonas de registro; si no hay, toda la imagen.
        var regAreas = recipe.Rois.Where(r => r.Enabled && r.Type == RoiType.RegistrationArea &&
                                              RoiGeometry.IsValid(r.Shape, r.Points)).ToList();
        var boardMask = new Mat(smallGray.Size(), MatType.CV_8UC1, Scalar.All(regAreas.Count == 0 ? 255 : 0));
        foreach (var r in regAreas)
            RoiGeometry.Draw(boardMask, r.Shape, r.Points, 0, 0, s, Scalar.All(255), -1);

        KeyPoint[] kps;
        var desc = new Mat();
        using (var orb = ORB.Create(recipe.Registration.MaxFeatures))
            orb.DetectAndCompute(regGray, boardMask, out kps, desc);
        if (kps.Length < recipe.Registration.MinInliers * 2)
            warnings.Add($"La golden tiene pocos puntos característicos ({kps.Length}); el registro puede ser inestable.");

        // El brillo de un procesador metálico cambia con el ángulo, no con la luz: si contara en el histograma,
        // la corrección de luz estropearía el resto de la placa.
        using var reflective = new Mat(smallGray.Size(), MatType.CV_8UC1, Scalar.All(0));
        foreach (var r in recipe.Rois.Where(r => r.IsInspectable && RoiGeometry.IsValid(r.Shape, r.Points) && HasBackgroundMarks(r)))
            RoiGeometry.Draw(reflective, r.Shape, r.Points, 0, 0, s, Scalar.All(255), -1);
        var photometry = BuildPhotometry(smallBgr, smallGray, boardMask, reflective, s);

        var rois = new List<GoldenRoi>();
        foreach (var roi in recipe.Rois.Where(r => r.IsInspectable))
        {
            if (!RoiGeometry.IsValid(roi.Shape, roi.Points))
            {
                warnings.Add($"ROI '{roi.Name}': geometría inválida, se ignora.");
                continue;
            }
            var inspector = factory.Get(roi.Type);
            if (inspector is null)
            {
                warnings.Add($"ROI '{roi.Name}': no hay inspector para el tipo {roi.Type}.");
                continue;
            }
            int margin = Math.Max(0, inspector.GetMargin(roi));
            var box = RoiGeometry.Bounds(roi.Shape, roi.Points);
            var crop = new Rect(box.X - margin, box.Y - margin, box.Width + 2 * margin, box.Height + 2 * margin);
            var cropMat = ImageWarp.WarpCrop(image, Affine2D.Identity, crop);
            var gray = new Mat();
            Cv2.CvtColor(cropMat, gray, ColorConversionCodes.BGR2GRAY);
            var mask = RoiGeometry.CreateMask(roi.Shape, roi.Points, crop);
            var inner = new Rect(margin, margin, box.Width, box.Height);
            var groi = new GoldenRoi
            {
                Roi = roi, Inspector = inspector, CropRect = crop, InnerRect = inner,
                Mask = mask, Crop = cropMat, Gray = gray, MaskArea = Cv2.CountNonZero(mask)
            };
            try
            {
                groi.Model = inspector.Teach(new RoiTeachContext
                {
                    Roi = roi, Crop = cropMat, Gray = gray, Mask = mask, InnerRect = inner, CropRect = crop
                });
            }
            catch (Exception ex)
            {
                groi.TeachWarning = ex.Message;
            }
            if (groi.Model is ITeachDiagnostics diag && diag.Warning is { } w) groi.TeachWarning = w;
            if (groi.TeachWarning is not null) warnings.Add($"ROI '{roi.Name}': {groi.TeachWarning}");
            rois.Add(groi);
        }

        return new GoldenModel(recipe, image, s, smallBgr, smallGray, regGray, boardMask, kps, desc,
            photometry, rois, warnings);
    }

    /// <summary>Mismo preprocesado para golden y para la imagen a registrar (consistencia).</summary>
    public static Mat PrepareForRegistration(Mat smallGray)
    {
        var dst = new Mat();
        using var clahe = Cv2.CreateCLAHE(2.0, new Size(8, 8));
        clahe.Apply(smallGray, dst);
        return dst;
    }

    private static bool HasBackgroundMarks(Roi r) => r.Segmentation?.Marks.Any(m => !m.IsPaste) == true;


    private static GoldenPhotometry BuildPhotometry(Mat smallBgr, Mat smallGray, Mat fullMask, Mat reflective, double s)
    {
        var boardMask = fullMask.Clone();
        boardMask.SetTo(Scalar.All(0), reflective);
        // Si casi no queda placa fuera de esas zonas, es mejor usarlo todo.
        bool exclude = Cv2.CountNonZero(reflective) > 0 && Cv2.CountNonZero(boardMask) > 0.2 * Cv2.CountNonZero(fullMask);
        if (!exclude) fullMask.CopyTo(boardMask);
        var chHist = new double[3][];
        var chMean = new double[3];
        var chStd = new double[3];
        var channels = smallBgr.Split();
        try
        {
            for (int c = 0; c < 3; c++)
            {
                chHist[c] = Normalize(PasteSegmenter.Histogram(channels[c], boardMask));
                Cv2.MeanStdDev(channels[c], out var m, out var sd, boardMask);
                chMean[c] = m.Val0; chStd[c] = sd.Val0;
            }
        }
        finally { foreach (var ch in channels) ch.Dispose(); }

        Cv2.MeanStdDev(smallGray, out var gm, out var gs, boardMask);
        var (lowFreq, tinyMask, tinyScaleRel) = LowFrequency(smallGray, boardMask);
        Mat? tinyReflective = null;
        if (exclude)
        {
            tinyReflective = new Mat();
            Cv2.Resize(reflective, tinyReflective, lowFreq.Size(), 0, 0, InterpolationFlags.Area);
            Cv2.Threshold(tinyReflective, tinyReflective, 1, 255, ThresholdTypes.Binary);
            // El suavizado (sigma 3) reparte su brillo alrededor: ese borde tampoco es fiable.
            Cv2.Dilate(tinyReflective, tinyReflective, null, iterations: 6);
            tinyMask.SetTo(Scalar.All(0), tinyReflective);
        }
        return new GoldenPhotometry
        {
            MaskSmall = boardMask, TinyReflective = tinyReflective,
            ChannelHist = chHist, ChannelMean = chMean, ChannelStd = chStd,
            GrayHist = Normalize(PasteSegmenter.Histogram(smallGray, boardMask)),
            GrayMean = gm.Val0, GrayStd = gs.Val0,
            LowFreq = lowFreq, TinyMask = tinyMask, TinyScale = s * tinyScaleRel
        };
    }

    /// <summary>Mapa de iluminación de baja frecuencia (muy reducido y suavizado).</summary>
    public static (Mat lowFreq, Mat tinyMask, double scaleRel) LowFrequency(Mat smallGray, Mat? smallMask)
    {
        double f = Math.Min(1.0, TinyWidth / (double)smallGray.Width);
        var tiny = new Mat();
        Cv2.Resize(smallGray, tiny, new Size(), f, f, InterpolationFlags.Area);
        tiny.ConvertTo(tiny, MatType.CV_32F);
        Cv2.GaussianBlur(tiny, tiny, new Size(0, 0), 3);
        var tinyMask = new Mat();
        if (smallMask is not null)
        {
            Cv2.Resize(smallMask, tinyMask, tiny.Size(), 0, 0, InterpolationFlags.Area);
            Cv2.Threshold(tinyMask, tinyMask, 200, 255, ThresholdTypes.Binary);
        }
        return (tiny, tinyMask, f);
    }

    public static double[] Normalize(double[] h)
    {
        double sum = h.Sum();
        return sum <= 0 ? h : h.Select(v => v / sum).ToArray();
    }

    public void Dispose()
    {
        Image.Dispose(); SmallBgr.Dispose(); SmallGray.Dispose(); RegGray.Dispose();
        BoardMaskSmall.Dispose(); Descriptors.Dispose(); Photometry.Dispose();
        foreach (var r in Rois) r.Dispose();
    }
}

/// <summary>Un modelo aprendido puede informar advertencias (p. ej. "no se encontró pasta en la golden").</summary>
public interface ITeachDiagnostics
{
    string? Warning { get; }
}
